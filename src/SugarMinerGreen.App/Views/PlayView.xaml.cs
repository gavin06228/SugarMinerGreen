using System.Windows;
using System.Windows.Controls;
using SugarMinerGreen.App.ViewModels;

namespace SugarMinerGreen.App.Views;

public partial class PlayView : UserControl
{
    public PlayView()
    {
        InitializeComponent();
    }

    private async void OnLittleSkinLoginClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PlayViewModel vm) return;

        var password = LittleSkinPasswordBox.Password;
        LittleSkinPasswordBox.Clear();
        await vm.SignInLittleSkinWithPasswordAsync(password);
    }
}
