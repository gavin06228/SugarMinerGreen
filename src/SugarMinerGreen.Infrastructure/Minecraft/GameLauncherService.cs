using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Minecraft;

/// <summary>
/// Prepares game files, verifies SHA-1 hashes, installs mod loaders, and launches Minecraft directly.
/// </summary>
public sealed class GameLauncherService : IGameLauncherService
{
    private readonly IAppPaths _paths;
    private readonly IJavaDetectorService _javaDetector;
    private readonly IHardwareDetectorService _hardwareDetector;
    private readonly IMojangManifestService _manifestService;
    private readonly IModLoaderInstallerService _loaderInstaller;
    private readonly IInstanceRepository _instanceRepository;
    private readonly ICrashAnalyzerService _crashAnalyzer;
    private readonly IBackupPolicyService _backupPolicy;
    private readonly INotificationService _notificationService;
    private readonly Sha1DownloadService _downloader;

    private Process? _activeProcess;

    public GameLauncherService(
        IAppPaths paths,
        HttpClient httpClient,
        IJavaDetectorService javaDetector,
        IHardwareDetectorService hardwareDetector,
        IMojangManifestService manifestService,
        IModLoaderInstallerService loaderInstaller,
        IInstanceRepository instanceRepository,
        ICrashAnalyzerService crashAnalyzer,
        IBackupPolicyService backupPolicy,
        INotificationService notificationService)
    {
        _paths = paths;
        _javaDetector = javaDetector;
        _hardwareDetector = hardwareDetector;
        _manifestService = manifestService;
        _loaderInstaller = loaderInstaller;
        _instanceRepository = instanceRepository;
        _crashAnalyzer = crashAnalyzer;
        _backupPolicy = backupPolicy;
        _notificationService = notificationService;
        _downloader = new Sha1DownloadService(httpClient);
    }

    public event EventHandler<string>? LogLineReceived;
    public event EventHandler<MascotState>? MascotStateChanged;

    public bool IsGameRunning => _activeProcess is { HasExited: false };

    public void StopRunningGame()
    {
        try
        {
            if (_activeProcess is { HasExited: false } proc)
            {
                proc.Kill(entireProcessTree: true);
                EmitLog("[SugarMinerGreen] Stop signal sent to Minecraft process.");
            }
        }
        catch (Exception ex)
        {
            EmitLog($"[SugarMinerGreen] Unable to stop process: {ex.Message}");
        }
    }

    public async Task<LaunchResult> LaunchInstanceAsync(
        GameInstance instance,
        LaunchAccount account,
        IProgress<LaunchProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (IsGameRunning)
        {
            throw new InvalidOperationException("A Minecraft process is already running.");
        }

        MascotStateChanged?.Invoke(this, MascotState.Downloading);

        try
        {
            // 1. Ensure base Minecraft JSON & update OfficialJavaMajorVersion metadata
            progress?.Report(new LaunchProgressReport("Metadata", $"Fetching Mojang metadata for {instance.MinecraftVersion}...", 0, 1, 5));
            await _manifestService.EnsureVersionJsonAsync(instance.MinecraftVersion, cancellationToken);

            var versionsRoot = Path.Combine(_paths.SharedDirectory, "versions");
            var baseProfile = VersionProfileResolver.Resolve(versionsRoot, instance.MinecraftVersion);

            if (baseProfile.OfficialJavaMajorVersion is int officialJava &&
                instance.OfficialJavaMajorVersion != officialJava)
            {
                instance.OfficialJavaMajorVersion = officialJava;
                instance.UpdatedAtUtc = DateTimeOffset.UtcNow;
                await _instanceRepository.SaveAsync(instance, cancellationToken);
                EmitLog($"[Metadata] Updated official Java requirement for {instance.MinecraftVersion}: Java {officialJava}+");
            }

            // 2. Detect & validate Java
            var javas = await _javaDetector.DetectAllAsync(cancellationToken: cancellationToken);
            var selectedJava = _javaDetector.SelectBestJava(instance, javas);
            var javaCheck = _javaDetector.EvaluateCompatibility(instance, selectedJava);
            if (!javaCheck.IsCompatible || selectedJava is null)
            {
                throw new InvalidOperationException(javaCheck.DetailText);
            }

            EmitLog($"[Java] Using {selectedJava.DisplayLabel} ({selectedJava.ExecutablePath})");

            // 3. Ensure Mod Loader installed and resolve merged profile
            var effectiveProfileId = await _loaderInstaller.EnsureLoaderInstalledAsync(
                instance,
                selectedJava.ExecutablePath,
                progress,
                cancellationToken);

            // Persist any auto-resolved LoaderVersion
            instance.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await _instanceRepository.SaveAsync(instance, cancellationToken);

            var profile = VersionProfileResolver.Resolve(versionsRoot, effectiveProfileId);

            // 4. Download client.jar
            var clientJarPath = Path.Combine(versionsRoot, profile.BaseVersionId, $"{profile.BaseVersionId}.jar");
            if (!string.IsNullOrWhiteSpace(profile.ClientJarUrl))
            {
                progress?.Report(new LaunchProgressReport("Client", $"Verifying client {profile.BaseVersionId}.jar...", 0, 1, 30));
                await _downloader.EnsureDownloadedAsync(
                    new DownloadTaskItem(profile.ClientJarUrl, clientJarPath, profile.ClientJarSha1),
                    cancellationToken);
            }

            // 5. Download libraries & extract Windows natives cleanly
            var librariesRoot = Path.Combine(_paths.SharedDirectory, "libraries");
            var nativesDir = Path.Combine(_paths.SharedDirectory, "natives", instance.Id);
            if (Directory.Exists(nativesDir))
            {
                try { Directory.Delete(nativesDir, recursive: true); } catch { }
            }
            var nativesJavaDir = Path.Combine(nativesDir, "java");
            Directory.CreateDirectory(nativesDir);
            Directory.CreateDirectory(nativesJavaDir);
            Directory.CreateDirectory(Path.Combine(nativesDir, "jna"));
            Directory.CreateDirectory(Path.Combine(nativesDir, "lwjgl"));
            Directory.CreateDirectory(Path.Combine(nativesDir, "netty"));

            var libDownloads = profile.Libraries
                .Where(l => !string.IsNullOrWhiteSpace(l.DownloadUrl))
                .Select(l => new DownloadTaskItem(
                    l.DownloadUrl!,
                    Path.Combine(librariesRoot, l.RelativePath.Replace('/', Path.DirectorySeparatorChar)),
                    l.Sha1))
                .ToList();

            progress?.Report(new LaunchProgressReport("Libraries", $"Downloading/verifying {libDownloads.Count} libraries...", 0, libDownloads.Count, 35));
            await _downloader.DownloadBatchAsync(
                libDownloads,
                maxConcurrency: 8,
                onItemCompleted: (done, total, file) =>
                {
                    var pct = 35.0 + (done / (double)Math.Max(1, total)) * 25.0;
                    progress?.Report(new LaunchProgressReport("Libraries", $"Library {done}/{total}: {file}", done, total, pct));
                },
                cancellationToken: cancellationToken);

            foreach (var nativeLib in profile.Libraries.Where(l => l.IsNative))
            {
                var jarPath = Path.Combine(librariesRoot, nativeLib.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(jarPath))
                {
                    ExtractNatives(jarPath, nativesDir);
                    ExtractNatives(jarPath, nativesJavaDir);
                }
            }

            // 6. Download asset index & objects
            var assetsRoot = Path.Combine(_paths.SharedDirectory, "assets");
            var assetIndexId = profile.AssetIndexId ?? instance.MinecraftVersion;
            if (!string.IsNullOrWhiteSpace(profile.AssetIndexUrl))
            {
                var indexPath = Path.Combine(assetsRoot, "indexes", $"{assetIndexId}.json");
                await _downloader.EnsureDownloadedAsync(
                    new DownloadTaskItem(profile.AssetIndexUrl, indexPath, profile.AssetIndexSha1),
                    cancellationToken);

                var assetTasks = BuildAssetDownloads(indexPath, assetsRoot);
                progress?.Report(new LaunchProgressReport("Assets", $"Verifying {assetTasks.Count} game assets...", 0, assetTasks.Count, 60));

                await _downloader.DownloadBatchAsync(
                    assetTasks,
                    maxConcurrency: 8,
                    onItemCompleted: (done, total, file) =>
                    {
                        var pct = 60.0 + (done / (double)Math.Max(1, total)) * 35.0;
                        if (done == total || done % 25 == 0)
                        {
                            progress?.Report(new LaunchProgressReport("Assets", $"Assets {done}/{total}", done, total, pct));
                        }
                    },
                    cancellationToken: cancellationToken);
            }

            // 7. Build JVM & Game Arguments
            var instanceDir = Path.Combine(_paths.InstancesDirectory, instance.Id);
            Directory.CreateDirectory(instanceDir);

            int minMem = instance.MinMemoryMb;
            int maxMem = instance.MaxMemoryMb;
            if (instance.UseAutoMemory)
            {
                var hw = await _hardwareDetector.DetectAsync(instanceDir, cancellationToken);
                var rec = _hardwareDetector.CalculateMemoryRecommendation(hw, instance.LoaderType);
                minMem = rec.RecommendedMinMb;
                maxMem = rec.RecommendedMaxMb;
            }

            var classpathEntries = profile.Libraries
                .Where(l => l.IncludeOnClasspath)
                .Select(l => Path.Combine(librariesRoot, l.RelativePath.Replace('/', Path.DirectorySeparatorChar)))
                .Where(File.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (File.Exists(clientJarPath))
            {
                classpathEntries.Add(clientJarPath);
            }

            var classpath = string.Join(Path.PathSeparator, classpathEntries);
            var placeholders = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["${auth_player_name}"] = account.Username,
                ["${version_name}"] = profile.ProfileId,
                ["${game_directory}"] = instanceDir,
                ["${assets_root}"] = assetsRoot,
                ["${assets_index_name}"] = assetIndexId,
                ["${auth_uuid}"] = account.Uuid,
                ["${auth_access_token}"] = account.AccessToken,
                ["${user_type}"] = account.UserType,
                ["${version_type}"] = $"SugarMinerGreen/{profile.VersionType}",
                ["${natives_directory}"] = nativesDir,
                ["${launcher_name}"] = "SugarMinerGreen",
                ["${launcher_version}"] = "1.0.0",
                ["${classpath}"] = classpath,
                ["${library_directory}"] = librariesRoot,
                ["${classpath_separator}"] = Path.PathSeparator.ToString()
            };

            var argList = new List<string>
            {
                $"-Xms{minMem}M",
                $"-Xmx{maxMem}M"
            };

            if (!string.IsNullOrWhiteSpace(account.AuthlibInjectorJarPath) &&
                !string.IsNullOrWhiteSpace(account.YggdrasilApiRoot) &&
                File.Exists(account.AuthlibInjectorJarPath))
            {
                argList.Add($"-javaagent:{account.AuthlibInjectorJarPath}={account.YggdrasilApiRoot}");
            }

            argList.AddRange(GetPerformanceModeJvmFlags(instance.PerformanceMode));

            foreach (var token in profile.JvmArguments)
            {
                argList.Add(Substitute(token, placeholders));
            }

            // Ensure -Djava.library.path and -cp exist even if child profile customized args
            if (!argList.Any(a => a.StartsWith("-Djava.library.path=", StringComparison.Ordinal)))
            {
                argList.Add($"-Djava.library.path={nativesDir}");
            }

            if (!argList.Contains("-cp", StringComparer.Ordinal) && !argList.Contains("-classpath", StringComparer.Ordinal))
            {
                argList.Add("-cp");
                argList.Add(classpath);
            }

            argList.Add(profile.MainClass);

            foreach (var token in profile.GameArguments)
            {
                argList.Add(Substitute(token, placeholders));
            }

            // 8. Pre-launch auto backup (if enabled) & start Minecraft Process directly
            await _backupPolicy.TriggerAutoBackupIfEnabledAsync(instance.Id, BackupTriggerType.PreLaunch, cancellationToken);

            progress?.Report(new LaunchProgressReport("Launching", $"Starting {instance.Name} ({profile.ProfileId})...", 1, 1, 100));
            MascotStateChanged?.Invoke(this, MascotState.Launching);

            instance.LastPlayedAtUtc = DateTimeOffset.UtcNow;
            await _instanceRepository.SaveAsync(instance, cancellationToken);

            var psi = new ProcessStartInfo
            {
                FileName = selectedJava.ExecutablePath,
                WorkingDirectory = instanceDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (var arg in argList)
            {
                psi.ArgumentList.Add(arg);
            }

            EmitLog($"[Launch] Profile={profile.ProfileId}, MainClass={profile.MainClass}, RAM={minMem}-{maxMem}MB, Mode={instance.PerformanceMode}");

            var logHistory = new List<string>();
            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _activeProcess = process;

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (logHistory)
                {
                    logHistory.Add(e.Data);
                    if (logHistory.Count > 500) logHistory.RemoveAt(0);
                }
                EmitLog(e.Data);
            };

            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                var line = $"[ERR] {e.Data}";
                lock (logHistory)
                {
                    logHistory.Add(line);
                    if (logHistory.Count > 500) logHistory.RemoveAt(0);
                }
                EmitLog(line);
            };

            if (!process.Start())
            {
                throw new InvalidOperationException("Failed to start Java process.");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            await process.WaitForExitAsync(cancellationToken);
            int exitCode = process.ExitCode;
            _activeProcess = null;

            EmitLog($"[Process] Minecraft exited with code {exitCode}.");

            if (exitCode == 0)
            {
                MascotStateChanged?.Invoke(this, MascotState.Idle);
                return new LaunchResult(true, exitCode, null);
            }

            MascotStateChanged?.Invoke(this, MascotState.Crashed);
            List<string> snapshot;
            lock (logHistory)
            {
                snapshot = [.. logHistory];
            }

            var diagnosis = _crashAnalyzer.Analyze(exitCode, snapshot, instanceDir);
            await _notificationService.NotifyAsync(
                NotificationCategory.GameCrashed,
                $"Minecraft Crashed ({instance.Name})",
                diagnosis.SummaryTitle,
                CancellationToken.None);
            return new LaunchResult(false, exitCode, diagnosis);
        }
        catch
        {
            _activeProcess = null;
            MascotStateChanged?.Invoke(this, MascotState.Crashed);
            throw;
        }
    }

    private void EmitLog(string line) => LogLineReceived?.Invoke(this, line);

    private static string Substitute(string raw, IReadOnlyDictionary<string, string> placeholders)
    {
        var result = raw;
        foreach (var (key, value) in placeholders)
        {
            if (result.Contains(key, StringComparison.Ordinal))
            {
                result = result.Replace(key, value, StringComparison.Ordinal);
            }
        }

        return result;
    }

    private static IEnumerable<string> GetPerformanceModeJvmFlags(PerformanceMode mode) => mode switch
    {
        PerformanceMode.Compatibility => ["-XX:+UseG1GC"],
        PerformanceMode.Balanced =>
        [
            "-XX:+UseG1GC",
            "-XX:MaxGCPauseMillis=50",
            "-XX:+ParallelRefProcEnabled"
        ],
        PerformanceMode.HighPerformance =>
        [
            "-XX:+UseG1GC",
            "-XX:+UnlockExperimentalVMOptions",
            "-XX:G1NewSizePercent=20",
            "-XX:G1ReservePercent=20",
            "-XX:MaxGCPauseMillis=35",
            "-XX:+ParallelRefProcEnabled"
        ],
        _ => ["-XX:+UseG1GC"]
    };

    private static List<DownloadTaskItem> BuildAssetDownloads(string indexPath, string assetsRoot)
    {
        var tasks = new List<DownloadTaskItem>();
        using var doc = JsonDocument.Parse(File.ReadAllText(indexPath));
        if (!doc.RootElement.TryGetProperty("objects", out var objectsEl) ||
            objectsEl.ValueKind != JsonValueKind.Object)
        {
            return tasks;
        }

        var seenHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in objectsEl.EnumerateObject())
        {
            var hash = prop.Value.GetProperty("hash").GetString();
            if (string.IsNullOrWhiteSpace(hash) || hash.Length < 2 || !seenHashes.Add(hash))
            {
                continue;
            }

            var prefix = hash[..2];
            var url = $"https://resources.download.minecraft.net/{prefix}/{hash}";
            var dest = Path.Combine(assetsRoot, "objects", prefix, hash);
            tasks.Add(new DownloadTaskItem(url, dest, hash));
        }

        return tasks;
    }

    private static void ExtractNatives(string jarPath, string nativesDir)
    {
        using var archive = ZipFile.OpenRead(jarPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) ||
                entry.FullName.StartsWith("META-INF", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var dest = Path.Combine(nativesDir, entry.Name);
                entry.ExtractToFile(dest, overwrite: true);
            }
        }
    }
}
