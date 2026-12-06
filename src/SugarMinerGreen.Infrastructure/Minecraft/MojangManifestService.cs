using System.Text.Json;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Minecraft;

/// <summary>
/// Fetches and caches Mojang's official version_manifest_v2.json and version metadata JSONs.
/// </summary>
public sealed class MojangManifestService : IMojangManifestService
{
    public const string ManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

    private readonly IAppPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly Sha1DownloadService _downloader;
    private IReadOnlyList<MinecraftVersionSummary>? _cachedAll;

    public MojangManifestService(IAppPaths paths, HttpClient httpClient)
    {
        _paths = paths;
        _httpClient = httpClient;
        _downloader = new Sha1DownloadService(httpClient);
    }

    public async Task<IReadOnlyList<MinecraftVersionSummary>> GetVersionsAsync(
        bool includeSnapshots = false,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (forceRefresh || _cachedAll is null)
        {
            var cachePath = Path.Combine(_paths.SharedDirectory, "cache", "version_manifest_v2.json");
            string json;

            try
            {
                json = await _httpClient.GetStringAsync(ManifestUrl, cancellationToken);
                Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
                await File.WriteAllTextAsync(cachePath, json, cancellationToken);
            }
            catch when (File.Exists(cachePath))
            {
                json = await File.ReadAllTextAsync(cachePath, cancellationToken);
            }

            _cachedAll = ParseManifest(json);
        }

        return includeSnapshots
            ? _cachedAll
            : _cachedAll.Where(v => string.Equals(v.Type, "release", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public async Task<string> EnsureVersionJsonAsync(string versionId, CancellationToken cancellationToken = default)
    {
        var versionJsonPath = Path.Combine(_paths.SharedDirectory, "versions", versionId, $"{versionId}.json");
        var all = await GetVersionsAsync(includeSnapshots: true, forceRefresh: false, cancellationToken: cancellationToken);
        var entry = all.FirstOrDefault(v => string.Equals(v.Id, versionId, StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            if (File.Exists(versionJsonPath))
            {
                return versionJsonPath;
            }

            // Try one forced refresh in case a brand-new version released
            all = await GetVersionsAsync(includeSnapshots: true, forceRefresh: true, cancellationToken: cancellationToken);
            entry = all.FirstOrDefault(v => string.Equals(v.Id, versionId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Minecraft version '{versionId}' was not found in Mojang official manifest.");
        }

        await _downloader.EnsureDownloadedAsync(
            new DownloadTaskItem(entry.Url, versionJsonPath, entry.Sha1),
            cancellationToken);

        return versionJsonPath;
    }

    private static IReadOnlyList<MinecraftVersionSummary> ParseManifest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var results = new List<MinecraftVersionSummary>();

        if (doc.RootElement.TryGetProperty("versions", out var versionsEl) &&
            versionsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in versionsEl.EnumerateArray())
            {
                var id = item.GetProperty("id").GetString() ?? string.Empty;
                var type = item.GetProperty("type").GetString() ?? "release";
                var url = item.GetProperty("url").GetString() ?? string.Empty;
                var sha1 = item.TryGetProperty("sha1", out var s) ? s.GetString() ?? string.Empty : string.Empty;
                var releaseTime = item.TryGetProperty("releaseTime", out var rt) && rt.TryGetDateTimeOffset(out var dto)
                    ? dto
                    : DateTimeOffset.MinValue;

                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(url))
                {
                    results.Add(new MinecraftVersionSummary(id, type, url, releaseTime, sha1));
                }
            }
        }

        return results;
    }
}
