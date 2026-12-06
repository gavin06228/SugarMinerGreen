using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml.Linq;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;
using SugarMinerGreen.Infrastructure.Minecraft;

namespace SugarMinerGreen.Infrastructure.Loaders;

/// <summary>
/// Resolves and installs Vanilla, Fabric, Forge, NeoForge, and Forbric loader profiles.
/// </summary>
public sealed class ModLoaderInstallerService : IModLoaderInstallerService
{
    private readonly IAppPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly Sha1DownloadService _downloader;
    private readonly IForbricCatalogService _forbricCatalog;

    public ModLoaderInstallerService(
        IAppPaths paths,
        HttpClient httpClient,
        IForbricCatalogService forbricCatalog)
    {
        _paths = paths;
        _httpClient = httpClient;
        _downloader = new Sha1DownloadService(httpClient);
        _forbricCatalog = forbricCatalog;
    }

    public async Task<string> EnsureLoaderInstalledAsync(
        GameInstance instance,
        string javaExecutablePath,
        IProgress<LaunchProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        EnsureLauncherProfilesStub();

        return instance.LoaderType switch
        {
            ModLoaderType.Vanilla => instance.MinecraftVersion,
            ModLoaderType.Fabric => await EnsureFabricAsync(instance, progress, cancellationToken),
            ModLoaderType.NeoForge => await EnsureNeoForgeAsync(instance, javaExecutablePath, progress, cancellationToken),
            ModLoaderType.Forge => await EnsureForgeAsync(instance, javaExecutablePath, progress, cancellationToken),
            ModLoaderType.Forbric => await EnsureForbricAsync(instance, javaExecutablePath, progress, cancellationToken),
            _ => throw new NotSupportedException($"Unsupported loader type: {instance.LoaderType}")
        };
    }

    private async Task<string> EnsureFabricAsync(
        GameInstance instance,
        IProgress<LaunchProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new LaunchProgressReport("Loader", $"Checking Fabric versions for {instance.MinecraftVersion}...", 0, 1, 10));

        var loaderVersion = instance.LoaderVersion;
        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            var metaUrl = $"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(instance.MinecraftVersion)}";
            var json = await _httpClient.GetStringAsync(metaUrl, cancellationToken);
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            {
                throw new InvalidOperationException($"No Fabric loader builds found for Minecraft {instance.MinecraftVersion}.");
            }

            string? fallback = null;
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                var loaderEl = entry.GetProperty("loader");
                var ver = loaderEl.GetProperty("version").GetString();
                bool stable = loaderEl.TryGetProperty("stable", out var st) && st.ValueKind == JsonValueKind.True;
                fallback ??= ver;
                if (stable && !string.IsNullOrWhiteSpace(ver))
                {
                    loaderVersion = ver;
                    break;
                }
            }

            loaderVersion ??= fallback ?? throw new InvalidOperationException($"Unable to resolve Fabric loader version for {instance.MinecraftVersion}.");
            instance.LoaderVersion = loaderVersion;
        }

        var profileId = $"fabric-loader-{loaderVersion}-{instance.MinecraftVersion}";
        var profileJsonPath = Path.Combine(_paths.SharedDirectory, "versions", profileId, $"{profileId}.json");

        if (!File.Exists(profileJsonPath))
        {
            var profileUrl = $"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(instance.MinecraftVersion)}/{Uri.EscapeDataString(loaderVersion)}/profile/json";
            await _downloader.EnsureDownloadedAsync(new DownloadTaskItem(profileUrl, profileJsonPath), cancellationToken);
        }

        return profileId;
    }

    private async Task<string> EnsureNeoForgeAsync(
        GameInstance instance,
        string javaExecutablePath,
        IProgress<LaunchProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new LaunchProgressReport("Loader", $"Resolving NeoForge for {instance.MinecraftVersion}...", 0, 1, 10));

        var neoVersion = instance.LoaderVersion;
        if (string.IsNullOrWhiteSpace(neoVersion))
        {
            var prefix = GetNeoForgeVersionPrefix(instance.MinecraftVersion);
            var xml = await _httpClient.GetStringAsync("https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml", cancellationToken);
            var doc = XDocument.Parse(xml);

            var matching = doc.Descendants("version")
                .Select(x => x.Value.Trim())
                .Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matching.Count == 0)
            {
                throw new InvalidOperationException($"No NeoForge release found matching Minecraft {instance.MinecraftVersion} (expected prefix '{prefix}').");
            }

            neoVersion = matching.LastOrDefault(v => !v.Contains("beta", StringComparison.OrdinalIgnoreCase))
                         ?? matching.Last();
            instance.LoaderVersion = neoVersion;
        }

        var profileId = $"neoforge-{neoVersion}";
        var profileJsonPath = Path.Combine(_paths.SharedDirectory, "versions", profileId, $"{profileId}.json");

        if (!File.Exists(profileJsonPath))
        {
            var installerUrl = $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{neoVersion}/neoforge-{neoVersion}-installer.jar";
            var installerPath = Path.Combine(_paths.SharedDirectory, "installers", "neoforge", $"neoforge-{neoVersion}-installer.jar");

            progress?.Report(new LaunchProgressReport("Loader", $"Downloading NeoForge {neoVersion} installer...", 0, 1, 15));
            await _downloader.EnsureDownloadedAsync(new DownloadTaskItem(installerUrl, installerPath), cancellationToken);

            progress?.Report(new LaunchProgressReport("Loader", $"Running NeoForge {neoVersion} client installer...", 0, 1, 25));
            await RunHeadlessInstallerAsync(javaExecutablePath, installerPath, "--installClient", _paths.SharedDirectory, cancellationToken);

            if (!File.Exists(profileJsonPath))
            {
                throw new InvalidOperationException($"NeoForge installer finished, but expected profile '{profileId}.json' was not created.");
            }
        }

        return profileId;
    }

    private async Task<string> EnsureForgeAsync(
        GameInstance instance,
        string javaExecutablePath,
        IProgress<LaunchProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new LaunchProgressReport("Loader", $"Resolving Forge for {instance.MinecraftVersion}...", 0, 1, 10));

        var forgeVersion = instance.LoaderVersion;
        if (string.IsNullOrWhiteSpace(forgeVersion))
        {
            var promosJson = await _httpClient.GetStringAsync("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json", cancellationToken);
            using var doc = JsonDocument.Parse(promosJson);
            var promos = doc.RootElement.GetProperty("promos");

            if (promos.TryGetProperty($"{instance.MinecraftVersion}-recommended", out var recEl))
            {
                forgeVersion = recEl.GetString();
            }
            else if (promos.TryGetProperty($"{instance.MinecraftVersion}-latest", out var latEl))
            {
                forgeVersion = latEl.GetString();
            }

            if (string.IsNullOrWhiteSpace(forgeVersion))
            {
                throw new InvalidOperationException($"No Forge build found in promotions_slim.json for Minecraft {instance.MinecraftVersion}.");
            }

            instance.LoaderVersion = forgeVersion;
        }

        var fullVer = $"{instance.MinecraftVersion}-{forgeVersion}";
        var profileId = $"{instance.MinecraftVersion}-forge-{forgeVersion}";
        var profileJsonPath = Path.Combine(_paths.SharedDirectory, "versions", profileId, $"{profileId}.json");

        if (!File.Exists(profileJsonPath))
        {
            var installerUrl = $"https://maven.minecraftforge.net/net/minecraftforge/forge/{fullVer}/forge-{fullVer}-installer.jar";
            var installerPath = Path.Combine(_paths.SharedDirectory, "installers", "forge", $"forge-{fullVer}-installer.jar");

            progress?.Report(new LaunchProgressReport("Loader", $"Downloading Forge {fullVer} installer...", 0, 1, 15));
            await _downloader.EnsureDownloadedAsync(new DownloadTaskItem(installerUrl, installerPath), cancellationToken);

            progress?.Report(new LaunchProgressReport("Loader", $"Running Forge {fullVer} client installer...", 0, 1, 25));
            await RunHeadlessInstallerAsync(javaExecutablePath, installerPath, "--installClient", _paths.SharedDirectory, cancellationToken);

            if (!File.Exists(profileJsonPath))
            {
                throw new InvalidOperationException($"Forge installer finished, but expected profile '{profileId}.json' was not created.");
            }
        }

        return profileId;
    }

    private async Task<string> EnsureForbricAsync(
        GameInstance instance,
        string javaExecutablePath,
        IProgress<LaunchProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        var supportInfo = await _forbricCatalog.GetSupportInfoAsync(cancellationToken: cancellationToken);
        var check = _forbricCatalog.CheckCompatibility(instance.MinecraftVersion, supportInfo);
        if (!check.IsAllowed)
        {
            throw new InvalidOperationException(check.DetailText);
        }

        var profileId = $"{instance.MinecraftVersion}-forbric";
        var profileJsonPath = Path.Combine(_paths.SharedDirectory, "versions", profileId, $"{profileId}.json");
        if (File.Exists(profileJsonPath))
        {
            return profileId;
        }

        progress?.Report(new LaunchProgressReport("Loader", "Fetching official Forbric installer from GitHub Releases...", 0, 1, 12));

        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/Ray-T-r/Minecraft-Forbric-mod-loader/releases/latest");
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("SugarMinerGreen", "1.0"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var resp = await _httpClient.SendAsync(req, cancellationToken);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        string? jarUrl = null;
        string? jarName = null;
        if (doc.RootElement.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? string.Empty;
                if (name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                {
                    jarName = name;
                    jarUrl = asset.GetProperty("browser_download_url").GetString();
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(jarUrl) || string.IsNullOrWhiteSpace(jarName))
        {
            throw new InvalidOperationException("Official Forbric installer JAR was not found in the latest GitHub release.");
        }

        var installerPath = Path.Combine(_paths.SharedDirectory, "installers", "forbric", jarName);
        await _downloader.EnsureDownloadedAsync(new DownloadTaskItem(jarUrl, installerPath), cancellationToken);

        progress?.Report(new LaunchProgressReport(
            "Loader",
            $"Launching official Forbric installer. Please confirm Game Directory = '{_paths.SharedDirectory}' and click Install.",
            0, 1, 25));

        var psi = new ProcessStartInfo
        {
            FileName = javaExecutablePath,
            Arguments = $"-jar \"{installerPath}\"",
            WorkingDirectory = _paths.SharedDirectory,
            UseShellExecute = false
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start Forbric installer process.");
        await proc.WaitForExitAsync(cancellationToken);

        if (!File.Exists(profileJsonPath))
        {
            throw new InvalidOperationException(
                $"Forbric profile '{profileId}' was not found in '{_paths.SharedDirectory}\\versions\\{profileId}'. Please complete the Forbric installer targeting that directory.");
        }

        return profileId;
    }

    public static string GetNeoForgeVersionPrefix(string minecraftVersion)
    {
        var trimmed = minecraftVersion.Trim();
        var parts = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[0] == "1")
        {
            var patch = parts.Length >= 3 ? parts[2] : "0";
            return $"{parts[1]}.{patch}.";
        }

        return $"{trimmed}.";
    }

    private void EnsureLauncherProfilesStub()
    {
        Directory.CreateDirectory(_paths.SharedDirectory);
        var stubPath = Path.Combine(_paths.SharedDirectory, "launcher_profiles.json");
        if (!File.Exists(stubPath))
        {
            File.WriteAllText(stubPath, "{\"profiles\": {}}");
        }
    }

    private static async Task RunHeadlessInstallerAsync(
        string javaExecutablePath,
        string installerJarPath,
        string flag,
        string targetDir,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = javaExecutablePath,
            Arguments = $"-jar \"{installerJarPath}\" {flag} \"{targetDir}\"",
            WorkingDirectory = Path.GetDirectoryName(installerJarPath)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start installer '{Path.GetFileName(installerJarPath)}'.");

        var stdOutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
        var stdErrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
        await proc.WaitForExitAsync(cancellationToken);

        var output = await stdOutTask + Environment.NewLine + await stdErrTask;
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"Loader installer exited with code {proc.ExitCode}:{Environment.NewLine}{output}");
        }
    }
}
