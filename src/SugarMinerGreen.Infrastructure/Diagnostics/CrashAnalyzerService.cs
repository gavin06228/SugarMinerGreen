using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Diagnostics;

/// <summary>
/// Inspects exit codes, recent stdout/stderr logs, and Minecraft crash-reports to offer actionable diagnosis.
/// </summary>
public sealed class CrashAnalyzerService : ICrashAnalyzerService
{
    public CrashDiagnosisReport Analyze(int exitCode, IReadOnlyList<string> recentLogLines, string instanceDirectory)
    {
        var joined = string.Join("\n", recentLogLines);
        var latestCrashFile = FindLatestCrashReport(instanceDirectory);
        var tail = recentLogLines.TakeLast(25).ToList();

        if (joined.Contains("UnsupportedClassVersionError", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("class file version", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosisReport(
                exitCode,
                "Java Version Mismatch (UnsupportedClassVersionError)",
                "Minecraft or a mod requires a newer Java version than the one used to launch.",
                "Select a newer Java runtime (e.g., Java 21+) in Instance Settings or install Adoptium Temurin 21.",
                latestCrashFile,
                tail);
        }

        if (joined.Contains("java.lang.OutOfMemoryError", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("Not enough memory", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosisReport(
                exitCode,
                "Out of Memory (OutOfMemoryError)",
                "The JVM ran out of allocated heap memory (-Xmx).",
                "Increase Max Memory (Xmx) in Instance Settings within your safe system RAM limit.",
                latestCrashFile,
                tail);
        }

        if (joined.Contains("MixinApplyError", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("MixinTransformerError", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosisReport(
                exitCode,
                "Mod Mixin Conflict",
                "A mod failed during Mixin bytecode injection, usually due to incompatible mod versions or conflicting mods.",
                "Check the crash report or recent logs for the mod ID named near MixinApplyError and update or disable conflicting mods.",
                latestCrashFile,
                tail);
        }

        if (joined.Contains("ModResolutionException", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("Missing or unsupported mandatory dependencies", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("Requires mod", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosisReport(
                exitCode,
                "Missing Mod Dependency / Loader Mismatch",
                "One or more mods require a missing dependency mod (such as Fabric API) or target a different Minecraft/loader version.",
                "Install the required dependency mod or verify all JARs in mods/ match this instance's Minecraft version.",
                latestCrashFile,
                tail);
        }

        if (joined.Contains("UnsatisfiedLinkError", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("lwjgl.dll", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosisReport(
                exitCode,
                "Native Library Load Failure (UnsatisfiedLinkError)",
                "Minecraft could not load a required native DLL (such as lwjgl.dll), often due to missing natives/java directory or wrong CPU architecture.",
                "Ensure natives directory exists for the matching architecture (x64) and retry launch so libraries/natives are re-verified.",
                latestCrashFile,
                tail);
        }

        if (joined.Contains("GLFW error", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("Pixel format not accelerated", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("OpenGL", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosisReport(
                exitCode,
                "Graphics / OpenGL Initialization Failure",
                "LWJGL/GLFW failed to create an OpenGL context.",
                "Update your GPU drivers or ensure you are not running over a headless Remote Desktop session without GPU acceleration.",
                latestCrashFile,
                tail);
        }

        if (joined.Contains("Could not find or load main class", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosisReport(
                exitCode,
                "Missing Main Class / Incomplete Libraries",
                "Java could not locate the Minecraft or loader main class.",
                "Re-run launch to re-verify libraries and loader files in the shared directory.",
                latestCrashFile,
                tail);
        }

        return new CrashDiagnosisReport(
            exitCode,
            $"Game Exited Unexpectedly (Exit Code {exitCode})",
            "Minecraft terminated with a non-zero exit code. Check the log tail or crash report file for details.",
            "Review the crash report and recent logs; if mods are installed, test with mods temporarily disabled.",
            latestCrashFile,
            tail);
    }

    private static string? FindLatestCrashReport(string instanceDirectory)
    {
        var crashDir = Path.Combine(instanceDirectory, "crash-reports");
        if (!Directory.Exists(crashDir))
        {
            return null;
        }

        try
        {
            return Directory.EnumerateFiles(crashDir, "*.txt")
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName;
        }
        catch
        {
            return null;
        }
    }
}
