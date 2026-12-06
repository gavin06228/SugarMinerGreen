using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Core.Interfaces;

public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedText);
}

public interface IAccountRepository
{
    Task<IReadOnlyList<StoredAccount>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<StoredAccount?> GetActiveAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(StoredAccount account, CancellationToken cancellationToken = default);
    Task SetActiveAsync(string accountId, CancellationToken cancellationToken = default);
    Task DeleteAsync(string accountId, CancellationToken cancellationToken = default);
}

public interface IAuthService
{
    Task<IReadOnlyList<StoredAccount>> GetAccountsAsync(CancellationToken cancellationToken = default);
    Task<StoredAccount?> GetActiveAccountAsync(CancellationToken cancellationToken = default);
    Task SetActiveAccountAsync(string accountId, CancellationToken cancellationToken = default);
    Task DeleteAccountAsync(string accountId, CancellationToken cancellationToken = default);

    Task<StoredAccount> CreateOfflineTestAccountAsync(string username, CancellationToken cancellationToken = default);

    Task<LittleSkinAuthResponse> LoginLittleSkinAsync(
        string emailOrUsername,
        string password,
        string? selectedProfileId = null,
        CancellationToken cancellationToken = default);

    Task<MicrosoftDeviceCodeInfo> StartMicrosoftDeviceCodeAsync(string azureClientId, CancellationToken cancellationToken = default);

    Task<StoredAccount> CompleteMicrosoftDeviceCodeAsync(
        string azureClientId,
        MicrosoftDeviceCodeInfo deviceCode,
        CancellationToken cancellationToken = default);

    Task<LaunchAccount> ResolveLaunchAccountAsync(StoredAccount account, CancellationToken cancellationToken = default);
    Task<string?> EnsureAuthlibInjectorJarAsync(CancellationToken cancellationToken = default);
}

public interface IModPlatformService
{
    Task<IReadOnlyList<ModSearchResult>> SearchAsync(
        PlatformSource platform,
        string query,
        ContentCategory category,
        string? minecraftVersion = null,
        ModLoaderType? loaderType = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ModVersionInfo>> GetVersionsAsync(
        PlatformSource platform,
        string projectId,
        string? minecraftVersion = null,
        ModLoaderType? loaderType = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InstalledContentItem>> GetInstalledContentAsync(
        string instanceId,
        ContentCategory category,
        CancellationToken cancellationToken = default);

    Task CheckModrinthUpdatesAsync(
        string instanceId,
        IList<InstalledContentItem> items,
        CancellationToken cancellationToken = default);

    Task ToggleEnabledAsync(string instanceId, InstalledContentItem item, CancellationToken cancellationToken = default);
    Task RemoveInstalledAsync(string instanceId, InstalledContentItem item, CancellationToken cancellationToken = default);
    Task ImportLocalContentAsync(string instanceId, ContentCategory category, string sourcePath, CancellationToken cancellationToken = default);
    Task ExportInstalledContentAsync(string instanceId, ContentCategory category, string destinationZipPath, CancellationToken cancellationToken = default);
    Task<GameInstance> ImportMrpackAsync(string mrpackFilePath, string? overrideName = null, IProgress<LaunchProgressReport>? progress = null, CancellationToken cancellationToken = default);
}

public interface IDownloadQueueService
{
    event EventHandler<DownloadQueueItem>? ItemUpdated;
    IReadOnlyList<DownloadQueueItem> GetSnapshot();
    Task<DownloadQueueItem> EnqueueAsync(DownloadQueueItem item, CancellationToken cancellationToken = default);
    void Pause(string itemId);
    void Resume(string itemId);
    void Cancel(string itemId);
    void Retry(string itemId);
    void RemoveCompletedOrFailed();
}

public interface IConflictDetectorService
{
    Task<ConflictScanReport> ScanInstanceAsync(GameInstance instance, CancellationToken cancellationToken = default);
}

public interface IBackupPolicyService
{
    Task TriggerAutoBackupIfEnabledAsync(string instanceId, BackupTriggerType trigger, CancellationToken cancellationToken = default);
    void ConfigureSchedule(BackupPolicySettings policy, Func<IReadOnlyList<string>> activeInstanceIdsProvider);
}

public interface INotificationService
{
    event EventHandler<NotificationRecord>? NotificationAdded;
    bool IsDoNotDisturb { get; set; }
    Task<IReadOnlyList<NotificationRecord>> GetHistoryAsync(CancellationToken cancellationToken = default);
    Task NotifyAsync(NotificationCategory category, string title, string message, CancellationToken cancellationToken = default);
    Task MarkAllReadAsync(CancellationToken cancellationToken = default);
    Task ClearHistoryAsync(CancellationToken cancellationToken = default);
}

public interface IAppUpdateService
{
    string CurrentVersion { get; }
    Task<LauncherUpdateInfo> CheckForUpdatesAsync(string? feedUrl = null, CancellationToken cancellationToken = default);
    Task<string> DownloadUpdatePackageAsync(LauncherUpdateInfo updateInfo, IProgress<double>? progress = null, CancellationToken cancellationToken = default);
    Task<string> CreateRollbackSnapshotAsync(CancellationToken cancellationToken = default);
    Task<bool> RestoreLastRollbackAsync(CancellationToken cancellationToken = default);
}
