using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Updates;

/// <summary>
/// Checks configurable launcher update feeds, shows release notes,
/// downloads updates upon user confirmation, and preserves rollback snapshots.
/// </summary>
public sealed class AppUpdateService : IAppUpdateService
{
    private readonly IAppPaths _paths;
    private readonly HttpClient _httpClient;

    public AppUpdateService(IAppPaths paths, HttpClient httpClient)
    {
        _paths = paths;
        _httpClient = httpClient;
    }

    public string CurrentVersion
    {
        get
        {
            var ver = Assembly.GetEntryAssembly()?.GetName().Version;
            return ver is null ? "1.0.0" : $"{ver.Major}.{ver.Minor}.{ver.Build}";
        }
    }

    public async Task<LauncherUpdateInfo> CheckForUpdatesAsync(
        string? feedUrl = null,
        CancellationToken cancellationToken = default)
    {
        var rollbackDir = Path.Combine(_paths.DataDirectory, "rollback");
        bool hasRollback = Directory.Exists(rollbackDir) &&
                           Directory.EnumerateFiles(rollbackDir, "*.zip").Any();

        if (string.IsNullOrWhiteSpace(feedUrl))
        {
            return new LauncherUpdateInfo(
                CurrentVersion,
                CurrentVersion,
                IsUpdateAvailable: false,
                ReleaseNotes: "No remote update feed URL configured yet. You can set a GitHub Releases API URL or custom update manifest JSON URL in Settings.",
                DownloadUrl: null,
                PublishedAtUtc: null,
                HasRollbackSnapshot: hasRollback,
                StatusMessage: $"Running SugarMiner Green v{CurrentVersion} (no update feed URL configured).");
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, feedUrl.Trim());
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("SugarMinerGreen", CurrentVersion));

        using var resp = await _httpClient.SendAsync(req, cancellationToken);
        resp.EnsureSuccessStatusCode();

        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        string latestVersion = CurrentVersion;
        string notes = string.Empty;
        string? downloadUrl = null;
        DateTimeOffset? published = null;

        if (root.TryGetProperty("tag_name", out var tagEl))
        {
            // GitHub Releases schema
            latestVersion = (tagEl.GetString() ?? CurrentVersion).TrimStart('v', 'V');
            notes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? string.Empty : string.Empty;
            if (root.TryGetProperty("published_at", out var paEl) && paEl.TryGetDateTimeOffset(out var dto))
                published = dto;
            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    var name = asset.GetProperty("name").GetString() ?? string.Empty;
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = asset.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
            }
        }
        else if (root.TryGetProperty("version", out var verEl))
        {
            // Simple custom JSON schema { "version": "1.1.0", "notes": "...", "downloadUrl": "..." }
            latestVersion = (verEl.GetString() ?? CurrentVersion).TrimStart('v', 'V');
            notes = root.TryGetProperty("notes", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
            downloadUrl = root.TryGetProperty("downloadUrl", out var dEl) ? dEl.GetString() : null;
        }

        bool isNewer = CompareSemVer(latestVersion, CurrentVersion) > 0;
        var msg = isNewer
            ? $"Update available: v{latestVersion} (current v{CurrentVersion})."
            : $"You are on the latest version (v{CurrentVersion}).";

        return new LauncherUpdateInfo(
            CurrentVersion,
            latestVersion,
            isNewer,
            notes,
            downloadUrl,
            published,
            hasRollback,
            msg);
    }

    public async Task<string> DownloadUpdatePackageAsync(
        LauncherUpdateInfo updateInfo,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(updateInfo.DownloadUrl))
        {
            throw new InvalidOperationException("No downloadable package URL provided in update metadata.");
        }

        await CreateRollbackSnapshotAsync(cancellationToken);

        var updatesDir = Path.Combine(_paths.DataDirectory, "updates");
        Directory.CreateDirectory(updatesDir);

        var fileName = Path.GetFileName(new Uri(updateInfo.DownloadUrl).AbsolutePath);
        if (string.IsNullOrWhiteSpace(fileName)) fileName = $"SugarMinerGreen-{updateInfo.LatestVersion}.zip";
        var destPath = Path.Combine(updatesDir, fileName);

        using var resp = await _httpClient.GetAsync(updateInfo.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        resp.EnsureSuccessStatusCode();

        var total = resp.Content.Headers.ContentLength ?? 0;
        await using var remote = await resp.Content.ReadAsStreamAsync(cancellationToken);
        await using var local = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        long received = 0;
        int read;
        while ((read = await remote.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            received += read;
            if (total > 0)
            {
                progress?.Report(received * 100.0 / total);
            }
        }

        return destPath;
    }

    public async Task<string> CreateRollbackSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var rollbackDir = Path.Combine(_paths.DataDirectory, "rollback");
        Directory.CreateDirectory(rollbackDir);
        var snapshotPath = Path.Combine(rollbackDir, $"rollback-v{CurrentVersion}-{DateTime.UtcNow:yyyyMMddHHmmss}.zip");

        var appDir = AppContext.BaseDirectory;
        await Task.Run(() =>
        {
            if (File.Exists(snapshotPath)) File.Delete(snapshotPath);
            using var zip = ZipFile.Open(snapshotPath, ZipArchiveMode.Create);
            foreach (var file in Directory.EnumerateFiles(appDir, "*", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                zip.CreateEntryFromFile(file, Path.GetFileName(file), CompressionLevel.Fastest);
            }
        }, cancellationToken);

        return snapshotPath;
    }

    public async Task<bool> RestoreLastRollbackAsync(CancellationToken cancellationToken = default)
    {
        var rollbackDir = Path.Combine(_paths.DataDirectory, "rollback");
        if (!Directory.Exists(rollbackDir)) return false;

        var latest = Directory.EnumerateFiles(rollbackDir, "*.zip")
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();

        if (latest is null) return false;

        var staging = Path.Combine(rollbackDir, "staged_restore");
        if (Directory.Exists(staging)) Directory.Delete(staging, true);

        await Task.Run(() => ZipFile.ExtractToDirectory(latest.FullName, staging, overwriteFiles: true), cancellationToken);
        return Directory.Exists(staging);
    }

    public static int CompareSemVer(string left, string right)
    {
        var lp = left.Split('.', '-', '+').Take(3).Select(s => int.TryParse(s, out var n) ? n : 0).ToArray();
        var rp = right.Split('.', '-', '+').Take(3).Select(s => int.TryParse(s, out var n) ? n : 0).ToArray();
        for (int i = 0; i < 3; i++)
        {
            int l = i < lp.Length ? lp[i] : 0;
            int r = i < rp.Length ? rp[i] : 0;
            if (l != r) return l.CompareTo(r);
        }
        return 0;
    }
}
