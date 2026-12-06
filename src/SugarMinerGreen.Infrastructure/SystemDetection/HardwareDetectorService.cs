using System.Management;
using System.Runtime.Versioning;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.SystemDetection;

/// <summary>
/// Detects Windows CPU, RAM, GPU, OS version, and storage media type (NVMe/SSD/HDD),
/// and provides safe RAM recommendations.
/// </summary>
public sealed class HardwareDetectorService : IHardwareDetectorService
{
    public Task<HardwareInfo> DetectAsync(string? targetPath = null, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var info = new HardwareInfo
            {
                LogicalProcessors = Environment.ProcessorCount,
                OsArchitecture = Environment.Is64BitOperatingSystem ? "x64" : "x86"
            };

            var rootDrive = ResolveDriveRoot(targetPath);
            info.DataDriveName = rootDrive;

            try
            {
                var driveInfo = new DriveInfo(rootDrive);
                if (driveInfo.IsReady)
                {
                    info.DataDriveFreeGb = Math.Round(driveInfo.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
                }
            }
            catch
            {
                // Ignore inaccessible drive info
            }

            if (OperatingSystem.IsWindows())
            {
                PopulateWindowsWmiInfo(info, rootDrive);
            }

            if (info.TotalMemoryMb <= 0)
            {
                var gcInfo = GC.GetGCMemoryInfo();
                info.TotalMemoryMb = Math.Max(4096, gcInfo.TotalAvailableMemoryBytes / (1024 * 1024));
                info.AvailableMemoryMb = info.TotalMemoryMb / 2;
            }

            if (info.PhysicalCores <= 0)
            {
                info.PhysicalCores = Math.Max(1, info.LogicalProcessors / 2);
            }

            return info;
        }, cancellationToken);
    }

    public MemoryRecommendation CalculateMemoryRecommendation(HardwareInfo hardware, ModLoaderType loaderType)
    {
        var totalMb = Math.Max(2048, hardware.TotalMemoryMb);

        // Always reserve at least 2048 MB for Windows when system has >= 6 GB, or 35% on smaller systems
        var safeCeiling = totalMb >= 6144
            ? (int)Math.Min(totalMb - 2048, (long)(totalMb * 0.75))
            : (int)(totalMb * 0.60);

        safeCeiling = RoundTo256(Math.Max(1024, safeCeiling));

        int baseTarget = loaderType == ModLoaderType.Vanilla
            ? (totalMb >= 16384 ? 4096 : totalMb >= 8192 ? 3072 : 2048)
            : (totalMb >= 16384 ? 6144 : totalMb >= 8192 ? 4096 : 2560);

        var recommendedMax = Math.Min(baseTarget, safeCeiling);
        var recommendedMin = Math.Min(1024, recommendedMax);

        return new MemoryRecommendation(recommendedMin, recommendedMax, safeCeiling);
    }

    public MemoryValidationResult ValidateManualMemory(int minMb, int maxMb, HardwareInfo hardware, JavaRuntimeInfo? selectedJava)
    {
        if (minMb > maxMb)
        {
            return new MemoryValidationResult(
                MemorySafetyLevel.Danger,
                "Memory_MinGreaterThanMax",
                "Minimum memory (Xms) cannot exceed maximum memory (Xmx).");
        }

        if (maxMb < 1024)
        {
            return new MemoryValidationResult(
                MemorySafetyLevel.Danger,
                "Memory_TooLow",
                "Allocating less than 1024 MB often causes OutOfMemory crashes in modern Minecraft.");
        }

        if (selectedJava is not null && !selectedJava.Is64Bit && maxMb > 1536)
        {
            return new MemoryValidationResult(
                MemorySafetyLevel.Danger,
                "Memory_32BitLimit",
                "32-bit Java cannot reliably allocate more than 1536 MB.");
        }

        var remainingForOs = hardware.TotalMemoryMb - maxMb;
        if (remainingForOs < 2048 || maxMb > hardware.TotalMemoryMb * 0.75)
        {
            return new MemoryValidationResult(
                MemorySafetyLevel.Danger,
                "Memory_TooHighForSystem",
                $"Allocating {maxMb} MB leaves only {Math.Max(0, remainingForOs)} MB for Windows and background apps, which may freeze the system.");
        }

        if (maxMb > hardware.AvailableMemoryMb && hardware.AvailableMemoryMb > 0)
        {
            return new MemoryValidationResult(
                MemorySafetyLevel.Caution,
                "Memory_AboveAvailable",
                $"Selected {maxMb} MB exceeds currently free RAM ({hardware.AvailableMemoryMb} MB); closing background apps before launch is advised.");
        }

        return new MemoryValidationResult(
            MemorySafetyLevel.Safe,
            "Memory_Safe",
            $"Memory allocation ({minMb}–{maxMb} MB) is within safe system limits.");
    }

    private static string ResolveDriveRoot(string? targetPath)
    {
        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            var root = Path.GetPathRoot(Path.GetFullPath(targetPath));
            if (!string.IsNullOrWhiteSpace(root))
            {
                return root;
            }
        }

        return Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
    }

    private static int RoundTo256(int mb) => Math.Max(512, (mb / 256) * 256);

    [SupportedOSPlatform("windows")]
    private static void PopulateWindowsWmiInfo(HardwareInfo info, string driveRoot)
    {
        try
        {
            using var cpuSearcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            foreach (var obj in cpuSearcher.Get())
            {
                info.CpuName = (obj["Name"]?.ToString() ?? "Unknown CPU").Trim();
                if (int.TryParse(obj["NumberOfCores"]?.ToString(), out var cores))
                {
                    info.PhysicalCores = cores;
                }

                if (int.TryParse(obj["NumberOfLogicalProcessors"]?.ToString(), out var logical))
                {
                    info.LogicalProcessors = logical;
                }

                break;
            }
        }
        catch
        {
            // Keep defaults on WMI failure
        }

        try
        {
            using var osSearcher = new ManagementObjectSearcher("SELECT Caption, Version, BuildNumber, OSArchitecture, TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem");
            foreach (var obj in osSearcher.Get())
            {
                var caption = obj["Caption"]?.ToString()?.Trim() ?? "Windows";
                var version = obj["Version"]?.ToString()?.Trim() ?? string.Empty;
                var build = obj["BuildNumber"]?.ToString()?.Trim() ?? string.Empty;
                info.WindowsVersion = string.IsNullOrWhiteSpace(build)
                    ? $"{caption} ({version})".Trim()
                    : $"{caption} ({version}, Build {build})";

                if (obj["OSArchitecture"]?.ToString() is string arch && !string.IsNullOrWhiteSpace(arch))
                {
                    info.OsArchitecture = arch.Trim();
                }

                if (long.TryParse(obj["TotalVisibleMemorySize"]?.ToString(), out var totalKb))
                {
                    info.TotalMemoryMb = totalKb / 1024;
                }

                if (long.TryParse(obj["FreePhysicalMemory"]?.ToString(), out var freeKb))
                {
                    info.AvailableMemoryMb = freeKb / 1024;
                }

                break;
            }
        }
        catch
        {
            // Keep defaults
        }

        try
        {
            var gpus = new List<string>();
            using var gpuSearcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            foreach (var obj in gpuSearcher.Get())
            {
                var name = obj["Name"]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    gpus.Add(name);
                }
            }

            info.GpuNames = gpus;
        }
        catch
        {
            info.GpuNames = [];
        }

        info.DataDriveType = DetectDiskMediaType(driveRoot);
    }

    [SupportedOSPlatform("windows")]
    private static DiskMediaType DetectDiskMediaType(string driveRoot)
    {
        var driveLetter = driveRoot.TrimEnd('\\', ':');
        if (driveLetter.Length != 1)
        {
            return DiskMediaType.Unknown;
        }

        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            scope.Connect();

            using var partSearcher = new ManagementObjectSearcher(
                scope,
                new ObjectQuery($"SELECT DiskNumber FROM MSFT_Partition WHERE DriveLetter = '{driveLetter}'"));

            uint? diskNumber = null;
            foreach (var part in partSearcher.Get())
            {
                if (uint.TryParse(part["DiskNumber"]?.ToString(), out var num))
                {
                    diskNumber = num;
                    break;
                }
            }

            if (diskNumber is null)
            {
                return DiskMediaType.Unknown;
            }

            using var physSearcher = new ManagementObjectSearcher(
                scope,
                new ObjectQuery($"SELECT DeviceId, MediaType, BusType FROM MSFT_PhysicalDisk WHERE DeviceId = '{diskNumber.Value}'"));

            foreach (var phys in physSearcher.Get())
            {
                var busType = Convert.ToInt32(phys["BusType"] ?? 0);
                var mediaType = Convert.ToInt32(phys["MediaType"] ?? 0);

                // MSFT_PhysicalDisk: BusType 17 = NVMe, MediaType 3 = HDD, MediaType 4 = SSD, MediaType 5 = SCM
                if (busType == 17)
                {
                    return DiskMediaType.Nvme;
                }

                return mediaType switch
                {
                    3 => DiskMediaType.Hdd,
                    4 => DiskMediaType.Ssd,
                    5 => DiskMediaType.Ssd,
                    _ => DiskMediaType.Unknown
                };
            }
        }
        catch
        {
            // Fallback to Unknown when Storage WMI is unavailable
        }

        return DiskMediaType.Unknown;
    }
}
