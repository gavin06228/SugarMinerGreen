using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using Microsoft.Win32;

namespace SugarMinerGreen.Installer;

public partial class MainWindow : Window
{
    private const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SugarMinerGreen";
    private const string ResourceName = "SugarMinerGreen.Installer.app.zip";
    private readonly bool _isUninstall;
    private bool _finished;

    public MainWindow(bool isUninstall)
    {
        InitializeComponent();
        _isUninstall = isUninstall;

        var defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "SugarMinerGreen");
        InstallPathBox.Text = defaultDir;

        if (_isUninstall)
        {
            TitleText.Text = "解除安裝 SugarMiner Green";
            SubtitleText.Text = "將移除啟動器程式與捷徑（您的遊戲實例與世界存檔位於 %LocalAppData%\\SugarMinerGreen，將會保留）。";
            InstallPathBox.IsEnabled = false;
            DesktopShortcutCheck.Visibility = Visibility.Collapsed;
            StartMenuCheck.Visibility = Visibility.Collapsed;
            LaunchAfterCheck.Visibility = Visibility.Collapsed;
            ActionBtn.Content = "確認解除安裝";
            StatusText.Text = "點擊「確認解除安裝」以移除程式。";
        }
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "選擇 SugarMiner Green 安裝位置" };
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            InstallPathBox.Text = Path.Combine(dialog.FolderName, "SugarMinerGreen");
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            Close();
            return;
        }

        ActionBtn.IsEnabled = false;
        CancelBtn.IsEnabled = false;

        try
        {
            if (_isUninstall)
            {
                await RunUninstallAsync();
            }
            else
            {
                await RunInstallAsync();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"發生錯誤：{ex.Message}";
            ActionBtn.IsEnabled = true;
            CancelBtn.IsEnabled = true;
        }
    }

    private async Task RunInstallAsync()
    {
        var installDir = InstallPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(installDir))
        {
            throw new InvalidOperationException("請輸入有效的安裝資料夾路徑。");
        }

        StatusText.Text = "正在解壓縮 SugarMiner Green……";
        ProgressBar.Value = 20;

        await Task.Run(() =>
        {
            Directory.CreateDirectory(installDir);
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException("找不到內嵌安裝封裝 (app.zip)。");
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            archive.ExtractToDirectory(installDir, overwriteFiles: true);

            // Copy this setup executable as uninstaller inside installDir
            var currentExe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(currentExe) && File.Exists(currentExe))
            {
                File.Copy(currentExe, Path.Combine(installDir, "SugarMinerGreen-Uninstall.exe"), overwrite: true);
            }
        });

        ProgressBar.Value = 70;
        StatusText.Text = "正在建立捷徑與 Windows 解除安裝登錄項目……";

        var mainExe = Path.Combine(installDir, "SugarMinerGreen.exe");
        var uninstallerExe = Path.Combine(installDir, "SugarMinerGreen-Uninstall.exe");

        if (DesktopShortcutCheck.IsChecked == true)
        {
            var desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SugarMiner Green.lnk");
            CreateShortcut(desktopLnk, mainExe, installDir);
        }

        if (StartMenuCheck.IsChecked == true)
        {
            var startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "SugarMiner Green");
            Directory.CreateDirectory(startMenuDir);
            CreateShortcut(Path.Combine(startMenuDir, "SugarMiner Green.lnk"), mainExe, installDir);
            CreateShortcut(Path.Combine(startMenuDir, "Uninstall SugarMiner Green.lnk"), uninstallerExe, installDir, "--uninstall");
        }

        RegisterUninstallEntry(installDir, mainExe, uninstallerExe);

        ProgressBar.Value = 100;
        StatusText.Text = $"安裝完成！位置：{installDir}";
        _finished = true;
        ActionBtn.Content = "完成";
        ActionBtn.IsEnabled = true;
        CancelBtn.IsEnabled = true;

        if (LaunchAfterCheck.IsChecked == true && File.Exists(mainExe))
        {
            Process.Start(new ProcessStartInfo { FileName = mainExe, WorkingDirectory = installDir, UseShellExecute = true });
            Close();
        }
    }

    private async Task RunUninstallAsync()
    {
        StatusText.Text = "正在移除捷徑與程式檔案……";
        ProgressBar.Value = 40;

        string? installDir = null;
        using (var key = Registry.CurrentUser.OpenSubKey(UninstallRegPath))
        {
            installDir = key?.GetValue("InstallLocation") as string;
        }

        var desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SugarMiner Green.lnk");
        if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

        var startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "SugarMiner Green");
        if (Directory.Exists(startMenuDir)) Directory.Delete(startMenuDir, recursive: true);

        Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false);

        if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
        {
            await Task.Run(() =>
            {
                foreach (var file in Directory.GetFiles(installDir))
                {
                    if (Path.GetFileName(file).Equals("SugarMinerGreen-Uninstall.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    try { File.Delete(file); } catch { }
                }
            });

            // Schedule self-cleanup of install folder after process exits
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{installDir}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }

        ProgressBar.Value = 100;
        StatusText.Text = "已解除安裝 SugarMiner Green。遊戲實例與存檔已保留於 %LocalAppData%\\SugarMinerGreen。";
        _finished = true;
        ActionBtn.Content = "完成";
        ActionBtn.IsEnabled = true;
    }

    private static void RegisterUninstallEntry(string installDir, string mainExe, string uninstallerExe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallRegPath);
        key.SetValue("DisplayName", "SugarMiner Green");
        key.SetValue("DisplayVersion", "1.0.0");
        key.SetValue("Publisher", "SugarMiner");
        key.SetValue("InstallLocation", installDir);
        key.SetValue("DisplayIcon", mainExe);
        key.SetValue("UninstallString", $"\"{uninstallerExe}\" --uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDir, string? arguments = null)
    {
        var argsPart = string.IsNullOrWhiteSpace(arguments) ? string.Empty : $"$s.Arguments = '{arguments}';";
        var script = $"$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut('{shortcutPath.Replace("'", "''")}'); $s.TargetPath = '{targetPath.Replace("'", "''")}'; $s.WorkingDirectory = '{workingDir.Replace("'", "''")}'; $s.IconLocation = '{targetPath.Replace("'", "''")},0'; {argsPart} $s.Save()";
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));

        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}",
            CreateNoWindow = true,
            UseShellExecute = false
        });
        proc?.WaitForExit(5000);
    }
}
