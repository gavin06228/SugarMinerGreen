using SugarMinerGreen.Core.Models;
using SugarMinerGreen.Infrastructure.Persistence;
using SugarMinerGreen.Infrastructure.Wallpapers;
using Xunit;

namespace SugarMinerGreen.Tests;

public sealed class LanguageAndWallpaperTests : IDisposable
{
    private readonly string _tempRoot;

    public LanguageAndWallpaperTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "SugarMinerGreenWpTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Theory]
    [InlineData("zh-TW", AppLanguage.TraditionalChinese)]
    [InlineData("zh-CN", AppLanguage.SimplifiedChinese)]
    [InlineData("en-US", AppLanguage.English)]
    [InlineData("unknown", AppLanguage.TraditionalChinese)]
    public void LanguageCatalog_ParsesCodesCorrectly(string code, AppLanguage expected)
    {
        Assert.Equal(expected, LanguageCatalog.FromCode(code));
    }

    [Fact]
    public void BuiltInWallpapers_ContainThreePresetsWithFallback()
    {
        var service = new WallpaperStorageService(new AppPaths(_tempRoot));
        var presets = service.GetBuiltInWallpapers();

        Assert.Equal(3, presets.Count);
        Assert.Equal("emerald-matrix", service.GetBuiltInWallpaperOrDefault("missing-id").Id);
    }

    [Fact]
    public async Task ImportCustomWallpaperAsync_CopiesValidImageAndRejectsInvalidFormat()
    {
        var paths = new AppPaths(_tempRoot);
        var service = new WallpaperStorageService(paths);

        var validPng = Path.Combine(_tempRoot, "sample.png");
        await File.WriteAllBytesAsync(validPng, [137, 80, 78, 71]);

        var copied = await service.ImportCustomWallpaperAsync(validPng);
        Assert.True(File.Exists(copied));
        Assert.StartsWith(paths.WallpapersDirectory, copied, StringComparison.OrdinalIgnoreCase);

        var invalidTxt = Path.Combine(_tempRoot, "notes.txt");
        await File.WriteAllTextAsync(invalidTxt, "not an image");
        await Assert.ThrowsAsync<NotSupportedException>(() => service.ImportCustomWallpaperAsync(invalidTxt));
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
            // Ignore temp cleanup errors
        }
    }
}
