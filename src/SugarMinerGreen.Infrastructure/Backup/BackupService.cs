using System.IO.Compression;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Backup;

/// <summary>
/// Creates and safely restores ZIP backups for full instances or world saves.
/// </summary>
public sealed class BackupService : IBackupService
{
    private readonly IAppPaths _paths;
    private readonly IInstanceRepository _instanceRepository;
    private readonly IBackupRepository _backupRepository;
    private readonly IInstanceService _instanceService;

    public BackupService(
        IAppPaths paths,
        IInstanceRepository instanceRepository,
        IBackupRepository backupRepository,
        IInstanceService instanceService)
    {
        _paths = paths;
        _instanceRepository = instanceRepository;
        _backupRepository = backupRepository;
        _instanceService = instanceService;
    }

    public Task<IReadOnlyList<InstanceBackupRecord>> GetBackupsForInstanceAsync(
        string instanceId,
        CancellationToken cancellationToken = default) =>
        _backupRepository.GetByInstanceIdAsync(instanceId, cancellationToken);

    public async Task<InstanceBackupRecord> CreateBackupAsync(
        string instanceId,
        BackupScope scope,
        BackupTriggerType trigger,
        string? notes = null,
        CancellationToken cancellationToken = default)
    {
        var instance = await _instanceRepository.GetByIdAsync(instanceId, cancellationToken)
            ?? throw new KeyNotFoundException($"Instance '{instanceId}' not found.");

        var instanceDir = _instanceService.GetInstanceDirectory(instance.Id);
        Directory.CreateDirectory(instanceDir);

        var sourceDir = scope == BackupScope.WorldOnly
            ? Path.Combine(instanceDir, "saves")
            : instanceDir;

        if (!Directory.Exists(sourceDir))
        {
            Directory.CreateDirectory(sourceDir);
        }

        var backupFolder = Path.Combine(_paths.BackupsDirectory, instance.Id);
        Directory.CreateDirectory(backupFolder);

        var backupId = Guid.NewGuid().ToString("N");
        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var archivePath = Path.Combine(backupFolder, $"{timestamp}-{scope}-{backupId[..8]}.zip");

        await Task.Run(() =>
        {
            ZipFile.CreateFromDirectory(sourceDir, archivePath, CompressionLevel.Optimal, includeBaseDirectory: false);
        }, cancellationToken);

        var fileInfo = new FileInfo(archivePath);
        var record = new InstanceBackupRecord
        {
            Id = backupId,
            InstanceId = instance.Id,
            InstanceName = instance.Name,
            Scope = scope,
            TriggerType = trigger,
            ArchivePath = archivePath,
            SizeBytes = fileInfo.Exists ? fileInfo.Length : 0,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            Notes = notes?.Trim() ?? string.Empty
        };

        await _backupRepository.SaveAsync(record, cancellationToken);
        return record;
    }

    public async Task RestoreBackupAsync(string backupId, CancellationToken cancellationToken = default)
    {
        var backup = await _backupRepository.GetByIdAsync(backupId, cancellationToken)
            ?? throw new KeyNotFoundException($"Backup '{backupId}' not found.");

        if (!File.Exists(backup.ArchivePath))
        {
            throw new FileNotFoundException("Backup archive file is missing on disk.", backup.ArchivePath);
        }

        var instanceDir = _instanceService.GetInstanceDirectory(backup.InstanceId);
        var targetDir = backup.Scope == BackupScope.WorldOnly
            ? Path.Combine(instanceDir, "saves")
            : instanceDir;

        // Extract safely to staging directory first, then replace target to avoid partial corruption
        var stagingDir = Path.Combine(_paths.BackupsDirectory, "_restore_staging", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);

        try
        {
            await Task.Run(() =>
            {
                ZipFile.ExtractToDirectory(backup.ArchivePath, stagingDir, overwriteFiles: true);

                if (Directory.Exists(targetDir))
                {
                    Directory.Delete(targetDir, recursive: true);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(targetDir)!);
                MoveDirectorySafe(stagingDir, targetDir);
            }, cancellationToken);
        }
        finally
        {
            if (Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { }
            }
        }
    }

    public async Task DeleteBackupAsync(string backupId, CancellationToken cancellationToken = default)
    {
        var backup = await _backupRepository.GetByIdAsync(backupId, cancellationToken);
        if (backup is not null && File.Exists(backup.ArchivePath))
        {
            File.Delete(backup.ArchivePath);
        }

        await _backupRepository.DeleteAsync(backupId, cancellationToken);
    }

    private static void MoveDirectorySafe(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Move(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var dir in Directory.GetDirectories(source))
        {
            MoveDirectorySafe(dir, Path.Combine(destination, Path.GetFileName(dir)));
        }
    }
}
