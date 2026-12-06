using System.Diagnostics;
using System.Globalization;
using System.Security;
using Microsoft.Data.Sqlite;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;
using SugarMinerGreen.Infrastructure.Persistence;

namespace SugarMinerGreen.Infrastructure.Notifications;

/// <summary>
/// Persists launcher notifications to SQLite, supports Do Not Disturb mode,
/// and dispatches native Windows Toast notifications when permitted.
/// </summary>
public sealed class NotificationService : INotificationService
{
    private readonly SqliteDatabaseInitializer _initializer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public NotificationService(IAppPaths paths, bool initialDnd = false)
    {
        _initializer = new SqliteDatabaseInitializer(paths.DatabasePath);
        IsDoNotDisturb = initialDnd;
    }

    public event EventHandler<NotificationRecord>? NotificationAdded;

    public bool IsDoNotDisturb { get; set; }

    public async Task<IReadOnlyList<NotificationRecord>> GetHistoryAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        var list = new List<NotificationRecord>();
        await using var conn = new SqliteConnection(_initializer.ConnectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Category, Title, Message, CreatedAtUtc, IsRead, SuppressedByDnd
            FROM NotificationHistory
            ORDER BY CreatedAtUtc DESC
            LIMIT 100;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new NotificationRecord
            {
                Id = reader.GetString(0),
                Category = Enum.TryParse<NotificationCategory>(reader.GetString(1), true, out var cat) ? cat : NotificationCategory.General,
                Title = reader.GetString(2),
                Message = reader.GetString(3),
                CreatedAtUtc = DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
                IsRead = reader.GetInt32(5) == 1,
                SuppressedByDnd = reader.GetInt32(6) == 1
            });
        }

        return list;
    }

    public async Task NotifyAsync(
        NotificationCategory category,
        string title,
        string message,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        var record = new NotificationRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Category = category,
            Title = title,
            Message = message,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            IsRead = false,
            SuppressedByDnd = IsDoNotDisturb
        };

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO NotificationHistory (Id, Category, Title, Message, CreatedAtUtc, IsRead, SuppressedByDnd)
                VALUES ($id, $cat, $title, $msg, $created, $read, $dnd);
                """;
            cmd.Parameters.AddWithValue("$id", record.Id);
            cmd.Parameters.AddWithValue("$cat", record.Category.ToString());
            cmd.Parameters.AddWithValue("$title", record.Title);
            cmd.Parameters.AddWithValue("$msg", record.Message);
            cmd.Parameters.AddWithValue("$created", record.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$read", 0);
            cmd.Parameters.AddWithValue("$dnd", record.SuppressedByDnd ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        NotificationAdded?.Invoke(this, record);

        if (!IsDoNotDisturb && OperatingSystem.IsWindows())
        {
            TryShowWindowsToast(record.Title, record.Message);
        }
    }

    public async Task MarkAllReadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE NotificationHistory SET IsRead = 1;";
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearHistoryAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM NotificationHistory;";
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void TryShowWindowsToast(string title, string message)
    {
        try
        {
            var safeTitle = SecurityElement.Escape(title) ?? "SugarMiner Green";
            var safeMsg = SecurityElement.Escape(message) ?? string.Empty;

            var script = $"""
                [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
                [Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
                $xml = New-Object Windows.Data.Xml.Dom.XmlDocument
                $xml.LoadXml("<toast><visual><binding template='ToastGeneric'><text>{safeTitle}</text><text>{safeMsg}</text></binding></visual></toast>")
                $toast = [Windows.UI.Notifications.ToastNotification]::new($xml)
                [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('SugarMiner Green').Show($toast)
                """;

            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch
        {
            // Never crash application if Windows Toast API is unavailable
        }
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized) return;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_initialized)
            {
                await _initializer.InitializeAsync(cancellationToken);
                _initialized = true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
