namespace SugarMinerGreen.Core.Models;

public enum PlatformSource
{
    Modrinth,
    CurseForge,
    Local
}

public enum ContentCategory
{
    Mods,
    Shaders,
    Datapacks,
    Modpacks
}

public sealed record ModSearchResult(
    PlatformSource Platform,
    string ProjectId,
    string Slug,
    string Title,
    string Author,
    string Description,
    string? IconUrl,
    long Downloads,
    string LicenseName,
    string ProjectUrl);

public sealed record ModDependencyRef(string ProjectId, string DependencyType);

public sealed record ModVersionInfo(
    PlatformSource Platform,
    string ProjectId,
    string VersionId,
    string VersionNumber,
    IReadOnlyList<string> GameVersions,
    IReadOnlyList<string> Loaders,
    string FileName,
    string DownloadUrl,
    string? Sha1,
    long SizeBytes,
    DateTimeOffset DatePublished,
    IReadOnlyList<ModDependencyRef> Dependencies);

public sealed class InstalledContentItem
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? ModId { get; set; }
    public string? Version { get; set; }
    public ContentCategory Category { get; set; }
    public bool IsEnabled { get; set; }
    public string? Sha1 { get; set; }
    public IReadOnlyList<string> DeclaredLoaders { get; set; } = [];
    public IReadOnlyList<string> DeclaredMinecraftVersions { get; set; } = [];
    public string? UpdateAvailableVersion { get; set; }
    public string? UpdateDownloadUrl { get; set; }
    public string? UpdateSha1 { get; set; }
}

public enum DownloadTaskStatus
{
    Queued,
    Downloading,
    Paused,
    Completed,
    Failed,
    Cancelled
}

public sealed class DownloadQueueItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string DestinationPath { get; set; } = string.Empty;
    public string? ExpectedSha1 { get; set; }
    public ContentCategory Category { get; set; } = ContentCategory.Mods;
    public string? InstanceId { get; set; }
    public PlatformSource Platform { get; set; } = PlatformSource.Modrinth;
    public string AttributionText { get; set; } = string.Empty;
    public DownloadTaskStatus Status { get; set; } = DownloadTaskStatus.Queued;
    public long BytesReceived { get; set; }
    public long TotalBytes { get; set; }
    public double SpeedBytesPerSecond { get; set; }
    public double ProgressPercent { get; set; }
    public string? ErrorMessage { get; set; }
}
