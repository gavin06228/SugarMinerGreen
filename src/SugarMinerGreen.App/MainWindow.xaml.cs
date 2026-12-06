using System.Windows;
using SugarMinerGreen.App.ViewModels;

namespace SugarMinerGreen.App;

/// <summary>
/// Shell window binding to MainWindowViewModel; business logic stays out of code-behind.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private bool _splashPlayed;

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;

        _viewModel.ReplaySplashRequested += async (_, _) => await Splash.PlayAsync();
        Loaded += OnLoadedAsync;
    }

    private async void OnLoadedAsync(object sender, RoutedEventArgs e)
    {
        if (_splashPlayed)
        {
            return;
        }

        _splashPlayed = true;
        await Splash.PlayAsync();
    }
}
