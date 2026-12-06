using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Core.Interfaces;

public interface IJavaDetectorService
{
    Task<IReadOnlyList<JavaRuntimeInfo>> DetectAllAsync(bool forceRefresh = false, CancellationToken cancellationToken = default);
    Task<JavaRuntimeInfo?> ValidateExecutableAsync(string executablePath, JavaDiscoverySource source = JavaDiscoverySource.UserCustom, CancellationToken cancellationToken = default);
    Task<JavaRuntimeInfo> AddCustomJavaAsync(string executablePath, CancellationToken cancellationToken = default);
    Task RemoveCustomJavaAsync(string executablePath, CancellationToken cancellationToken = default);
    JavaRequirement ResolveJavaRequirement(GameInstance instance);
    JavaCompatibilityResult EvaluateCompatibility(GameInstance instance, JavaRuntimeInfo? runtime);
    JavaRuntimeInfo? SelectBestJava(GameInstance instance, IReadOnlyList<JavaRuntimeInfo> runtimes);
}

public interface IHardwareDetectorService
{
    Task<HardwareInfo> DetectAsync(string? targetPath = null, CancellationToken cancellationToken = default);
    MemoryRecommendation CalculateMemoryRecommendation(HardwareInfo hardware, ModLoaderType loaderType);
    MemoryValidationResult ValidateManualMemory(int minMb, int maxMb, HardwareInfo hardware, JavaRuntimeInfo? selectedJava);
}

public interface IForbricCatalogService
{
    Task<ForbricSupportInfo> GetSupportInfoAsync(bool forceRefresh = false, CancellationToken cancellationToken = default);
    (bool IsAllowed, string MessageKey, string DetailText) CheckCompatibility(string minecraftVersion, ForbricSupportInfo supportInfo);
}

public interface IInstanceRepository
{
    Task<IReadOnlyList<GameInstance>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<GameInstance?> GetByIdAsync(string id, CancellationToken cancellationToken = default);
    Task SaveAsync(GameInstance instance, CancellationToken cancellationToken = default);
    Task DeleteAsync(string id, CancellationToken cancellationToken = default);
}

public interface IInstanceService
{
    string GetInstanceDirectory(string instanceId);
    Task<IReadOnlyList<GameInstance>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<GameInstance> CreateAsync(CreateInstanceRequest request, CancellationToken cancellationToken = default);
    Task<GameInstance> RenameAsync(string instanceId, string newName, CancellationToken cancellationToken = default);
    Task<GameInstance> CloneAsync(string instanceId, string? newName = null, CancellationToken cancellationToken = default);
    Task UpdateAsync(GameInstance instance, CancellationToken cancellationToken = default);
    Task DeleteAsync(string instanceId, bool deleteFiles, CancellationToken cancellationToken = default);
    Task ExportAsync(string instanceId, string destinationZipPath, CancellationToken cancellationToken = default);
}

public interface IBackupRepository
{
    Task<IReadOnlyList<InstanceBackupRecord>> GetByInstanceIdAsync(string instanceId, CancellationToken cancellationToken = default);
    Task<InstanceBackupRecord?> GetByIdAsync(string backupId, CancellationToken cancellationToken = default);
    Task SaveAsync(InstanceBackupRecord record, CancellationToken cancellationToken = default);
    Task DeleteAsync(string backupId, CancellationToken cancellationToken = default);
}

public interface IBackupService
{
    Task<IReadOnlyList<InstanceBackupRecord>> GetBackupsForInstanceAsync(string instanceId, CancellationToken cancellationToken = default);
    Task<InstanceBackupRecord> CreateBackupAsync(string instanceId, BackupScope scope, BackupTriggerType trigger, string? notes = null, CancellationToken cancellationToken = default);
    Task RestoreBackupAsync(string backupId, CancellationToken cancellationToken = default);
    Task DeleteBackupAsync(string backupId, CancellationToken cancellationToken = default);
}
