using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;
using SugarMinerGreen.Infrastructure.Persistence;

namespace SugarMinerGreen.Infrastructure.SystemDetection;

/// <summary>
/// Scans Windows PATH, environment variables, registry, common JDK directories,
/// Minecraft launcher runtimes, and user-added paths to discover and validate Java runtimes.
/// </summary>
public sealed class JavaDetectorService : IJavaDetectorService
{
    private readonly SqliteDatabaseInitializer _initializer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<JavaRuntimeInfo>? _cachedRuntimes;

    public JavaDetectorService(IAppPaths paths)
    {
        _initializer = new SqliteDatabaseInitializer(paths.DatabasePath);
    }

    public async Task<IReadOnlyList<JavaRuntimeInfo>> DetectAllAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && _cachedRuntimes is not null)
        {
            return _cachedRuntimes;
        }

        await _initializer.InitializeAsync(cancellationToken);

        var candidates = new Dictionary<string, JavaDiscoverySource>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string? exePath, JavaDiscoverySource source)
        {
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return;
            }

            try
            {
                var normalized = Path.GetFullPath(exePath.Trim('"'));
                if (File.Exists(normalized) && !candidates.ContainsKey(normalized))
                {
                    candidates[normalized] = source;
                }
            }
            catch
            {
                // Ignore malformed paths
            }
        }

        // 1. User custom Java paths from SQLite
        foreach (var customPath in await LoadCustomPathsAsync(cancellationToken))
        {
            AddCandidate(customPath, JavaDiscoverySource.UserCustom);
        }

        // 2. JAVA_HOME
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
        {
            AddJavaFromHome(javaHome, JavaDiscoverySource.JavaHome, AddCandidate);
        }

        // 3. PATH
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = segment.Trim();
                AddCandidate(Path.Combine(trimmed, "javaw.exe"), JavaDiscoverySource.Path);
                AddCandidate(Path.Combine(trimmed, "java.exe"), JavaDiscoverySource.Path);
            }
        }

        // 4. Windows Registry
        if (OperatingSystem.IsWindows())
        {
            ScanWindowsRegistry(AddCandidate);
        }

        // 5. Common Windows JDK/JRE directories
        foreach (var root in GetCommonJavaRoots())
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    AddJavaFromHome(dir, JavaDiscoverySource.CommonDirectory, AddCandidate);
                }
            }
            catch
            {
                // Ignore inaccessible directories
            }
        }

        // 6. Official Minecraft Launcher bundled runtimes
        foreach (var mcRuntimeRoot in GetOfficialLauncherRuntimeRoots())
        {
            if (!Directory.Exists(mcRuntimeRoot))
            {
                continue;
            }

            try
            {
                foreach (var exe in Directory.EnumerateFiles(mcRuntimeRoot, "javaw.exe", SearchOption.AllDirectories))
                {
                    AddCandidate(exe, JavaDiscoverySource.OfficialLauncher);
                }
            }
            catch
            {
                // Ignore inaccessible directories
            }
        }

        var results = new List<JavaRuntimeInfo>();
        foreach (var (exePath, source) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = await ValidateExecutableAsync(exePath, source, cancellationToken);
            if (info is not null && info.IsValid)
            {
                results.Add(info);
            }
        }

        // Group same Java home (prefer javaw.exe over java.exe)
        var deduped = results
            .GroupBy(r => r.JavaHome, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.ExecutablePath.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase)).First())
            .OrderByDescending(r => r.MajorVersion)
            .ThenByDescending(r => r.Is64Bit)
            .ThenBy(r => r.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _cachedRuntimes = deduped;
        return deduped;
    }

    public async Task<JavaRuntimeInfo?> ValidateExecutableAsync(
        string executablePath,
        JavaDiscoverySource source = JavaDiscoverySource.UserCustom,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(executablePath);
        var binDir = Path.GetDirectoryName(fullPath) ?? string.Empty;
        var javaHome = Path.GetFileName(binDir).Equals("bin", StringComparison.OrdinalIgnoreCase)
            ? (Directory.GetParent(binDir)?.FullName ?? binDir)
            : binDir;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fullPath,
                Arguments = "-XshowSettings:properties -version",
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));

            var stdErrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            var stdOutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token);
            var combined = await stdErrTask + Environment.NewLine + await stdOutTask;

            var parsed = JavaVersionParser.ParseJavaOutput(combined);
            if (!parsed.Success)
            {
                return new JavaRuntimeInfo
                {
                    Id = fullPath.ToLowerInvariant(),
                    ExecutablePath = fullPath,
                    JavaHome = javaHome,
                    Source = source,
                    IsValid = false,
                    ValidationError = "Unable to parse java -version output."
                };
            }

            return new JavaRuntimeInfo
            {
                Id = fullPath.ToLowerInvariant(),
                ExecutablePath = fullPath,
                JavaHome = javaHome,
                VersionString = parsed.VersionString,
                MajorVersion = parsed.MajorVersion,
                Vendor = parsed.Vendor,
                Is64Bit = parsed.Is64Bit,
                Source = source,
                IsValid = true
            };
        }
        catch (Exception ex)
        {
            return new JavaRuntimeInfo
            {
                Id = fullPath.ToLowerInvariant(),
                ExecutablePath = fullPath,
                JavaHome = javaHome,
                Source = source,
                IsValid = false,
                ValidationError = ex.Message
            };
        }
    }

    public async Task<JavaRuntimeInfo> AddCustomJavaAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        var validated = await ValidateExecutableAsync(executablePath, JavaDiscoverySource.UserCustom, cancellationToken);
        if (validated is null || !validated.IsValid)
        {
            throw new InvalidOperationException(validated?.ValidationError ?? "Selected file is not a valid Java executable.");
        }

        await _initializer.InitializeAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR REPLACE INTO CustomJavaPaths (ExecutablePath, AddedAtUtc)
                VALUES ($path, $addedAt);
                """;
            cmd.Parameters.AddWithValue("$path", validated.ExecutablePath);
            cmd.Parameters.AddWithValue("$addedAt", DateTime.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        _cachedRuntimes = null;
        return validated;
    }

    public async Task RemoveCustomJavaAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        await _initializer.InitializeAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM CustomJavaPaths WHERE ExecutablePath = $path;";
            cmd.Parameters.AddWithValue("$path", Path.GetFullPath(executablePath));
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        _cachedRuntimes = null;
    }

    public JavaRequirement ResolveJavaRequirement(GameInstance instance) =>
        JavaVersionParser.ResolveRequirement(instance);

    public JavaCompatibilityResult EvaluateCompatibility(GameInstance instance, JavaRuntimeInfo? runtime)
    {
        var req = ResolveJavaRequirement(instance);

        if (runtime is null || !runtime.IsValid)
        {
            return new JavaCompatibilityResult(
                IsCompatible: false,
                Severity: CompatibilitySeverity.Error,
                MessageKey: "Java_Missing",
                DetailText: $"No compatible Java {req.RequiredMajorVersion}+ runtime selected or detected.");
        }

        if (runtime.MajorVersion < req.RequiredMajorVersion)
        {
            return new JavaCompatibilityResult(
                IsCompatible: false,
                Severity: CompatibilitySeverity.Error,
                MessageKey: "Java_TooOld",
                DetailText: $"Instance requires Java {req.RequiredMajorVersion}+, but selected runtime is Java {runtime.MajorVersion}.");
        }

        if (!runtime.Is64Bit && instance.MaxMemoryMb > 1536)
        {
            return new JavaCompatibilityResult(
                IsCompatible: false,
                Severity: CompatibilitySeverity.Error,
                MessageKey: "Java_32BitMemoryLimit",
                DetailText: $"32-bit Java cannot safely allocate {instance.MaxMemoryMb} MB RAM. Switch to 64-bit Java.");
        }

        // Legacy MC <= 1.16.5 runs best on Java 8; newer Java 17+ can break legacy Forge/ASM mods
        if (req.RequiredMajorVersion == 8 && runtime.MajorVersion >= 17)
        {
            return new JavaCompatibilityResult(
                IsCompatible: true,
                Severity: CompatibilitySeverity.Warning,
                MessageKey: "Java_TooNewForLegacy",
                DetailText: $"Minecraft {instance.MinecraftVersion} targets Java 8; Java {runtime.MajorVersion} may cause legacy loader/mod errors.");
        }

        return new JavaCompatibilityResult(
            IsCompatible: true,
            Severity: CompatibilitySeverity.Ok,
            MessageKey: "Java_Compatible",
            DetailText: $"Java {runtime.MajorVersion} ({(runtime.Is64Bit ? "64-bit" : "32-bit")}) matches requirement ({req.SourceDescription}).");
    }

    public JavaRuntimeInfo? SelectBestJava(GameInstance instance, IReadOnlyList<JavaRuntimeInfo> runtimes)
    {
        if (!string.IsNullOrWhiteSpace(instance.PreferredJavaPath))
        {
            var preferred = runtimes.FirstOrDefault(r =>
                string.Equals(r.ExecutablePath, instance.PreferredJavaPath, StringComparison.OrdinalIgnoreCase));
            if (preferred is not null)
            {
                return preferred;
            }
        }

        var req = ResolveJavaRequirement(instance);
        var valid64 = runtimes.Where(r => r.IsValid && r.Is64Bit).ToList();
        var pool = valid64.Count > 0 ? valid64 : runtimes.Where(r => r.IsValid).ToList();

        // Exact major version match first, then closest higher major version
        return pool.FirstOrDefault(r => r.MajorVersion == req.RequiredMajorVersion)
               ?? pool.Where(r => r.MajorVersion >= req.RequiredMajorVersion)
                      .OrderBy(r => r.MajorVersion)
                      .FirstOrDefault()
               ?? pool.FirstOrDefault();
    }

    private async Task<List<string>> LoadCustomPathsAsync(CancellationToken cancellationToken)
    {
        var list = new List<string>();
        await using var conn = new SqliteConnection(_initializer.ConnectionString);
        await conn.OpenAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ExecutablePath FROM CustomJavaPaths;";
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }

    private static void AddJavaFromHome(
        string homeDir,
        JavaDiscoverySource source,
        Action<string?, JavaDiscoverySource> add)
    {
        add(Path.Combine(homeDir, "bin", "javaw.exe"), source);
        add(Path.Combine(homeDir, "bin", "java.exe"), source);
    }

    private static IEnumerable<string> GetCommonJavaRoots()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string[] vendorFolders =
        [
            "Java", "Eclipse Adoptium", "AdoptOpenJDK", "Microsoft", "Zulu", "BellSoft", "Amazon Corretto", "Semeru"
        ];

        foreach (var vendor in vendorFolders)
        {
            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                yield return Path.Combine(programFiles, vendor);
            }

            if (!string.IsNullOrWhiteSpace(programFilesX86))
            {
                yield return Path.Combine(programFilesX86, vendor);
            }
        }

        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            yield return Path.Combine(userProfile, ".jdks");
        }
    }

    private static IEnumerable<string> GetOfficialLauncherRuntimeRoots()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            yield return Path.Combine(localAppData, "Packages", "Microsoft.4297127D64EC6_8wekyb3d8bbwe", "LocalCache", "Local", "runtime");
        }

        if (!string.IsNullOrWhiteSpace(programFilesX86))
        {
            yield return Path.Combine(programFilesX86, "Minecraft Launcher", "runtime");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ScanWindowsRegistry(Action<string?, JavaDiscoverySource> add)
    {
        string[] registryKeys =
        [
            @"SOFTWARE\JavaSoft\JDK",
            @"SOFTWARE\JavaSoft\Java Development Kit",
            @"SOFTWARE\JavaSoft\Java Runtime Environment",
            @"SOFTWARE\Eclipse Adoptium\JDK",
            @"SOFTWARE\Microsoft\JDK",
            @"SOFTWARE\Azul Systems\Zulu"
        ];

        foreach (var subKeyPath in registryKeys)
        {
            try
            {
                using var baseKey = Registry.LocalMachine.OpenSubKey(subKeyPath);
                if (baseKey is null)
                {
                    continue;
                }

                foreach (var versionName in baseKey.GetSubKeyNames())
                {
                    using var versionKey = baseKey.OpenSubKey(versionName);
                    if (versionKey is null)
                    {
                        continue;
                    }

                    var javaHome = versionKey.GetValue("JavaHome") as string;
                    if (!string.IsNullOrWhiteSpace(javaHome))
                    {
                        AddJavaFromHome(javaHome, JavaDiscoverySource.Registry, add);
                    }

                    using var msiKey = versionKey.OpenSubKey(@"hotspot\MSI");
                    var msiPath = msiKey?.GetValue("Path") as string;
                    if (!string.IsNullOrWhiteSpace(msiPath))
                    {
                        AddJavaFromHome(msiPath, JavaDiscoverySource.Registry, add);
                    }
                }
            }
            catch
            {
                // Ignore registry permission issues
            }
        }
    }
}
