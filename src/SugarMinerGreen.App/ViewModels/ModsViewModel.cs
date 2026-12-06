using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.App.ViewModels;

public sealed partial class DownloadQueueItemViewModel : ObservableObject
{
    public DownloadQueueItemViewModel(DownloadQueueItem model)
    {
        Model = model;
        SyncFrom(model);
    }

    public DownloadQueueItem Model { get; }
    public string Id => Model.Id;
    public string Title => Model.Title;
    public string PlatformText => Model.Platform.ToString();

    [ObservableProperty]
    private DownloadTaskStatus _status;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string _speedText = "0 KB/s";

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _canPause;

    [ObservableProperty]
    private bool _canResume;

    [ObservableProperty]
    private bool _canRetry;

    [ObservableProperty]
    private bool _canCancel;

    public void SyncFrom(DownloadQueueItem model)
    {
        Status = model.Status;
        ProgressPercent = model.ProgressPercent;
        ErrorMessage = model.ErrorMessage;
        SpeedText = model.SpeedBytesPerSecond >= 1024 * 1024
            ? $"{model.SpeedBytesPerSecond / (1024.0 * 1024.0):0.00} MB/s"
            : $"{model.SpeedBytesPerSecond / 1024.0:0.0} KB/s";

        CanPause = Status is DownloadTaskStatus.Downloading or DownloadTaskStatus.Queued;
        CanResume = Status == DownloadTaskStatus.Paused;
        CanRetry = Status is DownloadTaskStatus.Failed or DownloadTaskStatus.Cancelled;
        CanCancel = Status is DownloadTaskStatus.Downloading or DownloadTaskStatus.Queued or DownloadTaskStatus.Paused;
    }
}

public sealed partial class ModsViewModel : ObservableObject
{
    private readonly IInstanceService _instanceService;
    private readonly IModPlatformService _platformService;
    private readonly IDownloadQueueService _downloadQueue;
    private readonly IConflictDetectorService _conflictDetector;

    public ModsViewModel(
        IInstanceService instanceService,
        IModPlatformService platformService,
        IDownloadQueueService downloadQueue,
        IConflictDetectorService conflictDetector)
    {
        _instanceService = instanceService;
        _platformService = platformService;
        _downloadQueue = downloadQueue;
        _conflictDetector = conflictDetector;

        _downloadQueue.ItemUpdated += (_, item) =>
        {
            Application.Current?.Dispatcher.Invoke(() => OnQueueItemUpdated(item));
        };
    }

    public event EventHandler? InstancesChangedFromModpack;
    public event EventHandler<MascotState>? MascotStateRequested;

    public ObservableCollection<GameInstance> Instances { get; } = [];
    public ObservableCollection<ModSearchResult> SearchResults { get; } = [];
    public ObservableCollection<ModVersionInfo> SelectedProjectVersions { get; } = [];
    public ObservableCollection<InstalledContentItem> InstalledItems { get; } = [];
    public ObservableCollection<DownloadQueueItemViewModel> QueueItems { get; } = [];

    public IReadOnlyList<PlatformSource> SearchPlatforms { get; } = [PlatformSource.Modrinth, PlatformSource.CurseForge];
    public IReadOnlyList<ContentCategory> SearchCategories { get; } = Enum.GetValues<ContentCategory>();
    public IReadOnlyList<ContentCategory> InstalledCategories { get; } = [ContentCategory.Mods, ContentCategory.Shaders, ContentCategory.Datapacks];

    [ObservableProperty]
    private GameInstance? _selectedInstance;

    [ObservableProperty]
    private int _activeTabIndex; // 0 = Browse, 1 = Installed & Conflicts, 2 = Download Queue

    [ObservableProperty]
    private PlatformSource _selectedPlatform = PlatformSource.Modrinth;

    [ObservableProperty]
    private ContentCategory _selectedSearchCategory = ContentCategory.Mods;

    [ObservableProperty]
    private ContentCategory _selectedInstalledCategory = ContentCategory.Mods;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _filterByInstanceCompatibility = true;

    [ObservableProperty]
    private ModSearchResult? _selectedProject;

    [ObservableProperty]
    private ConflictScanReport? _conflictReport;

    [ObservableProperty]
    private string _statusMessage = "Select an instance and search Modrinth / CurseForge, manage installed files, or import a .mrpack.";

    public async Task RefreshContextAsync()
    {
        var previousId = SelectedInstance?.Id;
        var list = await _instanceService.GetAllAsync();
        Instances.Clear();
        foreach (var item in list) Instances.Add(item);

        SelectedInstance = Instances.FirstOrDefault(i => i.Id == previousId) ?? Instances.FirstOrDefault();
        await LoadInstalledAsync();
    }

    partial void OnSelectedInstanceChanged(GameInstance? value) => _ = LoadInstalledAsync();
    partial void OnSelectedInstalledCategoryChanged(ContentCategory value) => _ = LoadInstalledAsync();

    [RelayCommand]
    private void SelectTab(string tabIndexText)
    {
        if (int.TryParse(tabIndexText, out var idx))
        {
            ActiveTabIndex = idx;
        }
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        try
        {
            StatusMessage = $"Searching {SelectedPlatform} ({SelectedSearchCategory})...";
            SelectedProject = null;
            SelectedProjectVersions.Clear();

            var mcVer = FilterByInstanceCompatibility ? SelectedInstance?.MinecraftVersion : null;
            var loader = FilterByInstanceCompatibility ? SelectedInstance?.LoaderType : null;

            var hits = await _platformService.SearchAsync(SelectedPlatform, SearchQuery, SelectedSearchCategory, mcVer, loader);
            SearchResults.Clear();
            foreach (var hit in hits) SearchResults.Add(hit);

            StatusMessage = $"Found {SearchResults.Count} result(s) on {SelectedPlatform}.";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task LoadVersionsForProjectAsync(ModSearchResult project)
    {
        if (project is null) return;
        SelectedProject = project;
        SelectedProjectVersions.Clear();

        try
        {
            var mcVer = FilterByInstanceCompatibility ? SelectedInstance?.MinecraftVersion : null;
            var loader = FilterByInstanceCompatibility && SelectedSearchCategory == ContentCategory.Mods
                ? SelectedInstance?.LoaderType
                : null;

            var versions = await _platformService.GetVersionsAsync(project.Platform, project.ProjectId, mcVer, loader);
            foreach (var ver in versions) SelectedProjectVersions.Add(ver);
            StatusMessage = $"Loaded {SelectedProjectVersions.Count} compatible file(s) for '{project.Title}'.";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void OpenProjectPage(ModSearchResult project)
    {
        if (project is null || string.IsNullOrWhiteSpace(project.ProjectUrl)) return;
        Process.Start(new ProcessStartInfo { FileName = project.ProjectUrl, UseShellExecute = true });
    }

    [RelayCommand]
    private async Task EnqueueVersionInstallAsync(ModVersionInfo version)
    {
        if (version is null) return;

        if (SelectedSearchCategory == ContentCategory.Modpacks)
        {
            if (!version.FileName.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase))
            {
                StatusMessage = "Direct modpack installation currently supports Modrinth .mrpack files. Enqueuing package download to Downloads folder instead.";
            }
        }
        else if (SelectedInstance is null)
        {
            StatusMessage = "Please create or select a target game instance first.";
            return;
        }

        string destPath;
        if (SelectedSearchCategory == ContentCategory.Modpacks)
        {
            var packsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(packsDir);
            destPath = Path.Combine(packsDir, version.FileName);
        }
        else
        {
            var instanceDir = _instanceService.GetInstanceDirectory(SelectedInstance!.Id);
            var subFolder = SelectedSearchCategory switch
            {
                ContentCategory.Shaders => "shaderpacks",
                ContentCategory.Datapacks => "datapacks",
                _ => "mods"
            };
            destPath = Path.Combine(instanceDir, subFolder, version.FileName);
        }

        var item = new DownloadQueueItem
        {
            Title = $"{SelectedProject?.Title ?? version.FileName} ({version.VersionNumber})",
            Url = version.DownloadUrl,
            DestinationPath = destPath,
            ExpectedSha1 = version.Sha1,
            Category = SelectedSearchCategory,
            InstanceId = SelectedInstance?.Id,
            Platform = version.Platform,
            AttributionText = $"{SelectedProject?.Author ?? "Creator"} • {SelectedProject?.LicenseName ?? ""}"
        };

        await _downloadQueue.EnqueueAsync(item);
        MascotStateRequested?.Invoke(this, MascotState.Downloading);
        ActiveTabIndex = 2;
        StatusMessage = $"Added '{item.Title}' to download queue.";
    }

    [RelayCommand]
    private async Task ImportMrpackAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import Modrinth Modpack (.mrpack)",
            Filter = "Modrinth Modpack (*.mrpack)|*.mrpack"
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName)) return;

        try
        {
            MascotStateRequested?.Invoke(this, MascotState.Downloading);
            var progress = new Progress<LaunchProgressReport>(r => StatusMessage = $"[{r.Phase}] {r.Message} ({r.Percentage:0}%)");
            var created = await _platformService.ImportMrpackAsync(dialog.FileName, progress: progress);

            await RefreshContextAsync();
            SelectedInstance = Instances.FirstOrDefault(i => i.Id == created.Id) ?? SelectedInstance;
            InstancesChangedFromModpack?.Invoke(this, EventArgs.Empty);
            MascotStateRequested?.Invoke(this, MascotState.Idle);
            StatusMessage = $"Imported modpack '{created.Name}' ({created.MinecraftVersion} / {created.LoaderType}).";
        }
        catch (Exception ex)
        {
            MascotStateRequested?.Invoke(this, MascotState.Crashed);
            StatusMessage = $"Modpack import failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task LoadInstalledAsync()
    {
        InstalledItems.Clear();
        if (SelectedInstance is null) return;

        var items = await _platformService.GetInstalledContentAsync(SelectedInstance.Id, SelectedInstalledCategory);
        foreach (var item in items) InstalledItems.Add(item);
    }

    [RelayCommand]
    private async Task CheckInstalledUpdatesAsync()
    {
        if (SelectedInstance is null) return;
        try
        {
            StatusMessage = "Checking Modrinth for updates by SHA-1 hash...";
            var list = InstalledItems.ToList();
            await _platformService.CheckModrinthUpdatesAsync(SelectedInstance.Id, list);
            InstalledItems.Clear();
            foreach (var i in list) InstalledItems.Add(i);

            var updateCount = list.Count(i => !string.IsNullOrWhiteSpace(i.UpdateAvailableVersion));
            StatusMessage = updateCount > 0
                ? $"Found {updateCount} update(s) via Modrinth!"
                : "All checked items are up to date on Modrinth.";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task InstallUpdateForItemAsync(InstalledContentItem item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.UpdateDownloadUrl) || SelectedInstance is null) return;

        var destPath = Path.Combine(Path.GetDirectoryName(item.FilePath)!, Path.GetFileName(new Uri(item.UpdateDownloadUrl).AbsolutePath));
        await _platformService.RemoveInstalledAsync(SelectedInstance.Id, item);
        await _downloadQueue.EnqueueAsync(new DownloadQueueItem
        {
            Title = $"{item.DisplayName} -> {item.UpdateAvailableVersion}",
            Url = item.UpdateDownloadUrl,
            DestinationPath = destPath,
            ExpectedSha1 = item.UpdateSha1,
            Category = item.Category,
            InstanceId = SelectedInstance.Id,
            Platform = PlatformSource.Modrinth
        });
        ActiveTabIndex = 2;
    }

    [RelayCommand]
    private async Task ToggleEnabledAsync(InstalledContentItem item)
    {
        if (SelectedInstance is null || item is null) return;
        await _platformService.ToggleEnabledAsync(SelectedInstance.Id, item);
        await LoadInstalledAsync();
    }

    [RelayCommand]
    private async Task RemoveInstalledAsync(InstalledContentItem item)
    {
        if (SelectedInstance is null || item is null) return;
        await _platformService.RemoveInstalledAsync(SelectedInstance.Id, item);
        await LoadInstalledAsync();
    }

    [RelayCommand]
    private async Task ImportLocalFileAsync()
    {
        if (SelectedInstance is null) return;
        var dialog = new OpenFileDialog
        {
            Title = $"Import {SelectedInstalledCategory}",
            Filter = "Mod / Pack Files (*.jar;*.zip)|*.jar;*.zip"
        };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName)) return;

        await _platformService.ImportLocalContentAsync(SelectedInstance.Id, SelectedInstalledCategory, dialog.FileName);
        await LoadInstalledAsync();
        StatusMessage = $"Imported {Path.GetFileName(dialog.FileName)} into {SelectedInstalledCategory}.";
    }

    [RelayCommand]
    private async Task ExportInstalledZipAsync()
    {
        if (SelectedInstance is null) return;
        var dialog = new SaveFileDialog
        {
            Title = $"Export {SelectedInstalledCategory}",
            Filter = "ZIP Archive (*.zip)|*.zip",
            FileName = $"{SelectedInstance.Name}-{SelectedInstalledCategory}.zip"
        };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName)) return;

        await _platformService.ExportInstalledContentAsync(SelectedInstance.Id, SelectedInstalledCategory, dialog.FileName);
        StatusMessage = $"Exported {SelectedInstalledCategory} to {Path.GetFileName(dialog.FileName)}.";
    }

    [RelayCommand]
    private async Task ScanConflictsAsync()
    {
        if (SelectedInstance is null)
        {
            StatusMessage = "Select an instance to scan for conflicts.";
            return;
        }

        ConflictReport = await _conflictDetector.ScanInstanceAsync(SelectedInstance);
        ActiveTabIndex = 1;
        StatusMessage = ConflictReport.Issues.Count == 0
            ? "No known metadata, dependency, shader, datapack, or Java issues detected."
            : $"Conflict scan finished: {ConflictReport.ErrorCount} confirmed error(s), {ConflictReport.WarningCount} suspected warning(s).";
    }

    [RelayCommand]
    private void PauseDownload(string id) => _downloadQueue.Pause(id);

    [RelayCommand]
    private void ResumeDownload(string id) => _downloadQueue.Resume(id);

    [RelayCommand]
    private void CancelDownload(string id) => _downloadQueue.Cancel(id);

    [RelayCommand]
    private void RetryDownload(string id) => _downloadQueue.Retry(id);

    [RelayCommand]
    private void ClearFinishedDownloads()
    {
        _downloadQueue.RemoveCompletedOrFailed();
        var activeIds = _downloadQueue.GetSnapshot().Select(i => i.Id).ToHashSet();
        for (int i = QueueItems.Count - 1; i >= 0; i--)
        {
            if (!activeIds.Contains(QueueItems[i].Id)) QueueItems.RemoveAt(i);
        }
    }

    private void OnQueueItemUpdated(DownloadQueueItem item)
    {
        var existing = QueueItems.FirstOrDefault(q => q.Id == item.Id);
        if (existing is null)
        {
            QueueItems.Insert(0, new DownloadQueueItemViewModel(item));
        }
        else
        {
            existing.SyncFrom(item);
        }

        if (item.Status == DownloadTaskStatus.Completed)
        {
            if (item.Category == ContentCategory.Modpacks &&
                item.DestinationPath.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(item.DestinationPath))
            {
                _ = ImportDownloadedMrpackAsync(item.DestinationPath);
            }
            else
            {
                _ = LoadInstalledAsync();
            }
        }

        bool anyDownloading = QueueItems.Any(q => q.Status is DownloadTaskStatus.Downloading or DownloadTaskStatus.Queued);
        MascotStateRequested?.Invoke(this, anyDownloading ? MascotState.Downloading : MascotState.Idle);
    }

    private async Task ImportDownloadedMrpackAsync(string path)
    {
        try
        {
            var created = await _platformService.ImportMrpackAsync(path);
            await RefreshContextAsync();
            SelectedInstance = Instances.FirstOrDefault(i => i.Id == created.Id) ?? SelectedInstance;
            InstancesChangedFromModpack?.Invoke(this, EventArgs.Empty);
            StatusMessage = $"Downloaded and imported modpack '{created.Name}'.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Downloaded .mrpack, but auto-import failed: {ex.Message}";
        }
    }
}
