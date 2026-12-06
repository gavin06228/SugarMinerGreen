using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Wallpapers;

/// <summary>
/// Provides built-in Minecraft green themed wallpapers and safely imports user local images.
/// </summary>
public sealed class WallpaperStorageService : IWallpaperStorageService
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp"
    };

    private static readonly IReadOnlyList<BuiltInWallpaper> Presets =
    [
        new(
            Id: "emerald-matrix",
            NameKey: "Wallpaper_EmeraldMatrix_Name",
            DescriptionKey: "Wallpaper_EmeraldMatrix_Desc",
            PrimaryHex: "#06150E",
            SecondaryHex: "#0D2B1D",
            AccentHex: "#22E584",
            GridHex: "#184A33"),
        new(
            Id: "deep-forest-pixel",
            NameKey: "Wallpaper_DeepForest_Name",
            DescriptionKey: "Wallpaper_DeepForest_Desc",
            PrimaryHex: "#081410",
            SecondaryHex: "#113325",
            AccentHex: "#4ADE80",
            GridHex: "#1E523A"),
        new(
            Id: "creeper-circuit",
            NameKey: "Wallpaper_CreeperCircuit_Name",
            DescriptionKey: "Wallpaper_CreeperCircuit_Desc",
            PrimaryHex: "#04120B",
            SecondaryHex: "#092416",
            AccentHex: "#00FF9D",
            GridHex: "#135D3B")
    ];

    private readonly IAppPaths _paths;

    public WallpaperStorageService(IAppPaths paths)
    {
        _paths = paths;
    }

    public IReadOnlyList<BuiltInWallpaper> GetBuiltInWallpapers() => Presets;

    public BuiltInWallpaper GetBuiltInWallpaperOrDefault(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            var match = Presets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return Presets[0];
    }

    public async Task<string> ImportCustomWallpaperAsync(string sourceFilePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException("Selected wallpaper file does not exist.", sourceFilePath);
        }

        var extension = Path.GetExtension(sourceFilePath);
        if (!AllowedExtensions.Contains(extension))
        {
            throw new NotSupportedException($"Unsupported wallpaper format: {extension}");
        }

        Directory.CreateDirectory(_paths.WallpapersDirectory);

        var fileName = $"custom-{DateTime.UtcNow:yyyyMMddHHmmssfff}{extension.ToLowerInvariant()}";
        var destinationPath = Path.Combine(_paths.WallpapersDirectory, fileName);

        await using var source = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(target, cancellationToken);

        return destinationPath;
    }
}
