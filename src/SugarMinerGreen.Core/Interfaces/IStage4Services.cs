using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Core.Interfaces;

public interface IMojangManifestService
{
    Task<IReadOnlyList<MinecraftVersionSummary>> GetVersionsAsync(
        bool includeSnapshots = false,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default);

    Task<string> EnsureVersionJsonAsync(string versionId, CancellationToken cancellationToken = default);
}

public interface IModLoaderInstallerService
{
    Task<string> EnsureLoaderInstalledAsync(
        GameInstance instance,
        string javaExecutablePath,
        IProgress<LaunchProgressReport>? progress = null,
        CancellationToken cancellationToken = default);
}

public interface ICrashAnalyzerService
{
    CrashDiagnosisReport Analyze(int exitCode, IReadOnlyList<string> recentLogLines, string instanceDirectory);
}

public interface IGameLauncherService
{
    event EventHandler<string>? LogLineReceived;
    event EventHandler<MascotState>? MascotStateChanged;

    bool IsGameRunning { get; }

    Task<LaunchResult> LaunchInstanceAsync(
        GameInstance instance,
        LaunchAccount account,
        IProgress<LaunchProgressReport>? progress = null,
        CancellationToken cancellationToken = default);

    void StopRunningGame();
}
