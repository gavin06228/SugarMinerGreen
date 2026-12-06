using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace SugarMinerGreen.App.Controls;

/// <summary>
/// Displays the 2.5-second brand fade-in/fade-out intro overlay.
/// </summary>
public partial class SplashOverlay : UserControl
{
    private CancellationTokenSource? _playCts;

    public SplashOverlay()
    {
        InitializeComponent();
    }

    public async Task PlayAsync()
    {
        _playCts?.Cancel();
        _playCts?.Dispose();
        _playCts = new CancellationTokenSource();
        var token = _playCts.Token;

        Visibility = Visibility.Visible;
        Opacity = 0;
        ProgressFill.Width = 0;

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(550))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, fadeIn);

        var progressAnim = new DoubleAnimation(0, 320, TimeSpan.FromMilliseconds(2100))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };
        ProgressFill.BeginAnimation(WidthProperty, progressAnim);

        try
        {
            await Task.Delay(2150, token);
            await FadeOutAndHideAsync();
        }
        catch (TaskCanceledException)
        {
            // Skipped or restarted cleanly
        }
    }

    private async Task FadeOutAndHideAsync()
    {
        var tcs = new TaskCompletionSource();
        var fadeOut = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(400))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) =>
        {
            Visibility = Visibility.Collapsed;
            tcs.TrySetResult();
        };
        BeginAnimation(OpacityProperty, fadeOut);
        await tcs.Task;
    }

    private async void OnSkipClick(object sender, RoutedEventArgs e)
    {
        _playCts?.Cancel();
        await FadeOutAndHideAsync();
    }
}
