using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Loaders;

/// <summary>
/// Queries official Ray-T-r/Minecraft-Forbric-mod-loader GitHub releases to verify real supported versions.
/// Never fabricates unsupported version compatibility.
/// </summary>
public sealed partial class ForbricCatalogService : IForbricCatalogService
{
    public const string OfficialRepositoryUrl = "https://github.com/Ray-T-r/Minecraft-Forbric-mod-loader";
    private const string ReleasesApiUrl = "https://api.github.com/repos/Ray-T-r/Minecraft-Forbric-mod-loader/releases?per_page=10";

    private static readonly string[] KnownVerifiedBaselineVersions = ["26.2"];

    private readonly HttpClient _httpClient;
    private ForbricSupportInfo? _cachedInfo;

    [GeneratedRegex(@"\b(26\.\d+(?:\.\d+)?|1\.\d+(?:\.\d+)?)\b")]
    private static partial Regex McVersionTokenRegex();

    public ForbricCatalogService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SugarMinerGreen", "1.0"));
        }
    }

    public async Task<ForbricSupportInfo> GetSupportInfoAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && _cachedInfo is not null)
        {
            return _cachedInfo;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApiUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return CacheFallback($"GitHub API returned {(int)response.StatusCode}; using verified baseline (26.2 only).");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? latestTag = null;

            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var release in doc.RootElement.EnumerateArray())
                {
                    var tag = release.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
                    latestTag ??= tag;

                    var name = release.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                    var body = release.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : null;

                    ExtractVersions(tag, versions);
                    ExtractVersions(name, versions);

                    // Also inspect release asset filenames like forbric-26.2 or 26.2-forbric
                    if (release.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var asset in assetsEl.EnumerateArray())
                        {
                            var assetName = asset.TryGetProperty("name", out var an) ? an.GetString() : null;
                            ExtractVersions(assetName, versions);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(body) &&
                        body.Contains("Minecraft", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var line in body.Split('\n'))
                        {
                            if (line.Contains("Minecraft", StringComparison.OrdinalIgnoreCase) ||
                                line.Contains("forbric", StringComparison.OrdinalIgnoreCase))
                            {
                                ExtractVersions(line, versions);
                            }
                        }
                    }
                }
            }

            if (versions.Count == 0)
            {
                foreach (var v in KnownVerifiedBaselineVersions)
                {
                    versions.Add(v);
                }
            }

            var ordered = versions.OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase).ToList();
            _cachedInfo = new ForbricSupportInfo(
                IsVerifiedOnline: true,
                OfficialRepositoryUrl: OfficialRepositoryUrl,
                LatestTag: latestTag,
                SupportedMinecraftVersions: ordered,
                RequiredJavaMajor: 21,
                IsExperimental: true,
                SummaryText: $"Verified from GitHub ({latestTag ?? "releases"}). Supported MC: {string.Join(", ", ordered)} (Experimental, Java 21+).");

            return _cachedInfo;
        }
        catch (Exception ex)
        {
            return CacheFallback($"Offline or GitHub check unavailable ({ex.Message}); using verified baseline (26.2 only).");
        }
    }

    public (bool IsAllowed, string MessageKey, string DetailText) CheckCompatibility(
        string minecraftVersion,
        ForbricSupportInfo supportInfo)
    {
        var normalized = (minecraftVersion ?? string.Empty).Trim();
        var supported = supportInfo.SupportedMinecraftVersions
            .Any(v => string.Equals(v, normalized, StringComparison.OrdinalIgnoreCase));

        if (!supported)
        {
            var list = string.Join(", ", supportInfo.SupportedMinecraftVersions);
            return (
                IsAllowed: false,
                MessageKey: "Forbric_UnsupportedVersion",
                DetailText: $"Forbric officially targets verified release(s): [{list}] only (source: {supportInfo.OfficialRepositoryUrl}). Minecraft '{normalized}' is NOT supported.");
        }

        return (
            IsAllowed: true,
            MessageKey: "Forbric_ExperimentalSupported",
            DetailText: $"Forbric supports Minecraft {normalized} (Experimental multi-ecosystem loader, requires Java {supportInfo.RequiredJavaMajor}+).");
    }

    private ForbricSupportInfo CacheFallback(string summary)
    {
        _cachedInfo = new ForbricSupportInfo(
            IsVerifiedOnline: false,
            OfficialRepositoryUrl: OfficialRepositoryUrl,
            LatestTag: null,
            SupportedMinecraftVersions: KnownVerifiedBaselineVersions,
            RequiredJavaMajor: 21,
            IsExperimental: true,
            SummaryText: summary);

        return _cachedInfo;
    }

    private static void ExtractVersions(string? text, HashSet<string> target)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        foreach (Match match in McVersionTokenRegex().Matches(text))
        {
            var token = match.Groups[1].Value;
            // Filter out common loader/Java version tokens like 1.0.0 unless realistic MC format
            if (token.StartsWith("26.", StringComparison.Ordinal) ||
                token.StartsWith("1.20", StringComparison.Ordinal) ||
                token.StartsWith("1.21", StringComparison.Ordinal))
            {
                target.Add(token);
            }
        }
    }
}
