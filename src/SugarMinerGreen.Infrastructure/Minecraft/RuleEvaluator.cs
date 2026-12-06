using System.Text.Json;
using System.Text.RegularExpressions;

namespace SugarMinerGreen.Infrastructure.Minecraft;

/// <summary>
/// Evaluates Mojang version JSON `rules` arrays for Windows x64/x86 environments.
/// </summary>
public static class RuleEvaluator
{
    public static bool IsAllowed(JsonElement container, IReadOnlySet<string>? enabledFeatures = null)
    {
        if (!container.TryGetProperty("rules", out var rulesElement) ||
            rulesElement.ValueKind != JsonValueKind.Array ||
            rulesElement.GetArrayLength() == 0)
        {
            return true;
        }

        bool allowed = false;
        foreach (var rule in rulesElement.EnumerateArray())
        {
            var action = rule.TryGetProperty("action", out var actionEl) ? actionEl.GetString() : null;
            bool ruleMatches = DoesRuleMatch(rule, enabledFeatures);
            if (ruleMatches)
            {
                allowed = string.Equals(action, "allow", StringComparison.OrdinalIgnoreCase);
            }
        }

        return allowed;
    }

    private static bool DoesRuleMatch(JsonElement rule, IReadOnlySet<string>? enabledFeatures)
    {
        if (rule.TryGetProperty("os", out var osEl) && osEl.ValueKind == JsonValueKind.Object)
        {
            if (osEl.TryGetProperty("name", out var nameEl))
            {
                var osName = nameEl.GetString();
                if (!string.Equals(osName, "windows", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (osEl.TryGetProperty("arch", out var archEl))
            {
                var requiredArch = archEl.GetString();
                var currentArch = Environment.Is64BitOperatingSystem ? "x64" : "x86";
                if (string.Equals(requiredArch, "x86", StringComparison.OrdinalIgnoreCase) && Environment.Is64BitOperatingSystem)
                {
                    return false;
                }

                if (string.Equals(requiredArch, "x64", StringComparison.OrdinalIgnoreCase) && !Environment.Is64BitOperatingSystem)
                {
                    return false;
                }

                if (!string.Equals(requiredArch, "x86", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(requiredArch, "x64", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(requiredArch, currentArch, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (osEl.TryGetProperty("version", out var verEl))
            {
                var pattern = verEl.GetString();
                if (!string.IsNullOrWhiteSpace(pattern))
                {
                    var osVer = Environment.OSVersion.Version.ToString();
                    if (!Regex.IsMatch(osVer, pattern))
                    {
                        return false;
                    }
                }
            }
        }

        if (rule.TryGetProperty("features", out var featEl) && featEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in featEl.EnumerateObject())
            {
                bool expected = prop.Value.ValueKind == JsonValueKind.True;
                bool actual = enabledFeatures is not null && enabledFeatures.Contains(prop.Name);
                if (expected != actual)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
