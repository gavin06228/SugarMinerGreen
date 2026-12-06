using SugarMinerGreen.Core.Models;
using SugarMinerGreen.Infrastructure.Persistence;
using Xunit;

namespace SugarMinerGreen.Tests;

public sealed class SettingsPersistenceTests : IDisposable
{
    private readonly string _tempRoot;

    public SettingsPersistenceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "SugarMinerGreenTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task LoadAsync_ReturnsExpectedDefaults_WhenDatabaseIsNew()
    {
        var paths = new AppPaths(_tempRoot);
        var repo = new SqliteSettingsRepository(paths);

        var settings = await repo.LoadAsync();

        Assert.Equal(AppLanguage.TraditionalChinese, settings.Language);
        Assert.Equal(WallpaperType.BuiltIn, settings.WallpaperType);
        Assert.Equal(AppSettings.DefaultBuiltInWallpaperId, settings.BuiltInWallpaperId);
        Assert.Equal("Compatibility", settings.PerformanceMode);
        Assert.Equal(NavSection.Play, settings.LastVisitedSection);
        Assert.True(File.Exists(paths.DatabasePath));
    }

    [Fact]
    public async Task SaveAsync_AndLoadAsync_RoundTripAndClampValues()
    {
        var paths = new AppPaths(_tempRoot);
        var repo = new SqliteSettingsRepository(paths);

        var updated = new AppSettings
        {
            Language = AppLanguage.English,
            WallpaperType = WallpaperType.CustomImage,
            BuiltInWallpaperId = "creeper-circuit",
            CustomWallpaperPath = @"C:\wallpapers\test.png",
            WallpaperBlurRadius = 999.0,
            WallpaperBrightness = 0.01,
            LastVisitedSection = NavSection.Settings
        };

        await repo.SaveAsync(updated);
        var reloaded = await repo.LoadAsync();

        Assert.Equal(AppLanguage.English, reloaded.Language);
        Assert.Equal(WallpaperType.CustomImage, reloaded.WallpaperType);
        Assert.Equal("creeper-circuit", reloaded.BuiltInWallpaperId);
        Assert.Equal(@"C:\wallpapers\test.png", reloaded.CustomWallpaperPath);
        Assert.Equal(AppSettings.MaxBlurRadius, reloaded.WallpaperBlurRadius);
        Assert.Equal(AppSettings.MinBrightness, reloaded.WallpaperBrightness);
        Assert.Equal(NavSection.Settings, reloaded.LastVisitedSection);
    }

    [Fact]
    public async Task ResetAsync_RestoresDefaultLanguageAndVisualSettings()
    {
        var paths = new AppPaths(_tempRoot);
        var repo = new SqliteSettingsRepository(paths);

        await repo.SaveAsync(new AppSettings
        {
            Language = AppLanguage.SimplifiedChinese,
            WallpaperBlurRadius = 24,
            WallpaperBrightness = 1.15
        });

        var reset = await repo.ResetAsync();

        Assert.Equal(AppLanguage.TraditionalChinese, reset.Language);
        Assert.Equal(6.0, reset.WallpaperBlurRadius);
        Assert.Equal(0.78, reset.WallpaperBrightness);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup lock from SQLite pooled connections on Windows
        }
    }
}
