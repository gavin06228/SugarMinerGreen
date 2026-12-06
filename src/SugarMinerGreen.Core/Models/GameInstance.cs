namespace SugarMinerGreen.Core.Models;

public enum ModLoaderType
{
    Vanilla,
    Fabric,
    Forge,
    NeoForge,
    Forbric
}

public enum PerformanceMode
{
    Compatibility,
    Balanced,
    HighPerformance
}

public enum BackupScope
{
    FullInstance,
    WorldOnly
}

public enum BackupTriggerType
{
    Manual,
    PreLaunch,
    PreModEdit,
    PreUpdate,
    Scheduled
}

public sealed class GameInstance
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New Instance";
    public string MinecraftVersion { get; set; } = "1.21.4";
    public ModLoaderType LoaderType { get; set; } = ModLoaderType.Vanilla;
    public string? LoaderVersion { get; set; }
    public int? OfficialJavaMajorVersion { get; set; }
    public string? PreferredJavaPath { get; set; }
    public bool UseAutoMemory { get; set; } = true;
    public int MinMemoryMb { get; set; } = 1024;
    public int MaxMemoryMb { get; set; } = 4096;
    public PerformanceMode PerformanceMode { get; set; } = PerformanceMode.Compatibility;
    public string Notes { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastPlayedAtUtc { get; set; }

    public GameInstance CloneWith(string newId, string newName)
    {
        var now = DateTimeOffset.UtcNow;
        return new GameInstance
        {
            Id = newId,
            Name = newName,
            MinecraftVersion = MinecraftVersion,
            LoaderType = LoaderType,
            LoaderVersion = LoaderVersion,
            OfficialJavaMajorVersion = OfficialJavaMajorVersion,
            PreferredJavaPath = PreferredJavaPath,
            UseAutoMemory = UseAutoMemory,
            MinMemoryMb = MinMemoryMb,
            MaxMemoryMb = MaxMemoryMb,
            PerformanceMode = PerformanceMode,
            Notes = Notes,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            LastPlayedAtUtc = null
        };
    }
}

public sealed record CreateInstanceRequest(
    string Name,
    string MinecraftVersion,
    ModLoaderType LoaderType,
    string? LoaderVersion,
    bool UseAutoMemory,
    int MinMemoryMb,
    int MaxMemoryMb,
    PerformanceMode PerformanceMode,
    string? PreferredJavaPath = null,
    string Notes = "");

public sealed class InstanceBackupRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string InstanceId { get; set; } = string.Empty;
    public string InstanceName { get; set; } = string.Empty;
    public BackupScope Scope { get; set; } = BackupScope.FullInstance;
    public BackupTriggerType TriggerType { get; set; } = BackupTriggerType.Manual;
    public string ArchivePath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string Notes { get; set; } = string.Empty;
}

public sealed record ForbricSupportInfo(
    bool IsVerifiedOnline,
    string OfficialRepositoryUrl,
    string? LatestTag,
    IReadOnlyList<string> SupportedMinecraftVersions,
    int RequiredJavaMajor,
    bool IsExperimental,
    string SummaryText);
