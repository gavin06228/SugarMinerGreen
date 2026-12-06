namespace SugarMinerGreen.Core.Models;

public enum JavaDiscoverySource
{
    Path,
    JavaHome,
    Registry,
    CommonDirectory,
    OfficialLauncher,
    UserCustom
}

public enum CompatibilitySeverity
{
    Ok,
    Warning,
    Error
}

public sealed class JavaRuntimeInfo
{
    public string Id { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string JavaHome { get; set; } = string.Empty;
    public string VersionString { get; set; } = string.Empty;
    public int MajorVersion { get; set; }
    public string Vendor { get; set; } = "Unknown";
    public bool Is64Bit { get; set; }
    public JavaDiscoverySource Source { get; set; }
    public bool IsValid { get; set; }
    public string? ValidationError { get; set; }

    public string DisplayLabel =>
        IsValid
            ? $"Java {MajorVersion} ({VersionString}) • {Vendor} • {(Is64Bit ? "64-bit" : "32-bit")}"
            : $"Invalid Java ({ExecutablePath})";
}

public sealed record JavaRequirement(
    int RequiredMajorVersion,
    bool IsFromOfficialMetadata,
    string SourceDescription);

public sealed record JavaCompatibilityResult(
    bool IsCompatible,
    CompatibilitySeverity Severity,
    string MessageKey,
    string DetailText);
