using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SugarMinerGreen.App.Services;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.App.ViewModels;

public sealed partial class PlayViewModel : ObservableObject
{
    private readonly ILocalizationService _localizationService;
    private readonly IAppPaths _paths;
    private readonly IInstanceService _instanceService;
    private readonly IJavaDetectorService _javaDetector;
    private readonly IHardwareDetectorService _hardwareDetector;
    private readonly IGameLauncherService _gameLauncher;
    private readonly IAuthService _authService;
    private readonly ISettingsRepository _settingsRepository;

    private readonly StringBuilder _logBuilder = new();
    private IReadOnlyList<JavaRuntimeInfo> _javas = [];
    private HardwareInfo _hardware = new();
    private CancellationTokenSource? _launchCts;
    private CancellationTokenSource? _msAuthCts;

    public PlayViewModel(
        ILocalizationService localizationService,
        IAppPaths paths,
        IInstanceService instanceService,
        IJavaDetectorService javaDetector,
        IHardwareDetectorService hardwareDetector,
        IGameLauncherService gameLauncher,
        IAuthService authService,
        ISettingsRepository settingsRepository)
    {
        _localizationService = localizationService;
        _paths = paths;
        _instanceService = instanceService;
        _javaDetector = javaDetector;
        _hardwareDetector = hardwareDetector;
        _gameLauncher = gameLauncher;
        _authService = authService;
        _settingsRepository = settingsRepository;

        DatabasePath = paths.DatabasePath;
        CurrentLanguageDisplay = LanguageCatalog.SupportedLanguages[0].NativeName;

        _gameLauncher.LogLineReceived += (_, line) => AppendLogLine(line);
        _gameLauncher.MascotStateChanged += (_, state) =>
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                PreviewMascotState = state;
                MascotStatePreviewChanged?.Invoke(this, state);
            });
        };
    }

    public event EventHandler? NavigateToSettingsRequested;
    public event EventHandler? NavigateToInstancesRequested;
    public event EventHandler? ReplaySplashRequested;
    public event EventHandler<MascotState>? MascotStatePreviewChanged;

    public ObservableCollection<GameInstance> Instances { get; } = [];
    public ObservableCollection<StoredAccount> Accounts { get; } = [];
    public ObservableCollection<YggdrasilProfileOption> LittleSkinProfiles { get; } = [];

    [ObservableProperty]
    private GameInstance? _selectedInstance;

    [ObservableProperty]
    private StoredAccount? _activeAccount;

    [ObservableProperty]
    private bool _hasInstances;

    [ObservableProperty]
    private bool _isLaunchingOrRunning;

    [ObservableProperty]
    private double _launchProgressPercent;

    [ObservableProperty]
    private string _launchProgressText = string.Empty;

    [ObservableProperty]
    private string _selectedInstanceReadinessText = string.Empty;

    [ObservableProperty]
    private string _hardwareQuickSummary = string.Empty;

    [ObservableProperty]
    private string _liveLogText = string.Empty;

    [ObservableProperty]
    private CrashDiagnosisReport? _lastCrashReport;

    [ObservableProperty]
    private MascotState _previewMascotState = MascotState.Idle;

    [ObservableProperty]
    private string _currentLanguageDisplay = string.Empty;

    [ObservableProperty]
    private string _databasePath = string.Empty;

    [ObservableProperty]
    private string _performanceModeDisplay = string.Empty;

    // Account modal
    [ObservableProperty]
    private bool _isAccountModalOpen;

    [ObservableProperty]
    private string _offlineUsernameInput = "SugarPlayer";

    [ObservableProperty]
    private string _littleSkinEmailInput = string.Empty;

    [ObservableProperty]
    private YggdrasilProfileOption? _selectedLittleSkinProfile;

    [ObservableProperty]
    private bool _hasLittleSkinProfiles;

    [ObservableProperty]
    private string _microsoftUserCode = string.Empty;

    [ObservableProperty]
    private string _microsoftVerificationUri = string.Empty;

    [ObservableProperty]
    private string _accountModalStatus = string.Empty;

    public async Task RefreshPlayContextAsync()
    {
        _hardware = await _hardwareDetector.DetectAsync(_paths.DataDirectory);
        _javas = await _javaDetector.DetectAllAsync();

        HardwareQuickSummary = $"{_hardware.CpuName} • {_hardware.TotalMemoryMb} MB RAM • {_hardware.DataDriveType}";

        var previousId = SelectedInstance?.Id;
        var list = await _instanceService.GetAllAsync();

        Instances.Clear();
        foreach (var item in list) Instances.Add(item);

        HasInstances = Instances.Count > 0;
        SelectedInstance = Instances.FirstOrDefault(i => i.Id == previousId) ?? Instances.FirstOrDefault();

        await RefreshAccountsAsync();
        UpdateInstanceReadiness();
    }

    public async Task RefreshAccountsAsync()
    {
        var accounts = await _authService.GetAccountsAsync();
        Accounts.Clear();
        foreach (var a in accounts) Accounts.Add(a);
        ActiveAccount = Accounts.FirstOrDefault(a => a.IsActive) ?? Accounts.FirstOrDefault();
    }

    partial void OnSelectedInstanceChanged(GameInstance? value) => UpdateInstanceReadiness();

    partial void OnActiveAccountChanged(StoredAccount? value)
    {
        if (value is not null && !value.IsActive)
        {
            _ = _authService.SetActiveAccountAsync(value.Id);
        }
    }

    private void UpdateInstanceReadiness()
    {
        if (SelectedInstance is null)
        {
            SelectedInstanceReadinessText = _localizationService.GetString("Play_NoInstanceHint");
            return;
        }

        var java = _javaDetector.SelectBestJava(SelectedInstance, _javas);
        var compat = _javaDetector.EvaluateCompatibility(SelectedInstance, java);
        SelectedInstanceReadinessText =
            $"{SelectedInstance.MinecraftVersion} • {SelectedInstance.LoaderType} • RAM {SelectedInstance.MinMemoryMb}–{SelectedInstance.MaxMemoryMb} MB | {compat.DetailText}";
    }

    public void SyncMascotState(MascotState state) => PreviewMascotState = state;

    public void RefreshSummary(AppSettings settings)
    {
        var option = LanguageCatalog.SupportedLanguages.FirstOrDefault(l => l.Language == settings.Language);
        CurrentLanguageDisplay = option?.NativeName ?? "繁體中文（台灣）";
        DatabasePath = _paths.DatabasePath;

        PerformanceModeDisplay = settings.PerformanceMode switch
        {
            nameof(PerformanceMode.Balanced) => _localizationService.GetString("Perf_Balanced"),
            nameof(PerformanceMode.HighPerformance) => _localizationService.GetString("Perf_HighPerformance"),
            _ => _localizationService.GetString("Perf_Compatibility")
        };

        UpdateInstanceReadiness();
    }

    [RelayCommand]
    private void OpenAccountModal()
    {
        AccountModalStatus = string.Empty;
        MicrosoftUserCode = string.Empty;
        IsAccountModalOpen = true;
    }

    [RelayCommand]
    private void CloseAccountModal()
    {
        _msAuthCts?.Cancel();
        IsAccountModalOpen = false;
    }

    [RelayCommand]
    private async Task AddOfflineTestAccountAsync()
    {
        var created = await _authService.CreateOfflineTestAccountAsync(OfflineUsernameInput);
        await RefreshAccountsAsync();
        ActiveAccount = Accounts.FirstOrDefault(a => a.Id == created.Id);
        AccountModalStatus = $"Added Offline Test account '{created.Username}'.";
    }

    public async Task SignInLittleSkinWithPasswordAsync(string password)
    {
        try
        {
            AccountModalStatus = "Authenticating with LittleSkin Yggdrasil...";
            var res = await _authService.LoginLittleSkinAsync(
                LittleSkinEmailInput,
                password,
                SelectedLittleSkinProfile?.Id);

            LittleSkinProfiles.Clear();
            foreach (var p in res.Profiles) LittleSkinProfiles.Add(p);
            HasLittleSkinProfiles = LittleSkinProfiles.Count > 0;

            if (res.Success && res.Account is not null)
            {
                await RefreshAccountsAsync();
                ActiveAccount = Accounts.FirstOrDefault(a => a.Id == res.Account.Id);
                AccountModalStatus = $"Signed in to LittleSkin as '{res.Account.Username}' (token encrypted via DPAPI).";
            }
            else if (res.RequiresProfileSelection)
            {
                SelectedLittleSkinProfile = LittleSkinProfiles.FirstOrDefault();
                AccountModalStatus = res.ErrorMessage ?? "Select a character profile and click Sign In again.";
            }
            else
            {
                AccountModalStatus = res.ErrorMessage ?? "LittleSkin login failed.";
            }
        }
        catch (Exception ex)
        {
            AccountModalStatus = ex.Message;
        }
    }

    [RelayCommand]
    private async Task StartMicrosoftLoginAsync()
    {
        try
        {
            var settings = await _settingsRepository.LoadAsync();
            if (string.IsNullOrWhiteSpace(settings.MicrosoftClientId))
            {
                AccountModalStatus = "Microsoft Azure Client ID is not configured. Enter your approved Azure App Client ID in Settings first.";
                return;
            }

            _msAuthCts?.Cancel();
            _msAuthCts = new CancellationTokenSource();

            AccountModalStatus = "Requesting Microsoft device login code...";
            var codeInfo = await _authService.StartMicrosoftDeviceCodeAsync(settings.MicrosoftClientId, _msAuthCts.Token);
            MicrosoftUserCode = codeInfo.UserCode;
            MicrosoftVerificationUri = codeInfo.VerificationUri;
            AccountModalStatus = codeInfo.Message;

            Process.Start(new ProcessStartInfo { FileName = codeInfo.VerificationUri, UseShellExecute = true });

            var stored = await _authService.CompleteMicrosoftDeviceCodeAsync(settings.MicrosoftClientId, codeInfo, _msAuthCts.Token);
            await RefreshAccountsAsync();
            ActiveAccount = Accounts.FirstOrDefault(a => a.Id == stored.Id);
            MicrosoftUserCode = string.Empty;
            AccountModalStatus = $"Signed in with Microsoft as '{stored.Username}' (tokens encrypted via DPAPI).";
        }
        catch (OperationCanceledException)
        {
            AccountModalStatus = "Microsoft login cancelled.";
        }
        catch (Exception ex)
        {
            AccountModalStatus = ex.Message;
        }
    }

    [RelayCommand]
    private async Task DeleteAccountAsync(string accountId)
    {
        await _authService.DeleteAccountAsync(accountId);
        await RefreshAccountsAsync();
        AccountModalStatus = "Account removed.";
    }

    [RelayCommand]
    private async Task LaunchSelectedInstanceAsync()
    {
        if (SelectedInstance is null || IsLaunchingOrRunning) return;

        LastCrashReport = null;
        IsLaunchingOrRunning = true;
        LaunchProgressPercent = 0;
        LaunchProgressText = "Preparing launch...";
        AppendLogLine($"=== Starting '{SelectedInstance.Name}' ({SelectedInstance.MinecraftVersion} / {SelectedInstance.LoaderType}) ===");

        _launchCts?.Dispose();
        _launchCts = new CancellationTokenSource();

        var progress = new Progress<LaunchProgressReport>(report =>
        {
            LaunchProgressPercent = report.Percentage;
            LaunchProgressText = $"[{report.Phase}] {report.Message} ({report.Percentage:0}%)";
        });

        try
        {
            LaunchAccount launchAccount;
            if (ActiveAccount is not null)
            {
                launchAccount = await _authService.ResolveLaunchAccountAsync(ActiveAccount, _launchCts.Token);
            }
            else
            {
                launchAccount = LaunchAccount.CreateOfflineTest(OfflineUsernameInput);
            }

            AppendLogLine($"[Account] {launchAccount.Username} (OfflineTest={launchAccount.IsOfflineTest})");

            var result = await _gameLauncher.LaunchInstanceAsync(SelectedInstance, launchAccount, progress, _launchCts.Token);
            await RefreshPlayContextAsync();

            if (result.Success)
            {
                LaunchProgressPercent = 100;
                LaunchProgressText = "Game exited cleanly (code 0).";
            }
            else
            {
                LastCrashReport = result.CrashDiagnosis;
                LaunchProgressText = $"Game crashed (exit code {result.ExitCode}). See diagnosis below.";
            }
        }
        catch (Exception ex)
        {
            AppendLogLine($"[ERROR] {ex.Message}");
            LaunchProgressText = $"Launch failed: {ex.Message}";
            LastCrashReport = new CrashDiagnosisReport(
                -1,
                "Pre-Launch / Auth / Download Failure",
                ex.Message,
                "Check account credentials, internet connection, Java compatibility, and loader settings.",
                null,
                []);
        }
        finally
        {
            IsLaunchingOrRunning = false;
        }
    }

    [RelayCommand]
    private void StopRunningGame()
    {
        _launchCts?.Cancel();
        _gameLauncher.StopRunningGame();
    }

    [RelayCommand]
    private void ClearLogs()
    {
        lock (_logBuilder) _logBuilder.Clear();
        LiveLogText = string.Empty;
    }

    [RelayCommand]
    private void OpenCrashFolder()
    {
        if (SelectedInstance is null) return;
        var dir = Path.Combine(_instanceService.GetInstanceDirectory(SelectedInstance.Id), "crash-reports");
        if (!Directory.Exists(dir)) dir = Path.Combine(_instanceService.GetInstanceDirectory(SelectedInstance.Id), "logs");
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    [RelayCommand]
    private void SetMascotPreview(string stateName)
    {
        if (Enum.TryParse<MascotState>(stateName, ignoreCase: true, out var parsed))
        {
            PreviewMascotState = parsed;
            MascotStatePreviewChanged?.Invoke(this, parsed);
        }
    }

    [RelayCommand]
    private void GoToSettings() => NavigateToSettingsRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void GoToInstances() => NavigateToInstancesRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ReplaySplash() => ReplaySplashRequested?.Invoke(this, EventArgs.Empty);

    private void AppendLogLine(string line)
    {
        string snapshot;
        lock (_logBuilder)
        {
            _logBuilder.AppendLine(line);
            if (_logBuilder.Length > 48000) _logBuilder.Remove(0, _logBuilder.Length - 36000);
            snapshot = _logBuilder.ToString();
        }

        Application.Current?.Dispatcher.BeginInvoke(() => LiveLogText = snapshot);
    }
}
