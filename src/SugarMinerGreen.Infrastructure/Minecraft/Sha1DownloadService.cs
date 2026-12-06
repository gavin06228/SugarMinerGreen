using System.Security.Cryptography;

namespace SugarMinerGreen.Infrastructure.Minecraft;

public sealed record DownloadTaskItem(string Url, string DestinationPath, string? ExpectedSha1 = null);

/// <summary>
/// Downloads files concurrently with SHA-1 verification and retry support.
/// </summary>
public sealed class Sha1DownloadService
{
    private readonly HttpClient _httpClient;

    public Sha1DownloadService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task EnsureDownloadedAsync(
        DownloadTaskItem item,
        CancellationToken cancellationToken = default)
    {
        if (await IsFileValidAsync(item.DestinationPath, item.ExpectedSha1, cancellationToken))
        {
            return;
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(item.DestinationPath));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        Exception? lastError = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tempPath = item.DestinationPath + ".tmp";

            try
            {
                using var response = await _httpClient.GetAsync(item.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();

                await using (var remote = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var local = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    await remote.CopyToAsync(local, cancellationToken);
                }

                if (!string.IsNullOrWhiteSpace(item.ExpectedSha1))
                {
                    var actual = await ComputeSha1Async(tempPath, cancellationToken);
                    if (!string.Equals(actual, item.ExpectedSha1, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"SHA-1 mismatch for {item.Url}: expected {item.ExpectedSha1}, got {actual}.");
                    }
                }

                File.Move(tempPath, item.DestinationPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 3 && ex is not OperationCanceledException)
            {
                lastError = ex;
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }

                await Task.Delay(350 * attempt, cancellationToken);
            }
        }

        throw lastError ?? new HttpRequestException($"Failed to download {item.Url}");
    }

    public async Task DownloadBatchAsync(
        IReadOnlyList<DownloadTaskItem> items,
        int maxConcurrency,
        Action<int, int, string>? onItemCompleted = null,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return;
        }

        int completed = 0;
        using var gate = new SemaphoreSlim(Math.Max(1, maxConcurrency));

        var tasks = items.Select(async item =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                await EnsureDownloadedAsync(item, cancellationToken);
                var current = Interlocked.Increment(ref completed);
                onItemCompleted?.Invoke(current, items.Count, Path.GetFileName(item.DestinationPath));
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);
    }

    public static async Task<bool> IsFileValidAsync(string path, string? expectedSha1, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(expectedSha1))
        {
            return new FileInfo(path).Length > 0;
        }

        var actual = await ComputeSha1Async(path, cancellationToken);
        return string.Equals(actual, expectedSha1, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<string> ComputeSha1Async(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA1.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
