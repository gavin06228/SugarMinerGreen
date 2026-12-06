using SugarMinerGreen.Core.Models;
using SugarMinerGreen.Infrastructure.Backup;
using SugarMinerGreen.Infrastructure.Instances;
using SugarMinerGreen.Infrastructure.Loaders;
using SugarMinerGreen.Infrastructure.Persistence;
using Xunit;

namespace SugarMinerGreen.Tests;

public sealed class InstanceAndBackupTests : IDisposable
{
    private readonly string _tempRoot;

    public InstanceAndBackupTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "SugarMinerGreenInstTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task InstanceLifecycle_CreateRenameCloneExportBackupRestoreDelete_WorksEndToEnd()
    {
        var paths = new AppPaths(_tempRoot);
        var instanceRepo = new SqliteInstanceRepository(paths);
        var backupRepo = new SqliteBackupRepository(paths);
        var forbric = new ForbricCatalogService();
        var instanceService = new InstanceService(paths, instanceRepo, forbric);
        var backupService = new BackupService(paths, instanceRepo, backupRepo, instanceService);

        // 1. Create
        var created = await instanceService.CreateAsync(new CreateInstanceRequest(
            Name: "Emerald Survival",
            MinecraftVersion: "1.21.4",
            LoaderType: ModLoaderType.Fabric,
            LoaderVersion: "0.16.10",
            UseAutoMemory: true,
            MinMemoryMb: 1024,
            MaxMemoryMb: 4096,
            PerformanceMode: PerformanceMode.Compatibility));

        var instanceDir = instanceService.GetInstanceDirectory(created.Id);
        Assert.True(Directory.Exists(Path.Combine(instanceDir, "mods")));
        Assert.True(Directory.Exists(Path.Combine(instanceDir, "saves")));

        // 2. Rename
        var renamed = await instanceService.RenameAsync(created.Id, "Emerald Survival Renamed");
        Assert.Equal("Emerald Survival Renamed", renamed.Name);

        // 3. Create world save marker & Backup WorldOnly
        var worldFile = Path.Combine(instanceDir, "saves", "level.txt");
        await File.WriteAllTextAsync(worldFile, "original-world-data");

        var backup = await backupService.CreateBackupAsync(
            created.Id,
            BackupScope.WorldOnly,
            BackupTriggerType.Manual,
            "Before test edit");
        Assert.True(File.Exists(backup.ArchivePath));

        // 4. Modify world file & Restore backup
        await File.WriteAllTextAsync(worldFile, "corrupted-data");
        await backupService.RestoreBackupAsync(backup.Id);
        Assert.Equal("original-world-data", await File.ReadAllTextAsync(worldFile));

        // 5. Clone
        var cloned = await instanceService.CloneAsync(created.Id);
        Assert.NotEqual(created.Id, cloned.Id);
        Assert.True(File.Exists(Path.Combine(instanceService.GetInstanceDirectory(cloned.Id), "saves", "level.txt")));

        // 6. Export ZIP
        var exportZip = Path.Combine(_tempRoot, "exported.zip");
        await instanceService.ExportAsync(created.Id, exportZip);
        Assert.True(File.Exists(exportZip));

        // 7. Delete
        await instanceService.DeleteAsync(cloned.Id, deleteFiles: true);
        Assert.False(Directory.Exists(instanceService.GetInstanceDirectory(cloned.Id)));
    }

    [Fact]
    public async Task CreateInstance_BlocksUnsupportedForbricVersion()
    {
        var paths = new AppPaths(_tempRoot);
        var instanceRepo = new SqliteInstanceRepository(paths);
        var forbric = new ForbricCatalogService();
        var instanceService = new InstanceService(paths, instanceRepo, forbric);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            instanceService.CreateAsync(new CreateInstanceRequest(
                Name: "Invalid Forbric",
                MinecraftVersion: "1.20.1",
                LoaderType: ModLoaderType.Forbric,
                LoaderVersion: null,
                UseAutoMemory: true,
                MinMemoryMb: 1024,
                MaxMemoryMb: 4096,
                PerformanceMode: PerformanceMode.Compatibility)));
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
            // Ignore temp cleanup errors
        }
    }
}
