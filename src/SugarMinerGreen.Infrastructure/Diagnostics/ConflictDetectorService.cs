using System.IO.Compression;
using System.Text.Json;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Diagnostics;

/// <summary>
/// Evaluates mod metadata, loader compatibility, shader/datapack rules, Java requirements, and recent logs.
/// Honestly scopes results into Confirmed Errors and Suspected Warnings.
/// </summary>
public sealed class ConflictDetectorService : IConflictDetectorService
{
    private readonly IInstanceService _instanceService;
    private readonly IJavaDetectorService _javaDetector;
    private readonly IModPlatformService _modPlatformService;

    public ConflictDetectorService(
        IInstanceService instanceService,
        IJavaDetectorService javaDetector,
        IModPlatformService modPlatformService)
    {
        _instanceService = instanceService;
        _javaDetector = javaDetector;
        _modPlatformService = modPlatformService;
    }

    public async Task<ConflictScanReport> ScanInstanceAsync(GameInstance instance, CancellationToken cancellationToken = default)
    {
        var issues = new List<ConflictIssue>();
        var instanceDir = _instanceService.GetInstanceDirectory(instance.Id);

        // 1. Java check
        var javas = await _javaDetector.DetectAllAsync(cancellationToken: cancellationToken);
        var bestJava = _javaDetector.SelectBestJava(instance, javas);
        var javaCompat = _javaDetector.EvaluateCompatibility(instance, bestJava);
        if (!javaCompat.IsCompatible)
        {
            issues.Add(new ConflictIssue(
                ConflictSeverity.ConfirmedError,
                "Java",
                "Incompatible or Missing Java Runtime",
                javaCompat.DetailText,
                "Select or install a compatible 64-bit Java runtime in Settings or Instance Settings.",
                [bestJava?.ExecutablePath ?? "None"]));
        }
        else if (javaCompat.Severity == CompatibilitySeverity.Warning)
        {
            issues.Add(new ConflictIssue(
                ConflictSeverity.SuspectedWarning,
                "Java",
                "Java Version Caution",
                javaCompat.DetailText,
                "Consider using the exact recommended Java major version for this Minecraft release.",
                [bestJava?.DisplayLabel ?? "Java"]));
        }

        // 2. Mods metadata & loader compatibility
        var mods = (await _modPlatformService.GetInstalledContentAsync(instance.Id, ContentCategory.Mods, cancellationToken))
            .Where(m => m.IsEnabled)
            .ToList();

        if (instance.LoaderType == ModLoaderType.Vanilla && mods.Count > 0)
        {
            issues.Add(new ConflictIssue(
                ConflictSeverity.ConfirmedError,
                "ModLoader",
                "Mods Installed on Vanilla Instance",
                $"Found {mods.Count} enabled mod(s) in mods/, but this instance uses Vanilla.",
                "Switch the instance loader to Fabric, Forge, NeoForge, or Forbric, or disable the mods.",
                mods.Select(m => m.FileName).ToList()));
        }

        var installedModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modIdOccurrences = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in mods)
        {
            if (!string.IsNullOrWhiteSpace(mod.ModId))
            {
                installedModIds.Add(mod.ModId);
                if (!modIdOccurrences.TryGetValue(mod.ModId, out var list))
                {
                    list = [];
                    modIdOccurrences[mod.ModId] = list;
                }
                list.Add(mod.FileName);
            }

            // Loader mismatch check (Forbric accepts Fabric + Forge + NeoForge)
            if (instance.LoaderType is ModLoaderType.Fabric or ModLoaderType.Forge or ModLoaderType.NeoForge &&
                mod.DeclaredLoaders.Count > 0)
            {
                var expectedLoader = instance.LoaderType.ToString().ToLowerInvariant();
                if (!mod.DeclaredLoaders.Any(l => string.Equals(l, expectedLoader, StringComparison.OrdinalIgnoreCase)))
                {
                    issues.Add(new ConflictIssue(
                        ConflictSeverity.ConfirmedError,
                        "ModLoader",
                        $"Loader Mismatch: {mod.DisplayName}",
                        $"'{mod.FileName}' targets [{string.Join(", ", mod.DeclaredLoaders)}], but instance uses {instance.LoaderType}.",
                        $"Download the {instance.LoaderType} version of '{mod.DisplayName}' or disable this file.",
                        [mod.FileName]));
                }
            }

            // Minecraft version check from fabric.mod.json depends.minecraft
            if (mod.DeclaredMinecraftVersions.Count > 0 &&
                !MatchesAnyMcVersionConstraint(instance.MinecraftVersion, mod.DeclaredMinecraftVersions))
            {
                issues.Add(new ConflictIssue(
                    ConflictSeverity.ConfirmedError,
                    "MinecraftVersion",
                    $"Minecraft Version Mismatch: {mod.DisplayName}",
                    $"'{mod.FileName}' declares Minecraft requirement [{string.Join(", ", mod.DeclaredMinecraftVersions)}], while instance is {instance.MinecraftVersion}.",
                    $"Install a version of '{mod.DisplayName}' built for Minecraft {instance.MinecraftVersion}.",
                    [mod.FileName]));
            }
        }

        // Duplicate Mod IDs
        foreach (var (modId, files) in modIdOccurrences.Where(kv => kv.Value.Count > 1))
        {
            issues.Add(new ConflictIssue(
                ConflictSeverity.ConfirmedError,
                "Dependency",
                $"Duplicate Mod ID '{modId}'",
                $"Multiple enabled mod files declare the same ID '{modId}'.",
                "Keep only one version of this mod and remove or disable the duplicate JAR.",
                files));
        }

        // Fabric depends/breaks deep check
        if (instance.LoaderType == ModLoaderType.Fabric)
        {
            InspectFabricDependenciesAndBreaks(mods, installedModIds, issues);
        }

        // 3. Shader Loader & Shaderpacks check
        var shaders = (await _modPlatformService.GetInstalledContentAsync(instance.Id, ContentCategory.Shaders, cancellationToken))
            .Where(s => s.IsEnabled)
            .ToList();

        bool hasIrisOrOculus = installedModIds.Contains("iris") || installedModIds.Contains("oculus") ||
                               mods.Any(m => m.FileName.Contains("iris", StringComparison.OrdinalIgnoreCase) || m.FileName.Contains("oculus", StringComparison.OrdinalIgnoreCase));
        bool hasOptiFine = installedModIds.Contains("optifine") ||
                           mods.Any(m => m.FileName.Contains("optifine", StringComparison.OrdinalIgnoreCase));
        bool hasSodiumOrEmbeddium = installedModIds.Contains("sodium") || installedModIds.Contains("embeddium");

        if (shaders.Count > 0 && !hasIrisOrOculus && !hasOptiFine)
        {
            issues.Add(new ConflictIssue(
                ConflictSeverity.SuspectedWarning,
                "ShaderLoader",
                "Shaderpacks Present Without Shader Loader",
                $"Found {shaders.Count} shaderpack(s), but no Iris, Oculus, or OptiFine mod was detected in mods/.",
                "Install Iris (Fabric/NeoForge) or Oculus (Forge) to render shaderpacks.",
                shaders.Select(s => s.FileName).ToList()));
        }

        if (hasOptiFine && (hasIrisOrOculus || hasSodiumOrEmbeddium))
        {
            issues.Add(new ConflictIssue(
                ConflictSeverity.ConfirmedError,
                "ShaderLoader",
                "OptiFine Conflicts With Sodium / Iris / Oculus",
                "OptiFine is incompatible with Sodium, Embeddium, Iris, and Oculus.",
                "Remove OptiFine and use Sodium/Embeddium + Iris/Oculus instead.",
                ["OptiFine", hasIrisOrOculus ? "Iris/Oculus" : "Sodium/Embeddium"]));
        }

        // 4. Datapack pack_format check
        var datapacks = (await _modPlatformService.GetInstalledContentAsync(instance.Id, ContentCategory.Datapacks, cancellationToken))
            .Where(d => d.IsEnabled)
            .ToList();
        CheckDatapacks(instance.MinecraftVersion, datapacks, issues);

        // 5. Recent latest.log runtime clues
        InspectLatestLog(instanceDir, issues);

        return new ConflictScanReport(
            instance.Id,
            DateTimeOffset.UtcNow,
            "Checks mod metadata, declared dependencies, shader/datapack compatibility, Java version, and recent logs. Cannot guarantee detecting every runtime Mixin or bytecode conflict.",
            issues);
    }

    private static void InspectFabricDependenciesAndBreaks(
        List<InstalledContentItem> mods,
        HashSet<string> installedModIds,
        List<ConflictIssue> issues)
    {
        HashSet<string> ignoredBuiltIns = new(StringComparer.OrdinalIgnoreCase)
        {
            "minecraft", "java", "fabricloader", "fabric-loader", "mixinextras"
        };

        foreach (var mod in mods)
        {
            try
            {
                using var zip = ZipFile.OpenRead(mod.FilePath);
                var entry = zip.GetEntry("fabric.mod.json");
                if (entry is null) continue;

                using var s = entry.Open();
                using var doc = JsonDocument.Parse(s);
                var root = doc.RootElement;

                if (root.TryGetProperty("depends", out var deps) && deps.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in deps.EnumerateObject())
                    {
                        var depId = prop.Name;
                        if (ignoredBuiltIns.Contains(depId) || depId.StartsWith("fabric-", StringComparison.OrdinalIgnoreCase) && installedModIds.Contains("fabric-api"))
                        {
                            continue;
                        }

                        bool isFabricApiAlias = string.Equals(depId, "fabric", StringComparison.OrdinalIgnoreCase) ||
                                                string.Equals(depId, "fabric-api", StringComparison.OrdinalIgnoreCase);

                        bool satisfied = isFabricApiAlias
                            ? installedModIds.Contains("fabric-api") || installedModIds.Contains("fabric")
                            : installedModIds.Contains(depId);

                        if (!satisfied)
                        {
                            issues.Add(new ConflictIssue(
                                ConflictSeverity.ConfirmedError,
                                "Dependency",
                                $"Missing Dependency '{depId}' for {mod.DisplayName}",
                                $"'{mod.FileName}' requires mod ID '{depId}' ({prop.Value}).",
                                $"Install '{depId}' from Modrinth or CurseForge into this instance.",
                                [mod.FileName, depId]));
                        }
                    }
                }

                if (root.TryGetProperty("breaks", out var breaks) && breaks.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in breaks.EnumerateObject())
                    {
                        if (installedModIds.Contains(prop.Name))
                        {
                            issues.Add(new ConflictIssue(
                                ConflictSeverity.ConfirmedError,
                                "Dependency",
                                $"Explicitly Incompatible Mods: {mod.DisplayName} vs {prop.Name}",
                                $"'{mod.FileName}' declares that it breaks with '{prop.Name}'.",
                                $"Disable or remove either '{mod.FileName}' or '{prop.Name}'.",
                                [mod.FileName, prop.Name]));
                        }
                    }
                }
            }
            catch
            {
            }
        }
    }

    private static void CheckDatapacks(string mcVersion, List<InstalledContentItem> datapacks, List<ConflictIssue> issues)
    {
        var expectedFormat = EstimateExpectedDatapackFormat(mcVersion);
        if (expectedFormat is null) return;

        foreach (var dp in datapacks)
        {
            if (string.IsNullOrWhiteSpace(dp.Version)) continue;
            var token = dp.Version.Replace("pack_format", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (int.TryParse(token, out var fmt) && Math.Abs(fmt - expectedFormat.Value) > 6)
            {
                issues.Add(new ConflictIssue(
                    ConflictSeverity.SuspectedWarning,
                    "Datapack",
                    $"Datapack Format Mismatch: {dp.DisplayName}",
                    $"'{dp.FileName}' declares pack_format {fmt}, while Minecraft {mcVersion} expects around {expectedFormat.Value}.",
                    "Verify the datapack supports your Minecraft version or update the datapack.",
                    [dp.FileName]));
            }
        }
    }

    private static int? EstimateExpectedDatapackFormat(string mcVersion)
    {
        if (mcVersion.StartsWith("1.21.4", StringComparison.Ordinal)) return 61;
        if (mcVersion.StartsWith("1.21.1", StringComparison.Ordinal) || mcVersion.StartsWith("1.21", StringComparison.Ordinal)) return 48;
        if (mcVersion.StartsWith("1.20.4", StringComparison.Ordinal)) return 26;
        if (mcVersion.StartsWith("1.20.1", StringComparison.Ordinal)) return 15;
        if (mcVersion.StartsWith("1.19", StringComparison.Ordinal)) return 10;
        if (mcVersion.StartsWith("1.18", StringComparison.Ordinal)) return 9;
        return null;
    }

    private static void InspectLatestLog(string instanceDir, List<ConflictIssue> issues)
    {
        var logPath = Path.Combine(instanceDir, "logs", "latest.log");
        if (!File.Exists(logPath)) return;

        try
        {
            var lines = File.ReadLines(logPath).TakeLast(250).ToList();
            var errorLine = lines.FirstOrDefault(l =>
                l.Contains("MixinApplyError", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("ModResolutionException", StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(errorLine))
            {
                issues.Add(new ConflictIssue(
                    ConflictSeverity.SuspectedWarning,
                    "RuntimeLog",
                    "Recent Crash / Error Found in latest.log",
                    "The most recent game log contains a mod or Mixin failure.",
                    "Inspect the log excerpt below and update or disable the referenced mod.",
                    ["logs/latest.log"],
                    errorLine.Trim()));
            }
        }
        catch
        {
        }
    }

    public static bool MatchesAnyMcVersionConstraint(string instanceMc, IReadOnlyList<string> constraints)
    {
        foreach (var raw in constraints)
        {
            var c = raw.Trim();
            if (c == "*" || string.Equals(c, instanceMc, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (c.StartsWith("~", StringComparison.Ordinal) &&
                VersionPrefixMatch(instanceMc, c[1..], majorMinorOnly: true))
            {
                return true;
            }

            if (c.StartsWith("^", StringComparison.Ordinal) &&
                VersionPrefixMatch(instanceMc, c[1..], majorMinorOnly: false))
            {
                return true;
            }

            if (c.StartsWith(">=", StringComparison.Ordinal) &&
                CompareVersionStrings(instanceMc, c[2..]) >= 0)
            {
                return true;
            }

            if (c.Contains(".x", StringComparison.OrdinalIgnoreCase) &&
                instanceMc.StartsWith(c.Replace(".x", ".", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool VersionPrefixMatch(string actual, string target, bool majorMinorOnly)
    {
        var a = actual.Split('.');
        var t = target.Split('.');
        if (a.Length < 2 || t.Length < 2) return false;
        if (a[0] != t[0] || a[1] != t[1]) return false;
        return !majorMinorOnly || CompareVersionStrings(actual, target) >= 0;
    }

    private static int CompareVersionStrings(string left, string right)
    {
        var lp = left.Split('.', '-', '+').Select(s => int.TryParse(s, out var n) ? n : 0).ToArray();
        var rp = right.Split('.', '-', '+').Select(s => int.TryParse(s, out var n) ? n : 0).ToArray();
        int len = Math.Max(lp.Length, rp.Length);
        for (int i = 0; i < len; i++)
        {
            int lv = i < lp.Length ? lp[i] : 0;
            int rv = i < rp.Length ? rp[i] : 0;
            if (lv != rv) return lv.CompareTo(rv);
        }
        return 0;
    }
}
