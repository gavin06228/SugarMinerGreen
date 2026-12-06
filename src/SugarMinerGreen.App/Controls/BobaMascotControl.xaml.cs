using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.App.Controls;

/// <summary>
/// Interactive pearl milk tea mascot with distinct visuals and animations per state.
/// </summary>
public partial class BobaMascotControl : UserControl
{
    public static readonly DependencyProperty MascotStateProperty =
        DependencyProperty.Register(
            nameof(MascotState),
            typeof(MascotState),
            typeof(BobaMascotControl),
            new PropertyMetadata(MascotState.Idle, OnMascotStateChanged));

    public BobaMascotControl()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyVisualState(MascotState);
        Unloaded += (_, _) => StopAnimation();
    }

    public MascotState MascotState
    {
        get => (MascotState)GetValue(MascotStateProperty);
        set => SetValue(MascotStateProperty, value);
    }

    private static void OnMascotStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is BobaMascotControl control)
        {
            control.ApplyVisualState((MascotState)e.NewValue);
        }
    }

    private void StopAnimation()
    {
        MascotFloatTransform.BeginAnimation(TranslateTransform.YProperty, null);
        StrawBubble.BeginAnimation(Canvas.TopProperty, null);
        MascotFloatTransform.Y = 0;
        StrawBubble.Visibility = Visibility.Collapsed;
    }

    private void ApplyVisualState(MascotState state)
    {
        StopAnimation();

        FaceIdle.Visibility = Visibility.Collapsed;
        FaceDownloading.Visibility = Visibility.Collapsed;
        FaceLaunching.Visibility = Visibility.Collapsed;
        FaceCrashed.Visibility = Visibility.Collapsed;

        switch (state)
        {
            case MascotState.Idle:
                FaceIdle.Visibility = Visibility.Visible;
                AuraRing.Fill = new SolidColorBrush(Color.FromArgb(0x22, 0x22, 0xE5, 0x84));
                AuraRing.Stroke = new SolidColorBrush(Color.FromArgb(0x88, 0x22, 0xE5, 0x84));
                TeaLiquid.Fill = new SolidColorBrush(Color.FromArgb(0xCC, 0x26, 0x8F, 0x5A));
                StartFloatAnimation(amplitude: 3.5, durationMs: 1400);
                break;

            case MascotState.Downloading:
                FaceDownloading.Visibility = Visibility.Visible;
                StrawBubble.Visibility = Visibility.Visible;
                AuraRing.Fill = new SolidColorBrush(Color.FromArgb(0x35, 0x22, 0xE5, 0x84));
                AuraRing.Stroke = new SolidColorBrush(Color.FromArgb(0xCC, 0x6B, 0xFF, 0xB4));
                TeaLiquid.Fill = new SolidColorBrush(Color.FromArgb(0xDD, 0x1D, 0xA8, 0x66));
                StartDownloadingAnimation();
                break;

            case MascotState.Launching:
                FaceLaunching.Visibility = Visibility.Visible;
                AuraRing.Fill = new SolidColorBrush(Color.FromArgb(0x45, 0x6B, 0xFF, 0xB4));
                AuraRing.Stroke = new SolidColorBrush(Color.FromArgb(0xFF, 0x6B, 0xFF, 0xB4));
                TeaLiquid.Fill = new SolidColorBrush(Color.FromArgb(0xEE, 0x22, 0xC5, 0x5E));
                StartFloatAnimation(amplitude: 6.0, durationMs: 650);
                break;

            case MascotState.Crashed:
                FaceCrashed.Visibility = Visibility.Visible;
                AuraRing.Fill = new SolidColorBrush(Color.FromArgb(0x38, 0xEF, 0x44, 0x44));
                AuraRing.Stroke = new SolidColorBrush(Color.FromArgb(0xDD, 0xF5, 0x9E, 0x0B));
                TeaLiquid.Fill = new SolidColorBrush(Color.FromArgb(0xCC, 0x99, 0x3D, 0x2A));
                StartFloatAnimation(amplitude: 1.8, durationMs: 420);
                break;
        }
    }

    private void StartFloatAnimation(double amplitude, int durationMs)
    {
        var floatAnim = new DoubleAnimation
        {
            From = -amplitude,
            To = amplitude,
            Duration = TimeSpan.FromMilliseconds(durationMs),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        MascotFloatTransform.BeginAnimation(TranslateTransform.YProperty, floatAnim);
    }

    private void StartDownloadingAnimation()
    {
        StartFloatAnimation(amplitude: 2.5, durationMs: 900);

        var bubbleRise = new DoubleAnimation
        {
            From = 26,
            To = 6,
            Duration = TimeSpan.FromMilliseconds(750),
            RepeatBehavior = RepeatBehavior.Forever
        };
        StrawBubble.BeginAnimation(Canvas.TopProperty, bubbleRise);
    }
}
