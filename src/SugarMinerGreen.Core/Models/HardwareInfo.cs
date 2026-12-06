namespace SugarMinerGreen.Core.Models;

public enum DiskMediaType
{
    Unknown,
    Hdd,
    Ssd,
    Nvme
}

public sealed class HardwareInfo
{
    public string CpuName { get; set; } = "Unknown CPU";
    public int PhysicalCores { get; set; }
    public int LogicalProcessors { get; set; }
    public long TotalMemoryMb { get; set; }
    public long AvailableMemoryMb { get; set; }
    public IReadOnlyList<string> GpuNames { get; set; } = [];
    public string WindowsVersion { get; set; } = Environment.OSVersion.VersionString;
    public string OsArchitecture { get; set; } = Environment.Is64BitOperatingSystem ? "x64" : "x86";
    public string DataDriveName { get; set; } = "C:\\";
    public DiskMediaType DataDriveType { get; set; } = DiskMediaType.Unknown;
    public double DataDriveFreeGb { get; set; }
}

public enum MemorySafetyLevel
{
    Safe,
    Caution,
    Danger
}

public sealed record MemoryRecommendation(
    int RecommendedMinMb,
    int RecommendedMaxMb,
    int SafeCeilingMb);

public sealed record MemoryValidationResult(
    MemorySafetyLevel Level,
    string MessageKey,
    string DetailText);
