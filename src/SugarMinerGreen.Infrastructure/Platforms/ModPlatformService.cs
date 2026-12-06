using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;
using SugarMinerGreen.Infrastructure.Minecraft;

namespace SugarMinerGreen.Infrastructure.Platforms;

/// <summary>
/// Integrates Modrinth API v2, CurseForge API v1 (requiring official API key),
/// local mod/shader/datapack management, and .mrpack modpack import.
/// </summary>
public sealed partial class ModPlatformService : IModPlatformService
{
    private const string ModrinthApiRoot = "https://api.modrinth.com/v2";
    private const string CurseForgeApiRoot = "https://api.curseforge.com/v1";

    private readonly IAppPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly ISettingsRepository _settingsRepository;
    private readonly ISecretProtector _secretProtector;
    private readonly IInstanceService _instanceService;
    private readonly IBackupPolicyService _backupPolicyService;
    private readonly Sha1DownloadService _downloader;

    [GeneratedRegex(@"modId\s*=\s*""([^""]+)""")]
    private static partial Regex TomlModIdRegex();

    [GeneratedRegex(@"displayName\s*=\s*""([^""]+)""")]
    private static partial Regex TomlDisplayNameRegex();

    [GeneratedRegex(@"version\s*=\s*""([^""]+)""")]
    private static partial Regex TomlVersionRegex();

    public ModPlatformService(
        IAppPaths paths,
        HttpClient httpClient,
        ISettingsRepository settingsRepository,
        ISecretProtector secretProtector,
        IInstanceService instanceService,
        IBackupPolicyService backupPolicyService)
    {
        _paths = paths;
        _httpClient = httpClient;
        _settingsRepository = settingsRepository;
        _secretProtector = secretProtector;
        _instanceService = instanceService;
        _backupPolicyService = backupPolicyService;
        _downloader = new Sha1DownloadService(httpClient);
    }

    public async Task<IReadOnlyList<ModSearchResult>> SearchAsync(
        PlatformSource platform,
        string query,
        ContentCategory category,
        string? minecraftVersion = null,
        ModLoaderType? loaderType = null,
        CancellationToken cancellationToken = default)
    {
        return platform switch
        {
            PlatformSource.Modrinth => await SearchModrinthAsync(query, category, minecraftVersion, loaderType, cancellationToken),
            PlatformSource.CurseForge => await SearchCurseForgeAsync(query, category, minecraftVersion, loaderType, cancellationToken),
            _ => []
        };
    }

    public async Task<IReadOnlyList<ModVersionInfo>> GetVersionsAsync(
        PlatformSource platform,
        string projectId,
        string? minecraftVersion = null,
        ModLoaderType? loaderType = null,
        CancellationToken cancellationToken = default)
    {
        return platform switch
        {
            PlatformSource.Modrinth => await GetModrinthVersionsAsync(projectId, minecraftVersion, loaderType, cancellationToken),
            PlatformSource.CurseForge => await GetCurseForgeFilesAsync(projectId, minecraftVersion, cancellationToken),
            _ => []
        };
    }

    public async Task<IReadOnlyList<InstalledContentItem>> GetInstalledContentAsync(
        string instanceId,
        ContentCategory category,
        CancellationToken cancellationToken = default)
    {
        var folder = GetCategoryDirectory(instanceId, category);
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var results = new List<InstalledContentItem>();
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(file);
            bool isDisabled = name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            var baseName = isDisabled ? name[..^".disabled".Length] : name;

            if (!baseName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                !baseName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var item = new InstalledContentItem
            {
                FilePath = file,
                FileName = name,
                DisplayName = Path.GetFileNameWithoutExtension(baseName),
                Category = category,
                IsEnabled = !isDisabled,
                Sha1 = await Sha1DownloadService.ComputeSha1Async(file, cancellationToken)
            };

            InspectArchiveMetadata(file, item);
            results.Add(item);
        }

        return results.OrderBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task CheckModrinthUpdatesAsync(
        string instanceId,
        IList<InstalledContentItem> items,
        CancellationToken cancellationToken = default)
    {
        var hashes = items.Where(i => !string.IsNullOrWhiteSpace(i.Sha1)).Select(i => i.Sha1!).Distinct().ToList();
        if (hashes.Count == 0) return;

        var instance = await _instanceService.GetAllAsync(cancellationToken);
        var target = instance.FirstOrDefault(i => i.Id == instanceId);
        if (target is null) return;

        var loaders = MapLoaderFilter(target.LoaderType);
        var payload = new
        {
            hashes,
            algorithm = "sha1",
            loaders = loaders.Length > 0 ? loaders : new[] { "fabric", "forge", "neoforge" },
            game_versions = new[] { target.MinecraftVersion }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{ModrinthApiRoot}/version_files/update")
        {
            Content = JsonContent.Create(payload)
        };
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("SugarMinerGreen", "1.0"));

        using var resp = await _httpClient.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode) return;

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Sha1)) continue;
            if (!doc.RootElement.TryGetProperty(item.Sha1, out var verEl)) continue;

            var verNum = verEl.GetProperty("version_number").GetString();
            if (verEl.TryGetProperty("files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array && filesEl.GetArrayLength() > 0)
            {
                var firstFile = filesEl[0];
                var sha1 = firstFile.TryGetProperty("hashes", out var hEl) && hEl.TryGetProperty("sha1", out var s1)
                    ? s1.GetString()
                    : null;

                if (!string.Equals(sha1, item.Sha1, StringComparison.OrdinalIgnoreCase))
                {
                    item.UpdateAvailableVersion = verNum;
                    item.UpdateDownloadUrl = firstFile.GetProperty("url").GetString();
                    item.UpdateSha1 = sha1;
                }
            }
        }
    }

    public async Task ToggleEnabledAsync(string instanceId, InstalledContentItem item, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(item.FilePath))
        {
            throw new FileNotFoundException("Content file not found.", item.FilePath);
        }

        await _backupPolicyService.TriggerAutoBackupIfEnabledAsync(instanceId, BackupTriggerType.PreModEdit, cancellationToken);

        var nextPath = item.IsEnabled
            ? item.FilePath + ".disabled"
            : item.FilePath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                ? item.FilePath[..^".disabled".Length]
                : item.FilePath;

        File.Move(item.FilePath, nextPath, overwrite: true);
        item.FilePath = nextPath;
        item.FileName = Path.GetFileName(nextPath);
        item.IsEnabled = !item.IsEnabled;
    }

    public async Task RemoveInstalledAsync(string instanceId, InstalledContentItem item, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(item.FilePath)) return;

        await _backupPolicyService.TriggerAutoBackupIfEnabledAsync(instanceId, BackupTriggerType.PreModEdit, cancellationToken);
        File.Delete(item.FilePath);
    }

    public async Task ImportLocalContentAsync(
        string instanceId,
        ContentCategory category,
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Selected file does not exist.", sourcePath);
        }

        await _backupPolicyService.TriggerAutoBackupIfEnabledAsync(instanceId, BackupTriggerType.PreModEdit, cancellationToken);

        var targetDir = GetCategoryDirectory(instanceId, category);
        Directory.CreateDirectory(targetDir);
        var dest = Path.Combine(targetDir, Path.GetFileName(sourcePath));
        File.Copy(sourcePath, dest, overwrite: true);
    }

    public async Task ExportInstalledContentAsync(
        string instanceId,
        ContentCategory category,
        string destinationZipPath,
        CancellationToken cancellationToken = default)
    {
        var sourceDir = GetCategoryDirectory(instanceId, category);
        Directory.CreateDirectory(sourceDir);

        if (File.Exists(destinationZipPath))
        {
            File.Delete(destinationZipPath);
        }

        await Task.Run(() => ZipFile.CreateFromDirectory(sourceDir, destinationZipPath, CompressionLevel.Optimal, includeBaseDirectory: false), cancellationToken);
    }

    public async Task<GameInstance> ImportMrpackAsync(
        string mrpackFilePath,
        string? overrideName = null,
        IProgress<LaunchProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(mrpackFilePath))
        {
            throw new FileNotFoundException("Selected .mrpack file does not exist.", mrpackFilePath);
        }

        progress?.Report(new LaunchProgressReport("Modpack", "Reading modrinth.index.json...", 0, 1, 5));

        using var archive = ZipFile.OpenRead(mrpackFilePath);
        var indexEntry = archive.GetEntry("modrinth.index.json")
            ?? throw new InvalidDataException("Invalid .mrpack archive: missing modrinth.index.json.");

        using var indexStream = indexEntry.Open();
        using var doc = await JsonDocument.ParseAsync(indexStream, cancellationToken: cancellationToken);
        var root = doc.RootElement;

        var packName = !string.IsNullOrWhiteSpace(overrideName)
            ? overrideName.Trim()
            : root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? "Imported Modpack" : "Imported Modpack";

        var deps = root.GetProperty("dependencies");
        var mcVersion = deps.GetProperty("minecraft").GetString()
            ?? throw new InvalidDataException(".mrpack dependencies missing 'minecraft' version.");

        ModLoaderType loaderType = ModLoaderType.Vanilla;
        string? loaderVersion = null;
        if (deps.TryGetProperty("fabric-loader", out var fab))
        {
            loaderType = ModLoaderType.Fabric;
            loaderVersion = fab.GetString();
        }
        else if (deps.TryGetProperty("neoforge", out var neo))
        {
            loaderType = ModLoaderType.NeoForge;
            loaderVersion = neo.GetString();
        }
        else if (deps.TryGetProperty("forge", out var forge))
        {
            loaderType = ModLoaderType.Forge;
            loaderVersion = forge.GetString();
        }

        var instance = await _instanceService.CreateAsync(new CreateInstanceRequest(
            Name: packName,
            MinecraftVersion: mcVersion,
            LoaderType: loaderType,
            LoaderVersion: loaderVersion,
            UseAutoMemory: true,
            MinMemoryMb: 1024,
            MaxMemoryMb: 4096,
            PerformanceMode: PerformanceMode.Compatibility,
            Notes: $"Imported from {Path.GetFileName(mrpackFilePath)}"));

        var instanceDir = _instanceService.GetInstanceDirectory(instance.Id);
        var instanceFullRoot = Path.GetFullPath(instanceDir);

        // Download modpack files
        var downloadTasks = new List<DownloadTaskItem>();
        if (root.TryGetProperty("files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var fileEl in filesEl.EnumerateArray())
            {
                if (fileEl.TryGetProperty("env", out var envEl) &&
                    envEl.TryGetProperty("client", out var cliEl) &&
                    string.Equals(cliEl.GetString(), "unsupported", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var relPath = fileEl.GetProperty("path").GetString();
                if (string.IsNullOrWhiteSpace(relPath)) continue;

                var dest = Path.GetFullPath(Path.Combine(instanceFullRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(instanceFullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Unsafe path in .mrpack: {relPath}");
                }

                var sha1 = fileEl.TryGetProperty("hashes", out var hEl) && hEl.TryGetProperty("sha1", out var s1)
                    ? s1.GetString()
                    : null;

                string? url = null;
                if (fileEl.TryGetProperty("downloads", out var dlEl) && dlEl.ValueKind == JsonValueKind.Array && dlEl.GetArrayLength() > 0)
                {
                    url = dlEl[0].GetString();
                }

                if (!string.IsNullOrWhiteSpace(url))
                {
                    downloadTasks.Add(new DownloadTaskItem(url!, dest, sha1));
                }
            }
        }

        await _downloader.DownloadBatchAsync(
            downloadTasks,
            maxConcurrency: 6,
            onItemCompleted: (done, total, file) =>
            {
                var pct = 10.0 + (done / (double)Math.Max(1, total)) * 80.0;
                progress?.Report(new LaunchProgressReport("Modpack", $"Downloading {done}/{total}: {file}", done, total, pct));
            },
            cancellationToken: cancellationToken);

        // Extract overrides/ and client-overrides/
        progress?.Report(new LaunchProgressReport("Modpack", "Extracting overrides...", 1, 1, 95));
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;

            string? relOverride = null;
            if (entry.FullName.StartsWith("overrides/", StringComparison.OrdinalIgnoreCase))
            {
                relOverride = entry.FullName["overrides/".Length..];
            }
            else if (entry.FullName.StartsWith("client-overrides/", StringComparison.OrdinalIgnoreCase))
            {
                relOverride = entry.FullName["client-overrides/".Length..];
            }

            if (string.IsNullOrWhiteSpace(relOverride)) continue;

            var dest = Path.GetFullPath(Path.Combine(instanceFullRoot, relOverride.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(instanceFullRoot, StringComparison.OrdinalIgnoreCase)) continue;

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }

        progress?.Report(new LaunchProgressReport("Modpack", $"Imported '{instance.Name}' cleanly.", 1, 1, 100));
        return instance;
    }

    private async Task<IReadOnlyList<ModSearchResult>> SearchModrinthAsync(
        string query,
        ContentCategory category,
        string? minecraftVersion,
        ModLoaderType? loaderType,
        CancellationToken cancellationToken)
    {
        var projectType = category switch
        {
            ContentCategory.Mods => "mod",
            ContentCategory.Shaders => "shader",
            ContentCategory.Datapacks => "datapack",
            ContentCategory.Modpacks => "modpack",
            _ => "mod"
        };

        var facets = new List<string[]> { new[] { $"project_type:{projectType}" } };
        if (!string.IsNullOrWhiteSpace(minecraftVersion))
        {
            facets.Add([$"versions:{minecraftVersion.Trim()}"]);
        }

        if (category == ContentCategory.Mods && loaderType is not null && loaderType != ModLoaderType.Vanilla)
        {
            var mapped = MapLoaderFilter(loaderType.Value);
            if (mapped.Length > 0)
            {
                facets.Add(mapped.Select(m => $"categories:{m}").ToArray());
            }
        }

        var facetsJson = JsonSerializer.Serialize(facets);
        var url = $"{ModrinthApiRoot}/search?query={Uri.EscapeDataString(query ?? string.Empty)}&facets={Uri.EscapeDataString(facetsJson)}&limit=20";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("SugarMinerGreen", "1.0"));

        using var resp = await _httpClient.SendAsync(req, cancellationToken);
        if ((int)resp.StatusCode == 429)
        {
            throw new InvalidOperationException("Modrinth API rate limit (300 req/min) reached. Please wait a minute before searching again.");
        }
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var results = new List<ModSearchResult>();

        if (doc.RootElement.TryGetProperty("hits", out var hits) && hits.ValueKind == JsonValueKind.Array)
        {
            foreach (var hit in hits.EnumerateArray())
            {
                var id = hit.GetProperty("project_id").GetString() ?? string.Empty;
                var slug = hit.TryGetProperty("slug", out var sl) ? sl.GetString() ?? id : id;
                var title = hit.GetProperty("title").GetString() ?? slug;
                var author = hit.TryGetProperty("author", out var au) ? au.GetString() ?? "Unknown" : "Unknown";
                var desc = hit.TryGetProperty("description", out var de) ? de.GetString() ?? string.Empty : string.Empty;
                var icon = hit.TryGetProperty("icon_url", out var ic) ? ic.GetString() : null;
                var downloads = hit.TryGetProperty("downloads", out var dl) ? dl.GetInt64() : 0;
                var license = hit.TryGetProperty("license", out var lic) ? lic.GetString() ?? "See Modrinth" : "See Modrinth";

                results.Add(new ModSearchResult(
                    PlatformSource.Modrinth,
                    id,
                    slug,
                    title,
                    author,
                    desc,
                    icon,
                    downloads,
                    license,
                    $"https://modrinth.com/{projectType}/{slug}"));
            }
        }

        return results;
    }

    private async Task<IReadOnlyList<ModVersionInfo>> GetModrinthVersionsAsync(
        string projectId,
        string? minecraftVersion,
        ModLoaderType? loaderType,
        CancellationToken cancellationToken)
    {
        var queryParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(minecraftVersion))
        {
            queryParts.Add($"game_versions={Uri.EscapeDataString(JsonSerializer.Serialize(new[] { minecraftVersion.Trim() }))}");
        }

        if (loaderType is not null && loaderType != ModLoaderType.Vanilla)
        {
            var mapped = MapLoaderFilter(loaderType.Value);
            if (mapped.Length > 0)
            {
                queryParts.Add($"loaders={Uri.EscapeDataString(JsonSerializer.Serialize(mapped))}");
            }
        }

        var qs = queryParts.Count > 0 ? "?" + string.Join("&", queryParts) : string.Empty;
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{ModrinthApiRoot}/project/{Uri.EscapeDataString(projectId)}/version{qs}");
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("SugarMinerGreen", "1.0"));

        using var resp = await _httpClient.SendAsync(req, cancellationToken);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var list = new List<ModVersionInfo>();

        foreach (var ver in doc.RootElement.EnumerateArray())
        {
            if (!ver.TryGetProperty("files", out var files) || files.GetArrayLength() == 0) continue;
            var primary = files[0];
            var fileName = primary.GetProperty("filename").GetString() ?? "mod.jar";
            var dlUrl = primary.GetProperty("url").GetString();
            if (string.IsNullOrWhiteSpace(dlUrl)) continue;

            var sha1 = primary.TryGetProperty("hashes", out var h) && h.TryGetProperty("sha1", out var s1) ? s1.GetString() : null;
            var size = primary.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0;

            var gameVersions = ver.GetProperty("game_versions").EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s != "").ToList();
            var loaders = ver.GetProperty("loaders").EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s != "").ToList();
            var deps = new List<ModDependencyRef>();
            if (ver.TryGetProperty("dependencies", out var depsEl) && depsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in depsEl.EnumerateArray())
                {
                    var pid = d.TryGetProperty("project_id", out var pe) ? pe.GetString() : null;
                    var dtype = d.TryGetProperty("dependency_type", out var dt) ? dt.GetString() ?? "optional" : "optional";
                    if (!string.IsNullOrWhiteSpace(pid)) deps.Add(new ModDependencyRef(pid!, dtype));
                }
            }

            list.Add(new ModVersionInfo(
                PlatformSource.Modrinth,
                projectId,
                ver.GetProperty("id").GetString() ?? "",
                ver.GetProperty("version_number").GetString() ?? "",
                gameVersions,
                loaders,
                fileName,
                dlUrl!,
                sha1,
                size,
                ver.TryGetProperty("date_published", out var dp) && dp.TryGetDateTimeOffset(out var dto) ? dto : DateTimeOffset.MinValue,
                deps));
        }

        return list;
    }

    private async Task<IReadOnlyList<ModSearchResult>> SearchCurseForgeAsync(
        string query,
        ContentCategory category,
        string? minecraftVersion,
        ModLoaderType? loaderType,
        CancellationToken cancellationToken)
    {
        var apiKey = await GetCurseForgeApiKeyAsync(cancellationToken);
        var classId = category switch
        {
            ContentCategory.Mods => 6,
            ContentCategory.Modpacks => 4471,
            ContentCategory.Shaders => 6552,
            ContentCategory.Datapacks => 6945,
            _ => 6
        };

        var url = $"{CurseForgeApiRoot}/mods/search?gameId=432&classId={classId}&pageSize=20&searchFilter={Uri.EscapeDataString(query ?? string.Empty)}";
        if (!string.IsNullOrWhiteSpace(minecraftVersion))
        {
            url += $"&gameVersion={Uri.EscapeDataString(minecraftVersion.Trim())}";
        }

        if (category == ContentCategory.Mods && loaderType is not null)
        {
            int? cfLoader = loaderType.Value switch
            {
                ModLoaderType.Forge => 1,
                ModLoaderType.Fabric => 4,
                ModLoaderType.NeoForge => 6,
                _ => null
            };
            if (cfLoader is not null) url += $"&modLoaderType={cfLoader.Value}";
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("x-api-key", apiKey);

        using var resp = await _httpClient.SendAsync(req, cancellationToken);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var list = new List<ModSearchResult>();

        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                var id = item.GetProperty("id").GetInt32().ToString();
                var slug = item.TryGetProperty("slug", out var sl) ? sl.GetString() ?? id : id;
                var name = item.GetProperty("name").GetString() ?? slug;
                var summary = item.TryGetProperty("summary", out var su) ? su.GetString() ?? "" : "";
                var downloads = item.TryGetProperty("downloadCount", out var dc) ? (long)dc.GetDouble() : 0;
                var author = item.TryGetProperty("authors", out var au) && au.ValueKind == JsonValueKind.Array && au.GetArrayLength() > 0
                    ? au[0].GetProperty("name").GetString() ?? "Unknown"
                    : "Unknown";
                var logo = item.TryGetProperty("logo", out var lg) && lg.ValueKind == JsonValueKind.Object && lg.TryGetProperty("thumbnailUrl", out var tu)
                    ? tu.GetString()
                    : null;
                var webUrl = item.TryGetProperty("links", out var lk) && lk.TryGetProperty("websiteUrl", out var wu)
                    ? wu.GetString() ?? $"https://www.curseforge.com/minecraft/mc-mods/{slug}"
                    : $"https://www.curseforge.com/minecraft/mc-mods/{slug}";

                list.Add(new ModSearchResult(
                    PlatformSource.CurseForge,
                    id,
                    slug,
                    name,
                    author,
                    summary,
                    logo,
                    downloads,
                    "CurseForge License",
                    webUrl));
            }
        }

        return list;
    }

    private async Task<IReadOnlyList<ModVersionInfo>> GetCurseForgeFilesAsync(
        string projectId,
        string? minecraftVersion,
        CancellationToken cancellationToken)
    {
        var apiKey = await GetCurseForgeApiKeyAsync(cancellationToken);
        var url = $"{CurseForgeApiRoot}/mods/{Uri.EscapeDataString(projectId)}/files?pageSize=20";
        if (!string.IsNullOrWhiteSpace(minecraftVersion))
        {
            url += $"&gameVersion={Uri.EscapeDataString(minecraftVersion.Trim())}";
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("x-api-key", apiKey);

        using var resp = await _httpClient.SendAsync(req, cancellationToken);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var list = new List<ModVersionInfo>();

        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var file in data.EnumerateArray())
            {
                var dlUrl = file.TryGetProperty("downloadUrl", out var du) ? du.GetString() : null;
                if (string.IsNullOrWhiteSpace(dlUrl)) continue;

                var fileName = file.GetProperty("fileName").GetString() ?? "mod.jar";
                var displayName = file.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? fileName : fileName;
                var size = file.TryGetProperty("fileLength", out var fl) ? fl.GetInt64() : 0;
                var gameVersions = file.TryGetProperty("gameVersions", out var gv) && gv.ValueKind == JsonValueKind.Array
                    ? gv.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s != "").ToList()
                    : [];

                string? sha1 = null;
                if (file.TryGetProperty("hashes", out var hashes) && hashes.ValueKind == JsonValueKind.Array)
                {
                    foreach (var h in hashes.EnumerateArray())
                    {
                        if (h.TryGetProperty("algo", out var algo) && algo.GetInt32() == 1)
                        {
                            sha1 = h.GetProperty("value").GetString();
                            break;
                        }
                    }
                }

                list.Add(new ModVersionInfo(
                    PlatformSource.CurseForge,
                    projectId,
                    file.GetProperty("id").GetInt32().ToString(),
                    displayName,
                    gameVersions,
                    [],
                    fileName,
                    dlUrl!,
                    sha1,
                    size,
                    file.TryGetProperty("fileDate", out var fd) && fd.TryGetDateTimeOffset(out var dto) ? dto : DateTimeOffset.MinValue,
                    []));
            }
        }

        return list;
    }

    private async Task<string> GetCurseForgeApiKeyAsync(CancellationToken cancellationToken)
    {
        var settings = await _settingsRepository.LoadAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(settings.ProtectedCurseForgeApiKey))
        {
            throw new InvalidOperationException(
                "CurseForge requires an official Overwolf 3rd Party API Key (per CurseForge ToS & creator attribution rules). Enter your API key in Settings, or use Modrinth.");
        }

        var key = _secretProtector.Unprotect(settings.ProtectedCurseForgeApiKey);
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidOperationException("CurseForge API key is empty or invalid.");
        }

        return key;
    }

    private string GetCategoryDirectory(string instanceId, ContentCategory category)
    {
        var root = _instanceService.GetInstanceDirectory(instanceId);
        return category switch
        {
            ContentCategory.Mods => Path.Combine(root, "mods"),
            ContentCategory.Shaders => Path.Combine(root, "shaderpacks"),
            ContentCategory.Datapacks => Path.Combine(root, "datapacks"),
            _ => root
        };
    }

    private static string[] MapLoaderFilter(ModLoaderType loaderType) => loaderType switch
    {
        ModLoaderType.Fabric => ["fabric"],
        ModLoaderType.Forge => ["forge"],
        ModLoaderType.NeoForge => ["neoforge"],
        ModLoaderType.Forbric => ["fabric", "forge", "neoforge"],
        _ => []
    };

    private static void InspectArchiveMetadata(string archivePath, InstalledContentItem item)
    {
        try
        {
            using var zip = ZipFile.OpenRead(archivePath);

            var fabricEntry = zip.GetEntry("fabric.mod.json");
            if (fabricEntry is not null)
            {
                using var s = fabricEntry.Open();
                using var doc = JsonDocument.Parse(s);
                var r = doc.RootElement;
                item.ModId = r.TryGetProperty("id", out var idEl) ? idEl.GetString() : item.ModId;
                item.DisplayName = r.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? item.DisplayName : item.DisplayName;
                item.Version = r.TryGetProperty("version", out var vEl) ? vEl.GetString() : item.Version;
                item.DeclaredLoaders = ["fabric"];

                if (r.TryGetProperty("depends", out var depEl) &&
                    depEl.TryGetProperty("minecraft", out var mcDep))
                {
                    item.DeclaredMinecraftVersions = mcDep.ValueKind == JsonValueKind.Array
                        ? mcDep.EnumerateArray().Select(e => e.GetString() ?? "").Where(x => x != "").ToList()
                        : [mcDep.GetString() ?? ""];
                }
                return;
            }

            var neoEntry = zip.GetEntry("META-INF/neoforge.mods.toml");
            var forgeEntry = zip.GetEntry("META-INF/mods.toml");
            var tomlEntry = neoEntry ?? forgeEntry;
            if (tomlEntry is not null)
            {
                using var sr = new StreamReader(tomlEntry.Open());
                var text = sr.ReadToEnd();
                item.DeclaredLoaders = neoEntry is not null ? ["neoforge"] : ["forge"];
                var mId = TomlModIdRegex().Match(text);
                if (mId.Success) item.ModId = mId.Groups[1].Value;
                var mName = TomlDisplayNameRegex().Match(text);
                if (mName.Success) item.DisplayName = mName.Groups[1].Value;
                var mVer = TomlVersionRegex().Match(text);
                if (mVer.Success) item.Version = mVer.Groups[1].Value;
                return;
            }

            var packEntry = zip.GetEntry("pack.mcmeta");
            if (packEntry is not null)
            {
                using var s = packEntry.Open();
                using var doc = JsonDocument.Parse(s);
                if (doc.RootElement.TryGetProperty("pack", out var pk) &&
                    pk.TryGetProperty("pack_format", out var pf))
                {
                    item.Version = $"pack_format {pf}";
                }
            }
        }
        catch
        {
            // Ignore malformed mod archives
        }
    }
}
