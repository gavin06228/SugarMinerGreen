using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Platforms;

/// <summary>
/// Multi-task download queue supporting live progress, speed, pause/resume (with HTTP Range), cancel, and retry.
/// </summary>
public sealed class DownloadQueueService : IDownloadQueueService
{
    private readonly HttpClient _httpClient;
    private readonly INotificationService _notificationService;
    private readonly ConcurrentDictionary<string, DownloadQueueItem> _items = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeTokens = new();
    private readonly SemaphoreSlim _concurrencyGate = new(2, 2);

    public DownloadQueueService(HttpClient httpClient, INotificationService notificationService)
    {
        _httpClient = httpClient;
        _notificationService = notificationService;
    }

    public event EventHandler<DownloadQueueItem>? ItemUpdated;

    public IReadOnlyList<DownloadQueueItem> GetSnapshot() => _items.Values.ToList();

    public Task<DownloadQueueItem> EnqueueAsync(DownloadQueueItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Status = DownloadTaskStatus.Queued;
        item.ErrorMessage = null;
        _items[item.Id] = item;
        NotifyUpdated(item);

        _ = Task.Run(() => ProcessItemAsync(item), CancellationToken.None);
        return Task.FromResult(item);
    }

    public void Pause(string itemId)
    {
        if (!_items.TryGetValue(itemId, out var item)) return;
        if (item.Status is not (DownloadTaskStatus.Downloading or DownloadTaskStatus.Queued)) return;

        item.Status = DownloadTaskStatus.Paused;
        if (_activeTokens.TryGetValue(itemId, out var cts))
        {
            cts.Cancel();
        }
        NotifyUpdated(item);
    }

    public void Resume(string itemId)
    {
        if (!_items.TryGetValue(itemId, out var item)) return;
        if (item.Status != DownloadTaskStatus.Paused) return;

        item.Status = DownloadTaskStatus.Queued;
        item.ErrorMessage = null;
        NotifyUpdated(item);
        _ = Task.Run(() => ProcessItemAsync(item), CancellationToken.None);
    }

    public void Cancel(string itemId)
    {
        if (!_items.TryGetValue(itemId, out var item)) return;
        item.Status = DownloadTaskStatus.Cancelled;
        if (_activeTokens.TryGetValue(itemId, out var cts))
        {
            cts.Cancel();
        }

        var partPath = item.DestinationPath + ".part";
        if (File.Exists(partPath))
        {
            try { File.Delete(partPath); } catch { }
        }
        NotifyUpdated(item);
    }

    public void Retry(string itemId)
    {
        if (!_items.TryGetValue(itemId, out var item)) return;
        if (item.Status is not (DownloadTaskStatus.Failed or DownloadTaskStatus.Cancelled)) return;

        item.Status = DownloadTaskStatus.Queued;
        item.ErrorMessage = null;
        item.BytesReceived = 0;
        item.ProgressPercent = 0;
        NotifyUpdated(item);
        _ = Task.Run(() => ProcessItemAsync(item), CancellationToken.None);
    }

    public void RemoveCompletedOrFailed()
    {
        foreach (var kv in _items)
        {
            if (kv.Value.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed or DownloadTaskStatus.Cancelled)
            {
                _items.TryRemove(kv.Key, out _);
            }
        }
    }

    private async Task ProcessItemAsync(DownloadQueueItem item)
    {
        await _concurrencyGate.WaitAsync();
        var cts = new CancellationTokenSource();
        _activeTokens[item.Id] = cts;

        try
        {
            if (item.Status is DownloadTaskStatus.Paused or DownloadTaskStatus.Cancelled)
            {
                return;
            }

            item.Status = DownloadTaskStatus.Downloading;
            NotifyUpdated(item);

            var destDir = Path.GetDirectoryName(Path.GetFullPath(item.DestinationPath));
            if (!string.IsNullOrWhiteSpace(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            var partPath = item.DestinationPath + ".part";
            long existingOffset = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;

            using var request = new HttpRequestMessage(HttpMethod.Get, item.Url);
            if (existingOffset > 0)
            {
                request.Headers.Range = new RangeHeaderValue(existingOffset, null);
            }

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                existingOffset = 0;
                if (File.Exists(partPath)) File.Delete(partPath);
                using var retryResp = await _httpClient.GetAsync(item.Url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                await StreamToPartFileAsync(retryResp, partPath, 0, item, cts.Token);
            }
            else
            {
                response.EnsureSuccessStatusCode();
                bool append = response.StatusCode == HttpStatusCode.PartialContent && existingOffset > 0;
                await StreamToPartFileAsync(response, partPath, append ? existingOffset : 0, item, cts.Token);
            }

            if (!string.IsNullOrWhiteSpace(item.ExpectedSha1))
            {
                await using var shaStream = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var hash = Convert.ToHexString(await SHA1.HashDataAsync(shaStream, cts.Token)).ToLowerInvariant();
                if (!string.Equals(hash, item.ExpectedSha1, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"SHA-1 mismatch for {item.Title}.");
                }
            }

            File.Move(partPath, item.DestinationPath, overwrite: true);
            item.Status = DownloadTaskStatus.Completed;
            item.ProgressPercent = 100;
            item.SpeedBytesPerSecond = 0;
            NotifyUpdated(item);

            await _notificationService.NotifyAsync(
                NotificationCategory.DownloadCompleted,
                "Download Completed",
                $"{item.Title} finished downloading.");
        }
        catch (OperationCanceledException)
        {
            // Paused or Cancelled already updated item.Status
            item.SpeedBytesPerSecond = 0;
            NotifyUpdated(item);
        }
        catch (Exception ex)
        {
            item.Status = DownloadTaskStatus.Failed;
            item.ErrorMessage = ex.Message;
            item.SpeedBytesPerSecond = 0;
            NotifyUpdated(item);

            await _notificationService.NotifyAsync(
                NotificationCategory.DownloadFailed,
                "Download Failed",
                $"{item.Title}: {ex.Message}");
        }
        finally
        {
            _activeTokens.TryRemove(item.Id, out _);
            cts.Dispose();
            _concurrencyGate.Release();
        }
    }

    private async Task StreamToPartFileAsync(
        HttpResponseMessage response,
        string partPath,
        long startOffset,
        DownloadQueueItem item,
        CancellationToken ct)
    {
        var contentLen = response.Content.Headers.ContentLength;
        item.TotalBytes = contentLen.HasValue ? startOffset + contentLen.Value : item.TotalBytes;
        item.BytesReceived = startOffset;

        var mode = startOffset > 0 ? FileMode.Append : FileMode.Create;
        await using var remote = await response.Content.ReadAsStreamAsync(ct);
        await using var local = new FileStream(partPath, mode, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        var sw = Stopwatch.StartNew();
        long windowBytes = 0;

        int read;
        while ((read = await remote.ReadAsync(buffer, ct)) > 0)
        {
            await local.WriteAsync(buffer.AsMemory(0, read), ct);
            item.BytesReceived += read;
            windowBytes += read;

            if (sw.ElapsedMilliseconds >= 250)
            {
                item.SpeedBytesPerSecond = windowBytes / sw.Elapsed.TotalSeconds;
                item.ProgressPercent = item.TotalBytes > 0
                    ? Math.Clamp(item.BytesReceived * 100.0 / item.TotalBytes, 0, 100)
                    : 0;
                NotifyUpdated(item);
                windowBytes = 0;
                sw.Restart();
            }
        }
    }

    private void NotifyUpdated(DownloadQueueItem item) => ItemUpdated?.Invoke(this, item);
}
