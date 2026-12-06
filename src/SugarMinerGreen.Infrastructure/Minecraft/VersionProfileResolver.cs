using System.Runtime.InteropServices;
using System.Text.Json;

namespace SugarMinerGreen.Infrastructure.Minecraft;

public sealed record LibraryArtifact(
    string GroupArtifactKey,
    string RelativePath,
    string? DownloadUrl,
    string? Sha1,
    bool IsNative,
    bool IncludeOnClasspath);

public sealed record ResolvedLaunchProfile(
    string ProfileId,
    string BaseVersionId,
    string MainClass,
    int? OfficialJavaMajorVersion,
    string? AssetIndexId,
    string? AssetIndexUrl,
    string? AssetIndexSha1,
    string? ClientJarUrl,
    string? ClientJarSha1,
    string VersionType,
    IReadOnlyList<LibraryArtifact> Libraries,
    IReadOnlyList<string> JvmArguments,
    IReadOnlyList<string> GameArguments);

/// <summary>
/// Parses and merges Mojang base and mod-loader child (`inheritsFrom`) version JSON profiles.
/// </summary>
public static class VersionProfileResolver
{
    public static ResolvedLaunchProfile Resolve(string versionsRoot, string profileId)
    {
        var chain = new List<JsonDocument>();
        try
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var currentId = profileId;

            while (!string.IsNullOrWhiteSpace(currentId))
            {
                if (!visited.Add(currentId))
                {
                    throw new InvalidOperationException($"Circular inheritsFrom detected at '{currentId}'.");
                }

                var jsonPath = Path.Combine(versionsRoot, currentId, $"{currentId}.json");
                if (!File.Exists(jsonPath))
                {
                    throw new FileNotFoundException($"Version profile JSON not found: {jsonPath}", jsonPath);
                }

                var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
                chain.Add(doc);

                currentId = doc.RootElement.TryGetProperty("inheritsFrom", out var inh)
                    ? inh.GetString()
                    : null;
            }

            // Reverse so base (parent) is first and child (loader) overrides later
            chain.Reverse();

            string baseVersionId = chain[0].RootElement.GetProperty("id").GetString() ?? profileId;
            string mainClass = string.Empty;
            string versionType = "release";
            int? officialJava = null;
            string? assetIndexId = null;
            string? assetIndexUrl = null;
            string? assetIndexSha1 = null;
            string? clientUrl = null;
            string? clientSha1 = null;

            var librariesByKey = new Dictionary<string, LibraryArtifact>(StringComparer.OrdinalIgnoreCase);
            var jvmArgs = new List<string>();
            var gameArgs = new List<string>();

            foreach (var doc in chain)
            {
                var root = doc.RootElement;

                if (root.TryGetProperty("mainClass", out var mcEl) && !string.IsNullOrWhiteSpace(mcEl.GetString()))
                {
                    mainClass = mcEl.GetString()!;
                }

                if (root.TryGetProperty("type", out var typeEl) && !string.IsNullOrWhiteSpace(typeEl.GetString()))
                {
                    versionType = typeEl.GetString()!;
                }

                if (root.TryGetProperty("javaVersion", out var jvEl) &&
                    jvEl.TryGetProperty("majorVersion", out var majorEl) &&
                    majorEl.TryGetInt32(out var majorVal))
                {
                    officialJava = majorVal;
                }

                if (root.TryGetProperty("assetIndex", out var aiEl))
                {
                    assetIndexId = aiEl.TryGetProperty("id", out var aid) ? aid.GetString() : assetIndexId;
                    assetIndexUrl = aiEl.TryGetProperty("url", out var aurl) ? aurl.GetString() : assetIndexUrl;
                    assetIndexSha1 = aiEl.TryGetProperty("sha1", out var asha) ? asha.GetString() : assetIndexSha1;
                }

                if (root.TryGetProperty("downloads", out var dlEl) && dlEl.TryGetProperty("client", out var clEl))
                {
                    clientUrl = clEl.TryGetProperty("url", out var curl) ? curl.GetString() : clientUrl;
                    clientSha1 = clEl.TryGetProperty("sha1", out var csha) ? csha.GetString() : clientSha1;
                }

                if (root.TryGetProperty("libraries", out var libsEl) && libsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var lib in libsEl.EnumerateArray())
                    {
                        if (!RuleEvaluator.IsAllowed(lib))
                        {
                            continue;
                        }

                        foreach (var artifact in ParseLibraryEntries(lib))
                        {
                            // Child profile overrides same group:artifact[:classifier]
                            librariesByKey[artifact.GroupArtifactKey] = artifact;
                        }
                    }
                }

                if (root.TryGetProperty("arguments", out var argsEl))
                {
                    if (argsEl.TryGetProperty("jvm", out var jvmEl) && jvmEl.ValueKind == JsonValueKind.Array)
                    {
                        ExtractArgumentTokens(jvmEl, jvmArgs);
                    }

                    if (argsEl.TryGetProperty("game", out var gameEl) && gameEl.ValueKind == JsonValueKind.Array)
                    {
                        ExtractArgumentTokens(gameEl, gameArgs);
                    }
                }
                else if (root.TryGetProperty("minecraftArguments", out var legacyArgsEl))
                {
                    var raw = legacyArgsEl.GetString();
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        gameArgs.Clear();
                        gameArgs.AddRange(raw.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                    }
                }
            }

            if (jvmArgs.Count == 0)
            {
                jvmArgs.Add("-Djava.library.path=${natives_directory}");
                jvmArgs.Add("-cp");
                jvmArgs.Add("${classpath}");
            }

            return new ResolvedLaunchProfile(
                ProfileId: profileId,
                BaseVersionId: baseVersionId,
                MainClass: mainClass,
                OfficialJavaMajorVersion: officialJava,
                AssetIndexId: assetIndexId,
                AssetIndexUrl: assetIndexUrl,
                AssetIndexSha1: assetIndexSha1,
                ClientJarUrl: clientUrl,
                ClientJarSha1: clientSha1,
                VersionType: versionType,
                Libraries: librariesByKey.Values.ToList(),
                JvmArguments: jvmArgs,
                GameArguments: gameArgs);
        }
        finally
        {
            foreach (var doc in chain)
            {
                doc.Dispose();
            }
        }
    }

    public static string MavenCoordinateToPath(string coordinate)
    {
        var ext = "jar";
        var main = coordinate;
        var atIndex = main.IndexOf('@');
        if (atIndex >= 0)
        {
            ext = main[(atIndex + 1)..];
            main = main[..atIndex];
        }

        var parts = main.Split(':');
        if (parts.Length < 3)
        {
            throw new FormatException($"Invalid Maven coordinate: {coordinate}");
        }

        var groupPath = parts[0].Replace('.', '/');
        var artifact = parts[1];
        var version = parts[2];
        var classifier = parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3]) ? $"-{parts[3]}" : string.Empty;

        return $"{groupPath}/{artifact}/{version}/{artifact}-{version}{classifier}.{ext}";
    }

    public static bool IsNativeClassifierMatchingCurrentWindowsArch(string coordinate)
    {
        var parts = coordinate.Split(':');
        var classifier = parts.Length >= 4 ? parts[3] : string.Empty;
        if (!classifier.Contains("natives-windows", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var arch = RuntimeInformation.OSArchitecture;
        bool isX86Native = classifier.Contains("natives-windows-x86", StringComparison.OrdinalIgnoreCase) ||
                           classifier.Contains("natives-windows-32", StringComparison.OrdinalIgnoreCase);
        bool isArm64Native = classifier.Contains("natives-windows-arm64", StringComparison.OrdinalIgnoreCase);

        return arch switch
        {
            Architecture.X64 => !isX86Native && !isArm64Native,
            Architecture.X86 => isX86Native,
            Architecture.Arm64 => isArm64Native,
            _ => !isX86Native && !isArm64Native
        };
    }

    private static IEnumerable<LibraryArtifact> ParseLibraryEntries(JsonElement lib)
    {
        var name = lib.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
        if (!IsNativeClassifierMatchingCurrentWindowsArch(name))
        {
            yield break;
        }

        var keyPrefix = GetGroupArtifactClassifierKey(name);

        if (lib.TryGetProperty("downloads", out var dlEl))
        {
            if (dlEl.TryGetProperty("artifact", out var artEl))
            {
                var path = artEl.TryGetProperty("path", out var pEl) ? pEl.GetString() : MavenCoordinateToPath(name);
                var url = artEl.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
                var sha1 = artEl.TryGetProperty("sha1", out var sEl) ? sEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    bool isNative = name.Contains(":natives-windows", StringComparison.OrdinalIgnoreCase);
                    // Modern MC (1.19+ / 26.2) distributes native JARs as regular artifacts that MUST stay on -cp
                    yield return new LibraryArtifact(keyPrefix, path!, url, sha1, isNative, IncludeOnClasspath: true);
                }
            }

            if (lib.TryGetProperty("natives", out var natEl) &&
                natEl.TryGetProperty("windows", out var winNatEl) &&
                dlEl.TryGetProperty("classifiers", out var clsEl))
            {
                var archBits = Environment.Is64BitOperatingSystem ? "64" : "32";
                var classifierKey = (winNatEl.GetString() ?? "natives-windows").Replace("${arch}", archBits, StringComparison.OrdinalIgnoreCase);

                if (clsEl.TryGetProperty(classifierKey, out var natArtEl))
                {
                    var path = natArtEl.TryGetProperty("path", out var pEl) ? pEl.GetString() : null;
                    var url = natArtEl.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
                    var sha1 = natArtEl.TryGetProperty("sha1", out var sEl) ? sEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        yield return new LibraryArtifact(keyPrefix + ":classifier-native", path!, url, sha1, IsNative: true, IncludeOnClasspath: false);
                    }
                }
            }

            yield break;
        }

        // Maven-style library entry (Fabric / Forge / NeoForge)
        var relPath = MavenCoordinateToPath(name);
        string? baseUrl = lib.TryGetProperty("url", out var repoUrlEl) ? repoUrlEl.GetString() : null;
        string? fullUrl = null;
        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            fullUrl = baseUrl!.TrimEnd('/') + "/" + relPath;
        }
        else if (!string.IsNullOrWhiteSpace(name))
        {
            fullUrl = "https://libraries.minecraft.net/" + relPath;
        }

        string? libSha1 = lib.TryGetProperty("sha1", out var lsha) ? lsha.GetString() : null;
        yield return new LibraryArtifact(keyPrefix, relPath, fullUrl, libSha1, IsNative: false, IncludeOnClasspath: true);
    }

    private static string GetGroupArtifactClassifierKey(string coordinate)
    {
        var main = coordinate.Split('@')[0];
        var parts = main.Split(':');
        if (parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3]))
        {
            return $"{parts[0]}:{parts[1]}:{parts[3]}";
        }

        return parts.Length >= 2 ? $"{parts[0]}:{parts[1]}" : coordinate;
    }

    private static void ExtractArgumentTokens(JsonElement arrayEl, List<string> target)
    {
        foreach (var item in arrayEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var val = item.GetString();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    target.Add(val);
                }
            }
            else if (item.ValueKind == JsonValueKind.Object && RuleEvaluator.IsAllowed(item))
            {
                if (item.TryGetProperty("value", out var valEl))
                {
                    if (valEl.ValueKind == JsonValueKind.String)
                    {
                        var val = valEl.GetString();
                        if (!string.IsNullOrWhiteSpace(val)) target.Add(val);
                    }
                    else if (valEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var sub in valEl.EnumerateArray())
                        {
                            var val = sub.GetString();
                            if (!string.IsNullOrWhiteSpace(val)) target.Add(val);
                        }
                    }
                }
            }
        }
    }
}
