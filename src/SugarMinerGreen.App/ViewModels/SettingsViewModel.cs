using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SugarMinerGreen.App.Services;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.App.ViewModels;

public sealed partial class BuiltInWallpaperOptionViewModel : ObservableObject
{
    private readonly ILocalizationService _localizationService;

    public BuiltInWallpaperOptionViewModel(BuiltInWallpaper model, ILocalizationService localizationService)
    {
        Model = model;
        _localizationService = localizationService;
        PreviewBrush = WallpaperBrushFactory.CreateBuiltInBrush(model);
        RefreshStrings();
    }

    public BuiltInWallpaper Model { get; }
    public string Id => Model.Id;
    public Brush PreviewBrush { get; }

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private bool _isSelected;

    public void RefreshStrings()
    {
        DisplayName = _localizationService.GetString(Model.NameKey);
        Description = _localizationService.GetString(Model.DescriptionKey);
    }
}

public sealed record PerformanceModeOption(PerformanceMode Mode, string ResourceKey, string DisplayName);

public sealed partial class JavaRuntimeItemViewModel : ObservableObject
{
    public JavaRuntimeItemViewModel(JavaRuntimeInfo model)
    {
        Model = model;
        CanRemove = model.Source == JavaDiscoverySource.UserCustom;
        SourceBadge = model.Source.ToString();
    }

    public JavaRuntimeInfo Model { get; }
    public string ExecutablePath => Model.ExecutablePath;
    public string DisplayLabel => Model.DisplayLabel;
    public string SourceBadge { get; }
    public bool CanRemove { get; }
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsRepository _settingsRepository;
    private readonly IWallpaperStorageService _wallpaperStorage;
    private readonly ILocalizationService _localizationService;
    private readonly IAppPaths _paths;
    private readonly IJavaDetectorService _javaDetector;
    private readonly IHardwareDetectorService _hardwareDetector;
    private readonly ISecretProtector _secretProtector;
    private readonly IBackupPolicyService _backupPolicyService;
    private readonly IInstanceService _instanceService;
    private readonly IAppUpdateService _updateService;
    private readonly INotificationService _notificationService;

    private AppSettings _settings;
    private bool _suppressUpdates;
    private CancellationTokenSource? _sliderSaveCts;
    private LauncherUpdateInfo? _lastUpdateCheck;

    public SettingsViewModel(
        ISettingsRepository settingsRepository,
        IWallpaperStorageService wallpaperStorage,
        ILocalizationService localizationService,
        IAppPaths paths,
        IJavaDetectorService javaDetector,
        IHardwareDetectorService hardwareDetector,
        ISecretProtector secretProtector,
        IBackupPolicyService backupPolicyService,
        IInstanceService instanceService,
        IAppUpdateService updateService,
        INotificationService notificationService,
        AppSettings initialSettings)
    {
        _settingsRepository = settingsRepository;
        _wallpaperStorage = wallpaperStorage;
        _localizationService = localizationService;
        _paths = paths;
        _javaDetector = javaDetector;
        _hardwareDetector = hardwareDetector;
        _secretProtector = secretProtector;
        _backupPolicyService = backupPolicyService;
        _instanceService = instanceService;
        _updateService = updateService;
        _notificationService = notificationService;
        _settings = initialSettings.CloneNormalized();

        Languages = LanguageCatalog.SupportedLanguages;
        BuiltInWallpapers = new ObservableCollection<BuiltInWallpaperOptionViewModel>(
            _wallpaperStorage.GetBuiltInWallpapers()
                .Select(w => new BuiltInWallpaperOptionViewModel(w, _localizationService)));

        _localizationService.LanguageChanged += (_, _) =>
        {
            foreach (var item in BuiltInWallpapers) item.RefreshStrings();
            RebuildPerformanceModeOptions();
        };

        RebuildPerformanceModeOptions();
        LoadFromSettings(_settings);
    }

    public event EventHandler<AppSettings>? SettingsUpdated;
    public event EventHandler? JavaCatalogUpdated;

    public IReadOnlyList<LanguageCatalog.LanguageOption> Languages { get; }
    public ObservableCollection<BuiltInWallpaperOptionViewModel> BuiltInWallpapers { get; }
    public ObservableCollection<JavaRuntimeItemViewModel> DetectedJavas { get; } = [];
    public ObservableCollection<PerformanceModeOption> PerformanceModeOptions { get; } = [];
    public IReadOnlyList<BackupScope> BackupScopes { get; } = Enum.GetValues<BackupScope>();

    public string DataDirectory => _paths.DataDirectory;
    public string DatabasePath => _paths.DatabasePath;

    [ObservableProperty] private LanguageCatalog.LanguageOption? _selectedLanguageOption;
    [ObservableProperty] private PerformanceModeOption? _selectedPerformanceModeOption;
    [ObservableProperty] private double _wallpaperBlurRadius;
    [ObservableProperty] private double _wallpaperBrightnessPercent;
    [ObservableProperty] private bool _isUsingCustomWallpaper;
    [ObservableProperty] private string? _customWallpaperPath;
    [ObservableProperty] private string _customWallpaperFileName = string.Empty;
    [ObservableProperty] private string _saveStatusMessage = string.Empty;

    // Java & Hardware
    [ObservableProperty] private string _javaGuidanceMessage = string.Empty;
    [ObservableProperty] private string _javaStatusMessage = string.Empty;
    [ObservableProperty] private string _cpuSummary = "Detecting...";
    [ObservableProperty] private string _ramSummary = "Detecting...";
    [ObservableProperty] private string _gpuSummary = "Detecting...";
    [ObservableProperty] private string _osSummary = "Detecting...";
    [ObservableProperty] private string _diskSummary = "Detecting...";
    [ObservableProperty] private string _recommendedMemorySummary = string.Empty;

    // Stage 5: Backup policy, API Keys, Updates, DND
    [ObservableProperty] private bool _preLaunchBackup;
    [ObservableProperty] private bool _preModEditBackup = true;
    [ObservableProperty] private bool _preUpdateBackup = true;
    [ObservableProperty] private int _autoBackupIntervalMinutes;
    [ObservableProperty] private int _backupRetentionCount = 5;
    [ObservableProperty] private BackupScope _defaultAutoBackupScope = BackupScope.WorldOnly;
    [ObservableProperty] private bool _doNotDisturb;
    [ObservableProperty] private string _microsoftClientIdInput = string.Empty;
    [ObservableProperty] private string _curseForgeKeyInput = string.Empty;
    [ObservableProperty] private string _curseForgeKeyStatus = string.Empty;
    [ObservableProperty] private string _updateFeedUrlInput = string.Empty;
    [ObservableProperty] private string _updateStatusText = string.Empty;
    [ObservableProperty] private string _updateReleaseNotes = string.Empty;
    [ObservableProperty] private bool _canDownloadUpdate;
    [ObservableProperty] private bool _hasRollbackSnapshot;

    public async Task InitializeDiagnosticsAsync()
    {
        await Task.WhenAll(RefreshJavaListAsync(force: false), RefreshHardwareAsync());
        ApplyBackupSchedule();
    }

    partial void OnSelectedLanguageOptionChanged(LanguageCatalog.LanguageOption? value)
    {
        if (_suppressUpdates || value is null) return;
        _settings.Language = value.Language;
        _localizationService.ApplyLanguage(value.Language);
        _ = PersistImmediatelyAsync();
    }

    partial void OnSelectedPerformanceModeOptionChanged(PerformanceModeOption? value)
    {
        if (_suppressUpdates || value is null) return;
        _settings.PerformanceMode = value.Mode.ToString();
        _ = PersistImmediatelyAsync();
    }

    partial void OnWallpaperBlurRadiusChanged(double value)
    {
        if (_suppressUpdates) return;
        _settings.WallpaperBlurRadius = Math.Clamp(value, AppSettings.MinBlurRadius, AppSettings.MaxBlurRadius);
        NotifySettingsUpdated();
        ScheduleDebouncedPersist();
    }

    partial void OnWallpaperBrightnessPercentChanged(double value)
    {
        if (_suppressUpdates) return;
        _settings.WallpaperBrightness = Math.Clamp(value / 100.0, AppSettings.MinBrightness, AppSettings.MaxBrightness);
        NotifySettingsUpdated();
        ScheduleDebouncedPersist();
    }

    partial void OnDoNotDisturbChanged(bool value)
    {
        if (_suppressUpdates) return;
        _settings.DoNotDisturb = value;
        _notificationService.IsDoNotDisturb = value;
        _ = PersistImmediatelyAsync();
    }

    [RelayCommand]
    private async Task SaveBackupPolicyAsync()
    {
        _settings.BackupPolicy = new BackupPolicySettings
        {
            PreLaunchBackup = PreLaunchBackup,
            PreModEditBackup = PreModEditBackup,
            PreUpdateBackup = PreUpdateBackup,
            AutoBackupIntervalMinutes = Math.Clamp(AutoBackupIntervalMinutes, 0, 1440),
            MaxRetentionCount = Math.Clamp(BackupRetentionCount, 1, 50),
            DefaultAutoScope = DefaultAutoBackupScope
        };

        await PersistImmediatelyAsync();
        ApplyBackupSchedule();
    }

    [RelayCommand]
    private async Task SaveApiSettingsAsync()
    {
        _settings.MicrosoftClientId = string.IsNullOrWhiteSpace(MicrosoftClientIdInput) ? null : MicrosoftClientIdInput.Trim();
        _settings.UpdateManifestUrl = string.IsNullOrWhiteSpace(UpdateFeedUrlInput) ? null : UpdateFeedUrlInput.Trim();

        if (!string.IsNullOrWhiteSpace(CurseForgeKeyInput))
        {
            _settings.ProtectedCurseForgeApiKey = _secretProtector.Protect(CurseForgeKeyInput.Trim());
            CurseForgeKeyInput = string.Empty;
        }

        await PersistImmediatelyAsync();
        UpdateCurseForgeStatusLabel();
    }

    [RelayCommand]
    private async Task ClearCurseForgeKeyAsync()
    {
        _settings.ProtectedCurseForgeApiKey = null;
        CurseForgeKeyInput = string.Empty;
        await PersistImmediatelyAsync();
        UpdateCurseForgeStatusLabel();
    }

    [RelayCommand]
    private async Task CheckLauncherUpdatesAsync()
    {
        try
        {
            _settings.UpdateManifestUrl = string.IsNullOrWhiteSpace(UpdateFeedUrlInput) ? null : UpdateFeedUrlInput.Trim();
            await PersistImmediatelyAsync();

            var info = await _updateService.CheckForUpdatesAsync(_settings.UpdateManifestUrl);
            _lastUpdateCheck = info;
            UpdateStatusText = info.StatusMessage;
            UpdateReleaseNotes = info.ReleaseNotes;
            CanDownloadUpdate = info.IsUpdateAvailable && !string.IsNullOrWhiteSpace(info.DownloadUrl);
            HasRollbackSnapshot = info.HasRollbackSnapshot;

            if (info.IsUpdateAvailable)
            {
                await _notificationService.NotifyAsync(NotificationCategory.UpdateAvailable, "Launcher Update Available", info.StatusMessage);
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"Update check failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DownloadLauncherUpdateAsync()
    {
        if (_lastUpdateCheck is null || !CanDownloadUpdate) return;
        try
        {
            var progress = new Progress<double>(pct => UpdateStatusText = $"Downloading update... {pct:0}%");
            var pkgPath = await _updateService.DownloadUpdatePackageAsync(_lastUpdateCheck, progress);
            HasRollbackSnapshot = true;
            UpdateStatusText = $"Update downloaded to: {pkgPath}. Rollback snapshot saved before applying.";
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"Update download failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task RestoreRollbackAsync()
    {
        var ok = await _updateService.RestoreLastRollbackAsync();
        UpdateStatusText = ok
            ? "Rollback snapshot staged for restoration in DataDirectory/rollback/staged_restore."
            : "No rollback snapshot found yet.";
    }

    [RelayCommand]
    private async Task SelectBuiltInWallpaperAsync(string wallpaperId)
    {
        _settings.WallpaperType = WallpaperType.BuiltIn;
        _settings.BuiltInWallpaperId = wallpaperId;
        SyncWallpaperSelections();
        NotifySettingsUpdated();
        await PersistImmediatelyAsync();
    }

    [RelayCommand]
    private async Task ChooseLocalWallpaperAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = _localizationService.GetString("Settings_ChooseImage"),
            Filter = "Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp"
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName)) return;

        var copiedPath = await _wallpaperStorage.ImportCustomWallpaperAsync(dialog.FileName);
        _settings.WallpaperType = WallpaperType.CustomImage;
        _settings.CustomWallpaperPath = copiedPath;
        SyncWallpaperSelections();
        NotifySettingsUpdated();
        await PersistImmediatelyAsync();
    }

    [RelayCommand]
    private async Task SwitchToBuiltInAsync()
    {
        _settings.WallpaperType = WallpaperType.BuiltIn;
        SyncWallpaperSelections();
        NotifySettingsUpdated();
        await PersistImmediatelyAsync();
    }

    [RelayCommand]
    private async Task ResetDefaultsAsync()
    {
        var defaults = await _settingsRepository.ResetAsync();
        _localizationService.ApplyLanguage(defaults.Language);
        LoadFromSettings(defaults);
        NotifySettingsUpdated();
        SaveStatusMessage = _localizationService.GetString("Settings_SavedBadge");
    }

    [RelayCommand]
    private async Task RescanJavaAsync()
    {
        await RefreshJavaListAsync(force: true);
        await _notificationService.NotifyAsync(NotificationCategory.JavaReady, "Java Scan Complete", JavaGuidanceMessage);
        JavaCatalogUpdated?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task BrowseCustomJavaAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select javaw.exe or java.exe",
            Filter = "Java Executable (javaw.exe;java.exe)|javaw.exe;java.exe|All Executables (*.exe)|*.exe"
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName)) return;

        try
        {
            var added = await _javaDetector.AddCustomJavaAsync(dialog.FileName);
            JavaStatusMessage = $"Added {added.DisplayLabel}";
            await RefreshJavaListAsync(force: true);
            await _notificationService.NotifyAsync(NotificationCategory.JavaReady, "Java Added", added.DisplayLabel);
            JavaCatalogUpdated?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            JavaStatusMessage = $"Invalid Java executable: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task RemoveCustomJavaAsync(string executablePath)
    {
        await _javaDetector.RemoveCustomJavaAsync(executablePath);
        JavaStatusMessage = "Removed custom Java path.";
        await RefreshJavaListAsync(force: true);
        JavaCatalogUpdated?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenAdoptiumDownload() =>
        Process.Start(new ProcessStartInfo { FileName = "https://adoptium.net/temurin/releases/", UseShellExecute = true });

    [RelayCommand]
    private async Task RefreshHardwareAsync()
    {
        var hw = await _hardwareDetector.DetectAsync(_paths.DataDirectory);
        CpuSummary = $"{hw.CpuName} ({hw.PhysicalCores} Cores / {hw.LogicalProcessors} Threads)";
        RamSummary = $"{hw.TotalMemoryMb} MB Total ({hw.AvailableMemoryMb} MB Free)";
        GpuSummary = hw.GpuNames.Count > 0 ? string.Join(" | ", hw.GpuNames) : "No dedicated GPU string reported";
        OsSummary = $"{hw.WindowsVersion} [{hw.OsArchitecture}]";
        DiskSummary = $"{hw.DataDriveName} ({hw.DataDriveType}) • {hw.DataDriveFreeGb} GB Free";

        var vanillaRec = _hardwareDetector.CalculateMemoryRecommendation(hw, ModLoaderType.Vanilla);
        var moddedRec = _hardwareDetector.CalculateMemoryRecommendation(hw, ModLoaderType.Fabric);
        RecommendedMemorySummary = $"Recommended Max RAM — Vanilla: {vanillaRec.RecommendedMaxMb} MB • Modded: {moddedRec.RecommendedMaxMb} MB (Safe ceiling: {moddedRec.SafeCeilingMb} MB)";
    }

    private async Task RefreshJavaListAsync(bool force)
    {
        var list = await _javaDetector.DetectAllAsync(forceRefresh: force);
        DetectedJavas.Clear();
        foreach (var java in list) DetectedJavas.Add(new JavaRuntimeItemViewModel(java));

        var majors = list.Where(j => j.IsValid).Select(j => j.MajorVersion).Distinct().ToHashSet();
        var missing = new List<string>();
        if (!majors.Contains(8)) missing.Add("Java 8 (for MC ≤ 1.16.5)");
        if (!majors.Contains(17)) missing.Add("Java 17 (for MC 1.18–1.20.4)");
        if (!majors.Any(m => m >= 21)) missing.Add("Java 21+ (for MC 1.20.5+ & Forbric)");

        JavaGuidanceMessage = missing.Count == 0
            ? $"Detected {list.Count} valid Java runtime(s). Common Java 8 / 17 / 21+ versions are covered."
            : $"Detected {list.Count} valid Java runtime(s). Missing recommended version(s): {string.Join(", ", missing)}.";
    }

    private void ApplyBackupSchedule()
    {
        _backupPolicyService.ConfigureSchedule(
            _settings.BackupPolicy,
            () => _instanceService.GetAllAsync().GetAwaiter().GetResult().Select(i => i.Id).ToList());
    }

    private void UpdateCurseForgeStatusLabel()
    {
        CurseForgeKeyStatus = string.IsNullOrWhiteSpace(_settings.ProtectedCurseForgeApiKey)
            ? "Not configured (Modrinth works without a key; CurseForge requires an official Overwolf API key)."
            : "Configured & encrypted via Windows DPAPI.";
    }

    private void RebuildPerformanceModeOptions()
    {
        var currentMode = Enum.TryParse<PerformanceMode>(_settings.PerformanceMode, true, out var parsed)
            ? parsed
            : PerformanceMode.Compatibility;

        _suppressUpdates = true;
        try
        {
            PerformanceModeOptions.Clear();
            PerformanceModeOptions.Add(new PerformanceModeOption(PerformanceMode.Compatibility, "Perf_Compatibility", _localizationService.GetString("Perf_Compatibility")));
            PerformanceModeOptions.Add(new PerformanceModeOption(PerformanceMode.Balanced, "Perf_Balanced", _localizationService.GetString("Perf_Balanced")));
            PerformanceModeOptions.Add(new PerformanceModeOption(PerformanceMode.HighPerformance, "Perf_HighPerformance", _localizationService.GetString("Perf_HighPerformance")));

            SelectedPerformanceModeOption = PerformanceModeOptions.FirstOrDefault(o => o.Mode == currentMode)
                                          ?? PerformanceModeOptions[0];
        }
        finally
        {
            _suppressUpdates = false;
        }
    }

    private void LoadFromSettings(AppSettings source)
    {
        _suppressUpdates = true;
        try
        {
            _settings = source.CloneNormalized();
            SelectedLanguageOption = Languages.FirstOrDefault(l => l.Language == _settings.Language) ?? Languages[0];
            WallpaperBlurRadius = _settings.WallpaperBlurRadius;
            WallpaperBrightnessPercent = Math.Round(_settings.WallpaperBrightness * 100.0);

            var perfMode = Enum.TryParse<PerformanceMode>(_settings.PerformanceMode, true, out var parsed)
                ? parsed
                : PerformanceMode.Compatibility;
            SelectedPerformanceModeOption = PerformanceModeOptions.FirstOrDefault(o => o.Mode == perfMode)
                                          ?? PerformanceModeOptions.FirstOrDefault();

            PreLaunchBackup = _settings.BackupPolicy.PreLaunchBackup;
            PreModEditBackup = _settings.BackupPolicy.PreModEditBackup;
            PreUpdateBackup = _settings.BackupPolicy.PreUpdateBackup;
            AutoBackupIntervalMinutes = _settings.BackupPolicy.AutoBackupIntervalMinutes;
            BackupRetentionCount = _settings.BackupPolicy.MaxRetentionCount;
            DefaultAutoBackupScope = _settings.BackupPolicy.DefaultAutoScope;

            DoNotDisturb = _settings.DoNotDisturb;
            _notificationService.IsDoNotDisturb = _settings.DoNotDisturb;
            MicrosoftClientIdInput = _settings.MicrosoftClientId ?? string.Empty;
            UpdateFeedUrlInput = _settings.UpdateManifestUrl ?? string.Empty;
            UpdateStatusText = $"Current version: v{_updateService.CurrentVersion}";
            UpdateCurseForgeStatusLabel();

            SyncWallpaperSelections();
            SaveStatusMessage = _localizationService.GetString("Settings_SavedBadge");
        }
        finally
        {
            _suppressUpdates = false;
        }
    }

    private void SyncWallpaperSelections()
    {
        IsUsingCustomWallpaper = _settings.WallpaperType == WallpaperType.CustomImage &&
                                 !string.IsNullOrWhiteSpace(_settings.CustomWallpaperPath) &&
                                 File.Exists(_settings.CustomWallpaperPath);

        CustomWallpaperPath = _settings.CustomWallpaperPath;
        CustomWallpaperFileName = IsUsingCustomWallpaper
            ? Path.GetFileName(_settings.CustomWallpaperPath!)
            : _localizationService.GetString("Settings_NoCustomImage");

        foreach (var item in BuiltInWallpapers)
        {
            item.IsSelected = !IsUsingCustomWallpaper &&
                              string.Equals(item.Id, _settings.BuiltInWallpaperId, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void NotifySettingsUpdated() => SettingsUpdated?.Invoke(this, _settings.CloneNormalized());

    private void ScheduleDebouncedPersist()
    {
        _sliderSaveCts?.Cancel();
        _sliderSaveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _sliderSaveCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(180, cts.Token);
                await _settingsRepository.SaveAsync(_settings, cts.Token);
                System.Windows.Application.Current?.Dispatcher.Invoke(() =>
                {
                    SaveStatusMessage = _localizationService.GetString("Settings_SavedBadge");
                });
            }
            catch (TaskCanceledException)
            {
            }
        });
    }

    private async Task PersistImmediatelyAsync()
    {
        _sliderSaveCts?.Cancel();
        await _settingsRepository.SaveAsync(_settings);
        SaveStatusMessage = _localizationService.GetString("Settings_SavedBadge");
        NotifySettingsUpdated();
    }
}
