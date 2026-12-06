using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Core.Interfaces;

/// <summary>
/// Resolves application data directories for persistence, wallpapers, instances, and backups.
/// </summary>
public interface IAppPaths
{
    string DataDirectory { get; }
    string DatabasePath { get; }
    string WallpapersDirectory { get; }
    string InstancesDirectory { get; }
    string BackupsDirectory { get; }
    string SharedDirectory { get; }
}

/// <summary>
/// Persists and retrieves launcher settings.
/// </summary>
public interface ISettingsRepository
{
    string DatabasePath { get; }
    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
    Task<AppSettings> ResetAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Manages built-in wallpapers and user-imported local wallpaper files.
/// </summary>
public interface IWallpaperStorageService
{
    IReadOnlyList<BuiltInWallpaper> GetBuiltInWallpapers();
    BuiltInWallpaper GetBuiltInWallpaperOrDefault(string? id);
    Task<string> ImportCustomWallpaperAsync(string sourceFilePath, CancellationToken cancellationToken = default);
}
