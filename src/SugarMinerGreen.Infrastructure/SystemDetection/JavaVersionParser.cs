using System.Text.RegularExpressions;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.SystemDetection;

/// <summary>
/// Parses `java -XshowSettings:properties -version` output and resolves Minecraft Java requirements.
/// </summary>
public static partial class JavaVersionParser
{
    [GeneratedRegex(@"version\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex VersionQuoteRegex();

    [GeneratedRegex(@"java\.version\s*=\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex PropertyVersionRegex();

    [GeneratedRegex(@"java\.vendor\s*=\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex PropertyVendorRegex();

    [GeneratedRegex(@"os\.arch\s*=\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex PropertyArchRegex();

    [GeneratedRegex(@"sun\.arch\.data\.model\s*=\s*(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex DataModelRegex();

    public static (bool Success, string VersionString, int MajorVersion, string Vendor, bool Is64Bit) ParseJavaOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return (false, string.Empty, 0, "Unknown", false);
        }

        string version = string.Empty;
        var propVerMatch = PropertyVersionRegex().Match(output);
        if (propVerMatch.Success)
        {
            version = propVerMatch.Groups[1].Value.Trim();
        }
        else
        {
            var quoteMatch = VersionQuoteRegex().Match(output);
            if (quoteMatch.Success)
            {
                version = quoteMatch.Groups[1].Value.Trim();
            }
        }

        var major = ExtractMajorVersion(version);
        if (major <= 0)
        {
            return (false, version, 0, "Unknown", false);
        }

        var vendor = "Unknown";
        var vendorMatch = PropertyVendorRegex().Match(output);
        if (vendorMatch.Success)
        {
            vendor = vendorMatch.Groups[1].Value.Trim();
        }

        bool is64Bit = output.Contains("64-Bit", StringComparison.OrdinalIgnoreCase);
        var modelMatch = DataModelRegex().Match(output);
        if (modelMatch.Success && modelMatch.Groups[1].Value == "64")
        {
            is64Bit = true;
        }
        else
        {
            var archMatch = PropertyArchRegex().Match(output);
            if (archMatch.Success)
            {
                var arch = archMatch.Groups[1].Value.Trim();
                if (arch.Contains("64", StringComparison.OrdinalIgnoreCase))
                {
                    is64Bit = true;
                }
            }
        }

        return (true, version, major, vendor, is64Bit);
    }

    public static int ExtractMajorVersion(string? versionString)
    {
        if (string.IsNullOrWhiteSpace(versionString))
        {
            return 0;
        }

        var cleaned = versionString.Trim();
        // Legacy Java 8 format: 1.8.0_412 -> major 8
        if (cleaned.StartsWith("1.", StringComparison.Ordinal))
        {
            var parts = cleaned.Split(['.', '_', '-', '+'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && int.TryParse(parts[1], out var legacyMajor))
            {
                return legacyMajor;
            }
        }

        var firstToken = cleaned.Split(['.', '_', '-', '+'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return int.TryParse(firstToken, out var major) ? major : 0;
    }

    public static JavaRequirement ResolveRequirement(GameInstance instance)
    {
        // Priority 1: Official Mojang version metadata (populated when version manifest JSON is fetched)
        if (instance.OfficialJavaMajorVersion is int officialMajor and > 0)
        {
            var required = instance.LoaderType == ModLoaderType.Forbric
                ? Math.Max(officialMajor, 21)
                : officialMajor;

            return new JavaRequirement(
                required,
                IsFromOfficialMetadata: true,
                $"Official Minecraft metadata requires Java {required}+");
        }

        // Priority 2: Reference version mapping until official version JSON is downloaded
        var inferred = InferMajorVersionFromMinecraftVersion(instance.MinecraftVersion);
        if (instance.LoaderType == ModLoaderType.Forbric)
        {
            inferred = Math.Max(inferred, 21);
        }

        return new JavaRequirement(
            inferred,
            IsFromOfficialMetadata: false,
            $"Version reference estimate: Java {inferred}+ (will verify against official Mojang metadata upon download)");
    }

    public static int InferMajorVersionFromMinecraftVersion(string? minecraftVersion)
    {
        if (string.IsNullOrWhiteSpace(minecraftVersion))
        {
            return 21;
        }

        var parts = minecraftVersion.Trim().Split(['.', '-', '+'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 &&
            int.TryParse(parts[0], out var major) &&
            int.TryParse(parts[1], out var minor))
        {
            // Year-based versioning (e.g. 26.1, 26.2) -> Java 21+ (or 25 when official metadata specifies)
            if (major >= 26)
            {
                return 21;
            }

            if (major == 1)
            {
                int patch = parts.Length >= 3 && int.TryParse(parts[2], out var p) ? p : 0;
                if (minor > 20 || (minor == 20 && patch >= 5))
                {
                    return 21;
                }

                if (minor >= 18)
                {
                    return 17;
                }

                if (minor == 17)
                {
                    return 16;
                }

                return 8;
            }
        }

        return 21;
    }
}
