using System.IO.Compression;
using SugarMinerGreen.Core.Models;
using SugarMinerGreen.Infrastructure.Backup;
using SugarMinerGreen.Infrastructure.Diagnostics;
using SugarMinerGreen.Infrastructure.Instances;
using SugarMinerGreen.Infrastructure.Loaders;
using SugarMinerGreen.Infrastructure.Notifications;
using SugarMinerGreen.Infrastructure.Persistence;
using SugarMinerGreen.Infrastructure.Platforms;
using SugarMinerGreen.Infrastructure.Security;
using SugarMinerGreen.Infrastructure.SystemDetection;
using SugarMinerGreen.Infrastructure.Updates;
using Xunit;

namespace SugarMinerGreen.Tests;

public sealed class Stage5Tests : IDisposable
{
    private readonly string _tempRoot;

    public Stage5Tests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "SugarMinerGreenStage5Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void DpapiSecretProtector_RoundTripsTokenWithoutPlaintextExposure()
    {
        var protector = new DpapiSecretProtector();
        const string token = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.secret";

        var protectedText = protector.Protect(token);
        Assert.NotEqual(token, protectedText);
        Assert.DoesNotContain("secret", protectedText, StringComparison.Ordinal);

        var unwrapped = protector.Unprotect(protectedText);
        Assert.Equal(token, unwrapped);
    }

    [Fact]
    public async Task AccountRepository_SavesAndSwitchesActiveAccount()
    {
        var paths = new AppPaths(_tempRoot);
        var repo = new SqliteAccountRepository(paths);

        var a1 = new StoredAccount { Id = "acc1", AccountType = AccountType.OfflineTest, Username = "Player1", Uuid = "111", IsActive = true };
        var a2 = new StoredAccount { Id = "acc2", AccountType = AccountType.LittleSkin, Username = "Player2", Uuid = "222", IsActive = true };

        await repo.SaveAsync(a1);
        await repo.SaveAsync(a2);

        var active = await repo.GetActiveAsync();
        Assert.NotNull(active);
        Assert.Equal("acc2", active!.Id);

        await repo.SetActiveAsync("acc1");
        var switched = await repo.GetActiveAsync();
        Assert.Equal("acc1", switched!.Id);
    }

    [Fact]
    public async Task ConflictDetector_DetectsLoaderMismatchMissingDependencyAndShaderLoader()
    {
        var paths = new AppPaths(_tempRoot);
        var settingsRepo = new SqliteSettingsRepository(paths);
        var instanceRepo = new SqliteInstanceRepository(paths);
        var backupRepo = new SqliteBackupRepository(paths);
        var forbric = new ForbricCatalogService();
        var instanceService = new InstanceService(paths, instanceRepo, forbric);
        var backupService = new BackupService(paths, instanceRepo, backupRepo, instanceService);
        var notif = new NotificationService(paths, initialDnd: true);
        var backupPolicy = new BackupPolicyService(settingsRepo, backupService, notif);
        var modService = new ModPlatformService(paths, new HttpClient(), settingsRepo, new DpapiSecretProtector(), instanceService, backupPolicy);
        var javaDetector = new JavaDetectorService(paths);
        var detector = new ConflictDetectorService(instanceService, javaDetector, modService);

        var inst = await instanceService.CreateAsync(new CreateInstanceRequest(
            "ConflictTest", "1.21.4", ModLoaderType.Fabric, null, true, 1024, 4096, PerformanceMode.Compatibility));
        var instDir = instanceService.GetInstanceDirectory(inst.Id);

        // Create a dummy Fabric mod JAR requiring fabric-api and MC 1.20.1
        var modJar = Path.Combine(instDir, "mods", "example-mod.jar");
        using (var zip = ZipFile.Open(modJar, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("fabric.mod.json");
            using var sw = new StreamWriter(entry.Open());
            await sw.WriteAsync("""
                {
                  "schemaVersion": 1,
                  "id": "examplemod",
                  "version": "1.0.0",
                  "name": "Example Mod",
                  "depends": {
                    "fabric-api": "*",
                    "minecraft": "~1.20.1"
                  }
                }
                """);
        }

        // Create dummy shaderpack without Iris
        await File.WriteAllBytesAsync(Path.Combine(instDir, "shaderpacks", "fancy.zip"), [80, 75, 5, 6]);

        var report = await detector.ScanInstanceAsync(inst);
        Assert.Contains(report.Issues, i => i.Category == "MinecraftVersion" && i.Severity == ConflictSeverity.ConfirmedError);
        Assert.Contains(report.Issues, i => i.Category == "Dependency" && i.Severity == ConflictSeverity.ConfirmedError);
        Assert.Contains(report.Issues, i => i.Category == "ShaderLoader" && i.Severity == ConflictSeverity.SuspectedWarning);
    }

    [Fact]
    public async Task NotificationService_RespectsDoNotDisturbAndStoresHistory()
    {
        var paths = new AppPaths(_tempRoot);
        var service = new NotificationService(paths, initialDnd: true);

        await service.NotifyAsync(NotificationCategory.BackupCompleted, "Backup Ready", "World saved.");
        var history = await service.GetHistoryAsync();

        Assert.Single(history);
        Assert.True(history[0].SuppressedByDnd);
        Assert.Equal("Backup Ready", history[0].Title);
    }

    [Fact]
    public void SemVerComparison_DetectsNewerVersion()
    {
        Assert.True(AppUpdateService.CompareSemVer("1.2.0", "1.0.0") > 0);
        Assert.Equal(0, AppUpdateService.CompareSemVer("1.0.0", "1.0.0"));
    }

    [Fact]
    public async Task BackupPolicyService_EnforcesRetentionCountWhilePreservingManualBackups()
    {
        var paths = new AppPaths(_tempRoot);
        var settingsRepo = new SqliteSettingsRepository(paths);
        await settingsRepo.SaveAsync(new AppSettings
        {
            BackupPolicy = new BackupPolicySettings
            {
                PreModEditBackup = true,
                MaxRetentionCount = 2,
                DefaultAutoScope = BackupScope.WorldOnly
            }
        });

        var instanceRepo = new SqliteInstanceRepository(paths);
        var backupRepo = new SqliteBackupRepository(paths);
        var instanceService = new InstanceService(paths, instanceRepo, new ForbricCatalogService());
        var backupService = new BackupService(paths, instanceRepo, backupRepo, instanceService);
        var notif = new NotificationService(paths, initialDnd: true);
        var policyService = new BackupPolicyService(settingsRepo, backupService, notif);

        var inst = await instanceService.CreateAsync(new CreateInstanceRequest(
            "RetentionTest", "1.21.4", ModLoaderType.Vanilla, null, true, 1024, 2048, PerformanceMode.Compatibility));

        // 1 manual backup + 3 auto backups -> retention 2 should keep manual + latest 2 auto = 3 total
        await backupService.CreateBackupAsync(inst.Id, BackupScope.WorldOnly, BackupTriggerType.Manual, "Manual");
        for (int i = 0; i < 3; i++)
        {
            await policyService.TriggerAutoBackupIfEnabledAsync(inst.Id, BackupTriggerType.PreModEdit);
            await Task.Delay(30);
        }

        var remaining = await backupService.GetBackupsForInstanceAsync(inst.Id);
        Assert.Equal(1, remaining.Count(b => b.TriggerType == BackupTriggerType.Manual));
        Assert.Equal(2, remaining.Count(b => b.TriggerType == BackupTriggerType.PreModEdit));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }
}
