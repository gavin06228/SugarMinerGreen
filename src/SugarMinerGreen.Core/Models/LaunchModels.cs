using System.Security.Cryptography;
using System.Text;

namespace SugarMinerGreen.Core.Models;

public sealed record MinecraftVersionSummary(
    string Id,
    string Type,
    string Url,
    DateTimeOffset ReleaseTime,
    string Sha1);

public sealed class LaunchAccount
{
    public string Username { get; set; } = "SugarPlayer";
    public string Uuid { get; set; } = CreateOfflineUuid("SugarPlayer");
    public string AccessToken { get; set; } = "0";
    public string UserType { get; set; } = "legacy";
    public bool IsOfflineTest { get; set; } = true;
    public string? AuthlibInjectorJarPath { get; set; }
    public string? YggdrasilApiRoot { get; set; }

    public static LaunchAccount CreateOfflineTest(string username)
    {
        var clean = string.IsNullOrWhiteSpace(username) ? "SugarPlayer" : username.Trim();
        return new LaunchAccount
        {
            Username = clean,
            Uuid = CreateOfflineUuid(clean),
            AccessToken = "0",
            UserType = "legacy",
            IsOfflineTest = true
        };
    }

    public static string CreateOfflineUuid(string username)
    {
        // Standard Minecraft OfflinePlayer UUID v3 (MD5 of "OfflinePlayer:<name>")
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes($"OfflinePlayer:{username}"));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x30);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

        // Format big-endian hex string without dashes (32 chars)
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}

public sealed record LaunchProgressReport(
    string Phase,
    string Message,
    int CompletedItems,
    int TotalItems,
    double Percentage);

public sealed record CrashDiagnosisReport(
    int ExitCode,
    string SummaryTitle,
    string DiagnosisDetails,
    string SuggestedAction,
    string? CrashReportPath,
    IReadOnlyList<string> LogTail);

public sealed record LaunchResult(
    bool Success,
    int ExitCode,
    CrashDiagnosisReport? CrashDiagnosis);
