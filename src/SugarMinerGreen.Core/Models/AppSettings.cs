namespace SugarMinerGreen.Core.Models;

/// <summary>
/// Persisted launcher preferences and visual configuration.
/// </summary>
public sealed class AppSettings
{
    public const double MinBlurRadius = 0.0;
    public const double MaxBlurRadius = 40.0;
    public const double MinBrightness = 0.25;
    public const double MaxBrightness = 1.20;
    public const string DefaultBuiltInWallpaperId = "emerald-matrix";

    public AppLanguage Language { get; set; } = AppLanguage.TraditionalChinese;

    public WallpaperType WallpaperType { get; set; } = WallpaperType.BuiltIn;

    public string BuiltInWallpaperId { get; set; } = DefaultBuiltInWallpaperId;

    public string? CustomWallpaperPath { get; set; }

    public double WallpaperBlurRadius { get; set; } = 6.0;

    public double WallpaperBrightness { get; set; } = 0.78;

    /// <summary>
    /// Defaults to Compatibility mode as required by launcher hardware specification.
    /// </summary>
    public string PerformanceMode { get; set; } = "Compatibility";

    public NavSection LastVisitedSection { get; set; } = NavSection.Play;

    // Stage 5: Auth, API keys, Backup Policy, Notifications & Updates
    public string? MicrosoftClientId { get; set; }

    public string? ProtectedCurseForgeApiKey { get; set; }

    public string? UpdateManifestUrl { get; set; }

    public bool DoNotDisturb { get; set; }

    public BackupPolicySettings BackupPolicy { get; set; } = new();

    public AppSettings CloneNormalized()
    {
        return new AppSettings
        {
            Language = Enum.IsDefined(Language) ? Language : AppLanguage.TraditionalChinese,
            WallpaperType = Enum.IsDefined(WallpaperType) ? WallpaperType : WallpaperType.BuiltIn,
            BuiltInWallpaperId = string.IsNullOrWhiteSpace(BuiltInWallpaperId)
                ? DefaultBuiltInWallpaperId
                : BuiltInWallpaperId.Trim(),
            CustomWallpaperPath = string.IsNullOrWhiteSpace(CustomWallpaperPath)
                ? null
                : CustomWallpaperPath.Trim(),
            WallpaperBlurRadius = Math.Clamp(WallpaperBlurRadius, MinBlurRadius, MaxBlurRadius),
            WallpaperBrightness = Math.Clamp(WallpaperBrightness, MinBrightness, MaxBrightness),
            PerformanceMode = string.IsNullOrWhiteSpace(PerformanceMode)
                ? "Compatibility"
                : PerformanceMode.Trim(),
            LastVisitedSection = Enum.IsDefined(LastVisitedSection) ? LastVisitedSection : NavSection.Play,
            MicrosoftClientId = string.IsNullOrWhiteSpace(MicrosoftClientId) ? null : MicrosoftClientId.Trim(),
            ProtectedCurseForgeApiKey = string.IsNullOrWhiteSpace(ProtectedCurseForgeApiKey) ? null : ProtectedCurseForgeApiKey.Trim(),
            UpdateManifestUrl = string.IsNullOrWhiteSpace(UpdateManifestUrl) ? null : UpdateManifestUrl.Trim(),
            DoNotDisturb = DoNotDisturb,
            BackupPolicy = new BackupPolicySettings
            {
                PreLaunchBackup = BackupPolicy?.PreLaunchBackup ?? false,
                PreModEditBackup = BackupPolicy?.PreModEditBackup ?? true,
                PreUpdateBackup = BackupPolicy?.PreUpdateBackup ?? true,
                AutoBackupIntervalMinutes = Math.Clamp(BackupPolicy?.AutoBackupIntervalMinutes ?? 0, 0, 1440),
                MaxRetentionCount = Math.Clamp(BackupPolicy?.MaxRetentionCount ?? 5, 1, 50),
                DefaultAutoScope = BackupPolicy is not null && Enum.IsDefined(BackupPolicy.DefaultAutoScope)
                    ? BackupPolicy.DefaultAutoScope
                    : BackupScope.WorldOnly
            }
        };
    }
}
