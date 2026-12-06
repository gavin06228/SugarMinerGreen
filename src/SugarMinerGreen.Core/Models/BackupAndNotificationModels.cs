namespace SugarMinerGreen.Core.Models;

public sealed class BackupPolicySettings
{
    public bool PreLaunchBackup { get; set; }
    public bool PreModEditBackup { get; set; } = true;
    public bool PreUpdateBackup { get; set; } = true;
    public int AutoBackupIntervalMinutes { get; set; }
    public int MaxRetentionCount { get; set; } = 5;
    public BackupScope DefaultAutoScope { get; set; } = BackupScope.WorldOnly;
}

public enum NotificationCategory
{
    DownloadCompleted,
    DownloadFailed,
    GameCrashed,
    JavaReady,
    UpdateAvailable,
    BackupCompleted,
    General
}

public sealed class NotificationRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public NotificationCategory Category { get; set; } = NotificationCategory.General;
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool IsRead { get; set; }
    public bool SuppressedByDnd { get; set; }
}

public sealed record LauncherUpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    bool IsUpdateAvailable,
    string ReleaseNotes,
    string? DownloadUrl,
    DateTimeOffset? PublishedAtUtc,
    bool HasRollbackSnapshot,
    string StatusMessage);
