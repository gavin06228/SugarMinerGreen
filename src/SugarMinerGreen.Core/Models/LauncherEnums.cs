namespace SugarMinerGreen.Core.Models;

/// <summary>
/// Visual state of the pearl milk tea mascot.
/// </summary>
public enum MascotState
{
    Idle,
    Downloading,
    Launching,
    Crashed
}

/// <summary>
/// Primary navigation sections in the launcher sidebar.
/// </summary>
public enum NavSection
{
    Play,
    Instances,
    News,
    Mods,
    Settings
}

/// <summary>
/// Wallpaper source type.
/// </summary>
public enum WallpaperType
{
    BuiltIn,
    CustomImage
}

/// <summary>
/// Metadata for a built-in Minecraft green themed wallpaper.
/// </summary>
public sealed record BuiltInWallpaper(
    string Id,
    string NameKey,
    string DescriptionKey,
    string PrimaryHex,
    string SecondaryHex,
    string AccentHex,
    string GridHex);
