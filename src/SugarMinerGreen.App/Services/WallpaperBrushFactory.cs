using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.App.Services;

/// <summary>
/// Builds WPF brushes for built-in Minecraft pixel-tech wallpapers and local image files.
/// </summary>
public static class WallpaperBrushFactory
{
    public static Brush CreateBuiltInBrush(BuiltInWallpaper preset)
    {
        var primary = (Color)ColorConverter.ConvertFromString(preset.PrimaryHex);
        var secondary = (Color)ColorConverter.ConvertFromString(preset.SecondaryHex);
        var accent = (Color)ColorConverter.ConvertFromString(preset.AccentHex);
        var grid = (Color)ColorConverter.ConvertFromString(preset.GridHex);

        var gradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            [
                new GradientStop(primary, 0.0),
                new GradientStop(secondary, 0.55),
                new GradientStop(primary, 1.0)
            ]
        };

        var rootGroup = new DrawingGroup();
        rootGroup.Children.Add(new GeometryDrawing(gradient, null, new RectangleGeometry(new Rect(0, 0, 640, 360))));

        // Pixel grid tile overlay for Minecraft tech feel
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(85, grid.R, grid.G, grid.B)), 1);
        for (double x = 0; x <= 640; x += 32)
        {
            rootGroup.Children.Add(new GeometryDrawing(null, gridPen, new LineGeometry(new Point(x, 0), new Point(x, 360))));
        }

        for (double y = 0; y <= 360; y += 32)
        {
            rootGroup.Children.Add(new GeometryDrawing(null, gridPen, new LineGeometry(new Point(0, y), new Point(640, y))));
        }

        // Pixel blocks & accent highlights
        var softAccent = new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B));
        var brightAccent = new SolidColorBrush(Color.FromArgb(90, accent.R, accent.G, accent.B));

        Rect[] softBlocks =
        [
            new(64, 64, 32, 32), new(96, 64, 32, 32), new(96, 96, 32, 32),
            new(480, 224, 32, 32), new(512, 224, 32, 32), new(512, 192, 32, 32),
            new(256, 128, 32, 32), new(288, 160, 32, 32)
        ];

        foreach (var block in softBlocks)
        {
            rootGroup.Children.Add(new GeometryDrawing(softAccent, null, new RectangleGeometry(block)));
        }

        Rect[] brightBlocks =
        [
            new(128, 96, 16, 16), new(464, 96, 16, 16), new(544, 256, 16, 16), new(192, 256, 16, 16)
        ];

        foreach (var block in brightBlocks)
        {
            rootGroup.Children.Add(new GeometryDrawing(brightAccent, null, new RectangleGeometry(block)));
        }

        var brush = new DrawingBrush(rootGroup)
        {
            Stretch = Stretch.UniformToFill
        };
        brush.Freeze();
        return brush;
    }

    public static Brush? TryCreateCustomImageBrush(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(filePath, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();

            var brush = new ImageBrush(bitmap)
            {
                Stretch = Stretch.UniformToFill,
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center
            };
            brush.Freeze();
            return brush;
        }
        catch
        {
            return null;
        }
    }
}
