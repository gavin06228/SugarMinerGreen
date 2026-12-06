using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SugarMinerGreen.App.Services;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly ISettingsRepository _settingsRepository;
    private readonly IWallpaperStorageService _wallpaperStorage;
    private readonly ILocalizationService _localizationService;
    private readonly INotificationService _notificationService;

    private AppSettings _settings;

    public MainWindowViewModel(
        ISettingsRepository settingsRepository,
        IWallpaperStorageService wallpaperStorage,
        ILocalizationService localizationService,
        INotificationService notificationService,
        PlayViewModel playViewModel,
        InstancesViewModel instancesViewModel,
        NewsViewModel newsViewModel,
        ModsViewModel modsViewModel,
        SettingsViewModel settingsViewModel,
        AppSettings initialSettings)
    {
        _settingsRepository = settingsRepository;
        _wallpaperStorage = wallpaperStorage;
        _localizationService = localizationService;
        _notificationService = notificationService;

        PlayViewModel = playViewModel;
        InstancesViewModel = instancesViewModel;
        NewsViewModel = newsViewModel;
        ModsViewModel = modsViewModel;
        SettingsViewModel = settingsViewModel;

        _settings = initialSettings.CloneNormalized();

        PlayViewModel.NavigateToSettingsRequested += (_, _) => Navigate(NavSection.Settings);
        PlayViewModel.NavigateToInstancesRequested += (_, _) => Navigate(NavSection.Instances);
        PlayViewModel.ReplaySplashRequested += (_, _) => ReplaySplashRequested?.Invoke(this, EventArgs.Empty);
        PlayViewModel.MascotStatePreviewChanged += (_, state) => SetMascotState(state);

        SettingsViewModel.SettingsUpdated += (_, updated) => ApplyVisualSettings(updated);
        SettingsViewModel.JavaCatalogUpdated += async (_, _) =>
        {
            await InstancesViewModel.RefreshEnvironmentAndInstancesAsync();
            await PlayViewModel.RefreshPlayContextAsync();
        };

        InstancesViewModel.InstancesChanged += async (_, _) =>
        {
            await PlayViewModel.RefreshPlayContextAsync();
            await ModsViewModel.RefreshContextAsync();
        };

        ModsViewModel.InstancesChangedFromModpack += async (_, _) =>
        {
            await InstancesViewModel.RefreshEnvironmentAndInstancesAsync();
            await PlayViewModel.RefreshPlayContextAsync();
        };
        ModsViewModel.MascotStateRequested += (_, state) => SetMascotState(state);

        _notificationService.NotificationAdded += (_, record) =>
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                Notifications.Insert(0, record);
                UpdateUnreadBadge();
            });
        };

        _localizationService.LanguageChanged += (_, _) => RefreshLocalizedTexts();

        ApplyVisualSettings(_settings);
        Navigate(_settings.LastVisitedSection, persist: false);
        SetMascotState(MascotState.Idle);

        _ = InitializeAllDataAsync();
    }

    public PlayViewModel PlayViewModel { get; }
    public InstancesViewModel InstancesViewModel { get; }
    public NewsViewModel NewsViewModel { get; }
    public ModsViewModel ModsViewModel { get; }
    public SettingsViewModel SettingsViewModel { get; }

    public ObservableCollection<NotificationRecord> Notifications { get; } = [];

    public event EventHandler? ReplaySplashRequested;

    [ObservableProperty] private NavSection _currentSection;
    [ObservableProperty] private object? _currentPageViewModel;
    [ObservableProperty] private MascotState _mascotState;
    [ObservableProperty] private string _mascotStatusText = string.Empty;
    [ObservableProperty] private Brush? _wallpaperBrush;
    [ObservableProperty] private double _wallpaperBlurRadius;
    [ObservableProperty] private double _wallpaperDarkenOpacity;
    [ObservableProperty] private double _wallpaperLightenOpacity;

    [ObservableProperty] private bool _isNotificationDrawerOpen;
    [ObservableProperty] private int _unreadNotificationCount;
    [ObservableProperty] private string _notificationBadgeLabel = "0";

    public bool IsPlaySelected
    {
        get => CurrentSection == NavSection.Play;
        set { if (value) Navigate(NavSection.Play); }
    }

    public bool IsInstancesSelected
    {
        get => CurrentSection == NavSection.Instances;
        set { if (value) Navigate(NavSection.Instances); }
    }

    public bool IsNewsSelected
    {
        get => CurrentSection == NavSection.News;
        set { if (value) Navigate(NavSection.News); }
    }

    public bool IsModsSelected
    {
        get => CurrentSection == NavSection.Mods;
        set { if (value) Navigate(NavSection.Mods); }
    }

    public bool IsSettingsSelected
    {
        get => CurrentSection == NavSection.Settings;
        set { if (value) Navigate(NavSection.Settings); }
    }

    private async Task InitializeAllDataAsync()
    {
        await SettingsViewModel.InitializeDiagnosticsAsync();
        await InstancesViewModel.InitializeAsync();
        await PlayViewModel.RefreshPlayContextAsync();
        await ModsViewModel.RefreshContextAsync();
        await LoadNotificationsAsync();
        _ = NewsViewModel.InitializeAsync();
    }

    private async Task LoadNotificationsAsync()
    {
        var history = await _notificationService.GetHistoryAsync();
        Notifications.Clear();
        foreach (var item in history) Notifications.Add(item);
        UpdateUnreadBadge();
    }

    [RelayCommand]
    private async Task ToggleNotificationDrawerAsync()
    {
        IsNotificationDrawerOpen = !IsNotificationDrawerOpen;
        if (IsNotificationDrawerOpen)
        {
            await _notificationService.MarkAllReadAsync();
            foreach (var n in Notifications) n.IsRead = true;
            UpdateUnreadBadge();
        }
    }

    [RelayCommand]
    private void CloseNotificationDrawer() => IsNotificationDrawerOpen = false;

    [RelayCommand]
    private async Task ClearNotificationsAsync()
    {
        await _notificationService.ClearHistoryAsync();
        Notifications.Clear();
        UpdateUnreadBadge();
    }

    [RelayCommand]
    private void NavigateTo(NavSection section) => Navigate(section);

    public void Navigate(NavSection section, bool persist = true)
    {
        CurrentSection = section;
        CurrentPageViewModel = section switch
        {
            NavSection.Play => PlayViewModel,
            NavSection.Instances => InstancesViewModel,
            NavSection.News => NewsViewModel,
            NavSection.Mods => ModsViewModel,
            NavSection.Settings => SettingsViewModel,
            _ => PlayViewModel
        };

        OnPropertyChanged(nameof(IsPlaySelected));
        OnPropertyChanged(nameof(IsInstancesSelected));
        OnPropertyChanged(nameof(IsNewsSelected));
        OnPropertyChanged(nameof(IsModsSelected));
        OnPropertyChanged(nameof(IsSettingsSelected));

        if (persist && _settings.LastVisitedSection != section)
        {
            _settings.LastVisitedSection = section;
            _ = _settingsRepository.SaveAsync(_settings);
        }
    }

    private void UpdateUnreadBadge()
    {
        UnreadNotificationCount = Notifications.Count(n => !n.IsRead);
        NotificationBadgeLabel = UnreadNotificationCount > 0 ? $"Notifications ({UnreadNotificationCount})" : "Notifications";
    }

    private void SetMascotState(MascotState state)
    {
        MascotState = state;
        PlayViewModel.SyncMascotState(state);
        RefreshLocalizedTexts();
    }

    private void RefreshLocalizedTexts()
    {
        var key = MascotState switch
        {
            MascotState.Idle => "Mascot_State_Idle",
            MascotState.Downloading => "Mascot_State_Downloading",
            MascotState.Launching => "Mascot_State_Launching",
            MascotState.Crashed => "Mascot_State_Crashed",
            _ => "Mascot_State_Idle"
        };

        MascotStatusText = _localizationService.GetString(key);
        PlayViewModel.RefreshSummary(_settings);
    }

    private void ApplyVisualSettings(AppSettings updated)
    {
        _settings = updated.CloneNormalized();
        WallpaperBlurRadius = _settings.WallpaperBlurRadius;

        var brightness = _settings.WallpaperBrightness;
        if (brightness <= 1.0)
        {
            WallpaperDarkenOpacity = Math.Clamp((1.0 - brightness) * 0.85, 0.0, 0.72);
            WallpaperLightenOpacity = 0.0;
        }
        else
        {
            WallpaperDarkenOpacity = 0.0;
            WallpaperLightenOpacity = Math.Clamp((brightness - 1.0) * 0.45, 0.0, 0.25);
        }

        Brush? customBrush = null;
        if (_settings.WallpaperType == WallpaperType.CustomImage)
        {
            customBrush = WallpaperBrushFactory.TryCreateCustomImageBrush(_settings.CustomWallpaperPath);
        }

        if (customBrush is not null)
        {
            WallpaperBrush = customBrush;
        }
        else
        {
            var preset = _wallpaperStorage.GetBuiltInWallpaperOrDefault(_settings.BuiltInWallpaperId);
            WallpaperBrush = WallpaperBrushFactory.CreateBuiltInBrush(preset);
        }

        PlayViewModel.RefreshSummary(_settings);
    }
}
