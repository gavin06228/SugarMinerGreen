using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Backup;

/// <summary>
/// Executes automated pre-launch, pre-mod-edit, pre-update, and scheduled backups
/// while enforcing per-instance retention limits.
/// </summary>
public sealed class BackupPolicyService : IBackupPolicyService, IDisposable
{
    private readonly ISettingsRepository _settingsRepository;
    private readonly IBackupService _backupService;
    private readonly INotificationService _notificationService;

    private Timer? _timer;
    private BackupPolicySettings _activePolicy = new();
    private Func<IReadOnlyList<string>>? _instanceIdsProvider;

    public BackupPolicyService(
        ISettingsRepository settingsRepository,
        IBackupService backupService,
        INotificationService notificationService)
    {
        _settingsRepository = settingsRepository;
        _backupService = backupService;
        _notificationService = notificationService;
    }

    public async Task TriggerAutoBackupIfEnabledAsync(
        string instanceId,
        BackupTriggerType trigger,
        CancellationToken cancellationToken = default)
    {
        var settings = await _settingsRepository.LoadAsync(cancellationToken);
        var policy = settings.BackupPolicy;

        bool shouldRun = trigger switch
        {
            BackupTriggerType.PreLaunch => policy.PreLaunchBackup,
            BackupTriggerType.PreModEdit => policy.PreModEditBackup,
            BackupTriggerType.PreUpdate => policy.PreUpdateBackup,
            BackupTriggerType.Scheduled => policy.AutoBackupIntervalMinutes > 0,
            _ => false
        };

        if (!shouldRun)
        {
            return;
        }

        await _backupService.CreateBackupAsync(
            instanceId,
            policy.DefaultAutoScope,
            trigger,
            notes: $"Auto backup ({trigger})",
            cancellationToken);

        await EnforceRetentionAsync(instanceId, policy.MaxRetentionCount, cancellationToken);

        await _notificationService.NotifyAsync(
            NotificationCategory.BackupCompleted,
            "Auto Backup Completed",
            $"Created {policy.DefaultAutoScope} backup ({trigger}) for instance.",
            cancellationToken);
    }

    public void ConfigureSchedule(BackupPolicySettings policy, Func<IReadOnlyList<string>> activeInstanceIdsProvider)
    {
        _activePolicy = policy;
        _instanceIdsProvider = activeInstanceIdsProvider;

        _timer?.Dispose();
        _timer = null;

        if (policy.AutoBackupIntervalMinutes <= 0)
        {
            return;
        }

        var interval = TimeSpan.FromMinutes(policy.AutoBackupIntervalMinutes);
        _timer = new Timer(_ => _ = RunScheduledSweepAsync(), null, interval, interval);
    }

    private async Task EnforceRetentionAsync(string instanceId, int maxRetentionCount, CancellationToken cancellationToken)
    {
        var all = await _backupService.GetBackupsForInstanceAsync(instanceId, cancellationToken);
        var autoBackups = all
            .Where(b => b.TriggerType != BackupTriggerType.Manual)
            .OrderByDescending(b => b.CreatedAtUtc)
            .ToList();

        foreach (var excess in autoBackups.Skip(Math.Max(1, maxRetentionCount)))
        {
            await _backupService.DeleteBackupAsync(excess.Id, cancellationToken);
        }
    }

    private async Task RunScheduledSweepAsync()
    {
        if (_instanceIdsProvider is null) return;
        foreach (var id in _instanceIdsProvider())
        {
            try
            {
                await TriggerAutoBackupIfEnabledAsync(id, BackupTriggerType.Scheduled);
            }
            catch
            {
                // Continue sweeping other instances
            }
        }
    }

    public void Dispose() => _timer?.Dispose();
}
