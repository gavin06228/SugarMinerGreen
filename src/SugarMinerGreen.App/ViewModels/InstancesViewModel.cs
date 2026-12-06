using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SugarMinerGreen.App.Services;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.App.ViewModels;

public sealed record JavaChoiceItem(string? ExecutablePath, string DisplayLabel, JavaRuntimeInfo? Runtime);

public sealed partial class BackupItemViewModel : ObservableObject
{
    public BackupItemViewModel(InstanceBackupRecord record)
    {
        Record = record;
        SizeDisplay = record.SizeBytes >= 1024 * 1024
            ? $"{record.SizeBytes / (1024.0 * 1024.0):0.00} MB"
            : $"{Math.Max(1, record.SizeBytes / 1024.0):0.0} KB";
        TimestampDisplay = record.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        ScopeDisplay = record.Scope == BackupScope.WorldOnly ? "World (saves)" : "Full Instance";
    }

    public InstanceBackupRecord Record { get; }
    public string Id => Record.Id;
    public string ScopeDisplay { get; }
    public string SizeDisplay { get; }
    public string TimestampDisplay { get; }
    public string Notes => Record.Notes;
}

public sealed partial class InstancesViewModel : ObservableObject
{
    private readonly IInstanceService _instanceService;
    private readonly IBackupService _backupService;
    private readonly IJavaDetectorService _javaDetector;
    private readonly IHardwareDetectorService _hardwareDetector;
    private readonly IForbricCatalogService _forbricCatalog;
    private readonly IMojangManifestService _manifestService;
    private readonly ILocalizationService _localization;

    private HardwareInfo _hardware = new();
    private ForbricSupportInfo _forbricInfo = new(false, "https://github.com/Ray-T-r/Minecraft-Forbric-mod-loader", null, ["26.2"], 21, true, "Loading...");
    private IReadOnlyList<JavaRuntimeInfo> _detectedJavas = [];
    private bool _suppressEditSync;
    private Func<Task>? _pendingConfirmationAction;

    public InstancesViewModel(
        IInstanceService instanceService,
        IBackupService backupService,
        IJavaDetectorService javaDetector,
        IHardwareDetectorService hardwareDetector,
        IForbricCatalogService forbricCatalog,
        IMojangManifestService manifestService,
        ILocalizationService localization)
    {
        _instanceService = instanceService;
        _backupService = backupService;
        _javaDetector = javaDetector;
        _hardwareDetector = hardwareDetector;
        _forbricCatalog = forbricCatalog;
        _manifestService = manifestService;
        _localization = localization;

        foreach (var fallback in new[] { "26.3", "26.2", "1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.4", "1.18.2", "1.16.5" })
        {
            SuggestedMinecraftVersions.Add(fallback);
        }
    }

    public event EventHandler? InstancesChanged;

    public ObservableCollection<GameInstance> Instances { get; } = [];
    public ObservableCollection<JavaChoiceItem> JavaChoices { get; } = [];
    public ObservableCollection<BackupItemViewModel> Backups { get; } = [];
    public ObservableCollection<string> SuggestedMinecraftVersions { get; } = [];

    public IReadOnlyList<ModLoaderType> AvailableLoaders { get; } = Enum.GetValues<ModLoaderType>();
    public IReadOnlyList<PerformanceMode> AvailablePerformanceModes { get; } = Enum.GetValues<PerformanceMode>();

    [ObservableProperty]
    private GameInstance? _selectedInstance;

    [ObservableProperty]
    private bool _hasSelectedInstance;

    [ObservableProperty]
    private bool _hasNoInstances = true;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isStatusError;

    // Editable fields for selected instance
    [ObservableProperty]
    private string _editMinecraftVersion = string.Empty;

    [ObservableProperty]
    private ModLoaderType _editLoaderType;

    [ObservableProperty]
    private string _editLoaderVersion = string.Empty;

    [ObservableProperty]
    private PerformanceMode _editPerformanceMode = PerformanceMode.Compatibility;

    [ObservableProperty]
    private JavaChoiceItem? _selectedJavaChoice;

    [ObservableProperty]
    private bool _editUseAutoMemory = true;

    [ObservableProperty]
    private int _editMinMemoryMb = 1024;

    [ObservableProperty]
    private int _editMaxMemoryMb = 4096;

    [ObservableProperty]
    private int _memorySliderMax = 16384;

    [ObservableProperty]
    private string _editNotes = string.Empty;

    [ObservableProperty]
    private string _javaCompatibilityText = string.Empty;

    [ObservableProperty]
    private string _javaCompatibilityTone = "Ok";

    [ObservableProperty]
    private string _memoryValidationText = string.Empty;

    [ObservableProperty]
    private string _memoryValidationTone = "Safe";

    [ObservableProperty]
    private string _forbricStatusText = string.Empty;

    [ObservableProperty]
    private bool _isForbricBlocked;

    [ObservableProperty]
    private string _forbricGlobalSummary = string.Empty;

    // Create modal overlay
    [ObservableProperty]
    private bool _isCreateOverlayOpen;

    [ObservableProperty]
    private string _newName = "My Survival World";

    [ObservableProperty]
    private string _newMinecraftVersion = "1.21.4";

    [ObservableProperty]
    private ModLoaderType _newLoaderType = ModLoaderType.Vanilla;

    [ObservableProperty]
    private string _newLoaderVersion = string.Empty;

    [ObservableProperty]
    private PerformanceMode _newPerformanceMode = PerformanceMode.Compatibility;

    [ObservableProperty]
    private bool _newUseAutoMemory = true;

    [ObservableProperty]
    private string _newForbricValidationText = string.Empty;

    [ObservableProperty]
    private bool _isNewForbricBlocked;

    // Rename overlay
    [ObservableProperty]
    private bool _isRenameOverlayOpen;

    [ObservableProperty]
    private string _renameInput = string.Empty;

    // Confirmation overlay (Delete / Restore)
    [ObservableProperty]
    private bool _isConfirmOverlayOpen;

    [ObservableProperty]
    private string _confirmTitle = string.Empty;

    [ObservableProperty]
    private string _confirmMessage = string.Empty;

    public async Task InitializeAsync()
    {
        await RefreshEnvironmentAndInstancesAsync(refreshForbricOnline: true);
    }

    public async Task RefreshEnvironmentAndInstancesAsync(bool refreshForbricOnline = false)
    {
        _hardware = await _hardwareDetector.DetectAsync();
        MemorySliderMax = Math.Max(4096, (int)_hardware.TotalMemoryMb);

        _detectedJavas = await _javaDetector.DetectAllAsync();
        RebuildJavaChoices();

        _forbricInfo = await _forbricCatalog.GetSupportInfoAsync(forceRefresh: refreshForbricOnline);
        ForbricGlobalSummary = _forbricInfo.SummaryText;

        try
        {
            var officialVersions = await _manifestService.GetVersionsAsync(includeSnapshots: false, forceRefresh: false);
            if (officialVersions.Count > 0)
            {
                SuggestedMinecraftVersions.Clear();
                foreach (var v in officialVersions.Take(60))
                {
                    SuggestedMinecraftVersions.Add(v.Id);
                }
            }
        }
        catch
        {
            // Keep offline fallback versions when network is unavailable
        }

        await ReloadInstancesAsync(keepSelectionId: SelectedInstance?.Id);
    }

    private void RebuildJavaChoices()
    {
        var previousPath = SelectedJavaChoice?.ExecutablePath;
        JavaChoices.Clear();
        JavaChoices.Add(new JavaChoiceItem(null, _localization.GetString("Instances_JavaAutoOption"), null));
        foreach (var java in _detectedJavas)
        {
            JavaChoices.Add(new JavaChoiceItem(java.ExecutablePath, java.DisplayLabel, java));
        }

        SelectedJavaChoice = JavaChoices.FirstOrDefault(c =>
            string.Equals(c.ExecutablePath, previousPath, StringComparison.OrdinalIgnoreCase))
            ?? JavaChoices.FirstOrDefault();
    }

    private async Task ReloadInstancesAsync(string? keepSelectionId = null)
    {
        var list = await _instanceService.GetAllAsync();
        Instances.Clear();
        foreach (var item in list)
        {
            Instances.Add(item);
        }

        HasNoInstances = Instances.Count == 0;
        SelectedInstance = Instances.FirstOrDefault(i => i.Id == keepSelectionId) ?? Instances.FirstOrDefault();
        InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedInstanceChanged(GameInstance? value)
    {
        HasSelectedInstance = value is not null;
        if (value is null)
        {
            Backups.Clear();
            return;
        }

        LoadEditorFromInstance(value);
        _ = LoadBackupsAsync(value.Id);
    }

    private void LoadEditorFromInstance(GameInstance instance)
    {
        _suppressEditSync = true;
        try
        {
            EditMinecraftVersion = instance.MinecraftVersion;
            EditLoaderType = instance.LoaderType;
            EditLoaderVersion = instance.LoaderVersion ?? string.Empty;
            EditPerformanceMode = instance.PerformanceMode;
            EditUseAutoMemory = instance.UseAutoMemory;
            EditMinMemoryMb = instance.MinMemoryMb;
            EditMaxMemoryMb = instance.MaxMemoryMb;
            EditNotes = instance.Notes;

            SelectedJavaChoice = JavaChoices.FirstOrDefault(c =>
                string.Equals(c.ExecutablePath, instance.PreferredJavaPath, StringComparison.OrdinalIgnoreCase))
                ?? JavaChoices.FirstOrDefault();

            if (EditUseAutoMemory)
            {
                ApplyRecommendedMemoryToEditor();
            }
        }
        finally
        {
            _suppressEditSync = false;
        }

        EvaluateEditorDiagnostics();
    }

    partial void OnEditMinecraftVersionChanged(string value)
    {
        if (!_suppressEditSync) EvaluateEditorDiagnostics();
    }

    partial void OnEditLoaderTypeChanged(ModLoaderType value)
    {
        if (_suppressEditSync) return;
        if (EditUseAutoMemory) ApplyRecommendedMemoryToEditor();
        EvaluateEditorDiagnostics();
    }

    partial void OnSelectedJavaChoiceChanged(JavaChoiceItem? value)
    {
        if (!_suppressEditSync) EvaluateEditorDiagnostics();
    }

    partial void OnEditUseAutoMemoryChanged(bool value)
    {
        if (_suppressEditSync) return;
        if (value) ApplyRecommendedMemoryToEditor();
        EvaluateEditorDiagnostics();
    }

    partial void OnEditMinMemoryMbChanged(int value)
    {
        if (_suppressEditSync) return;
        if (EditMinMemoryMb > EditMaxMemoryMb) EditMaxMemoryMb = EditMinMemoryMb;
        EvaluateEditorDiagnostics();
    }

    partial void OnEditMaxMemoryMbChanged(int value)
    {
        if (_suppressEditSync) return;
        if (EditMaxMemoryMb < EditMinMemoryMb) EditMinMemoryMb = EditMaxMemoryMb;
        EvaluateEditorDiagnostics();
    }

    partial void OnNewMinecraftVersionChanged(string value) => ValidateNewInstanceForbric();
    partial void OnNewLoaderTypeChanged(ModLoaderType value) => ValidateNewInstanceForbric();

    private void ApplyRecommendedMemoryToEditor()
    {
        var rec = _hardwareDetector.CalculateMemoryRecommendation(_hardware, EditLoaderType);
        _suppressEditSync = true;
        EditMinMemoryMb = rec.RecommendedMinMb;
        EditMaxMemoryMb = rec.RecommendedMaxMb;
        _suppressEditSync = false;
    }

    private void EvaluateEditorDiagnostics()
    {
        var probe = new GameInstance
        {
            Id = SelectedInstance?.Id ?? string.Empty,
            Name = SelectedInstance?.Name ?? string.Empty,
            MinecraftVersion = EditMinecraftVersion,
            LoaderType = EditLoaderType,
            OfficialJavaMajorVersion = SelectedInstance?.OfficialJavaMajorVersion,
            PreferredJavaPath = SelectedJavaChoice?.ExecutablePath,
            MaxMemoryMb = EditMaxMemoryMb
        };

        var effectiveJava = SelectedJavaChoice?.Runtime ?? _javaDetector.SelectBestJava(probe, _detectedJavas);
        var javaResult = _javaDetector.EvaluateCompatibility(probe, effectiveJava);
        JavaCompatibilityText = javaResult.DetailText;
        JavaCompatibilityTone = javaResult.Severity.ToString();

        var memResult = _hardwareDetector.ValidateManualMemory(EditMinMemoryMb, EditMaxMemoryMb, _hardware, effectiveJava);
        MemoryValidationText = $"{memResult.DetailText} (System RAM: {_hardware.TotalMemoryMb} MB)";
        MemoryValidationTone = memResult.Level.ToString();

        if (EditLoaderType == ModLoaderType.Forbric)
        {
            var forbricCheck = _forbricCatalog.CheckCompatibility(EditMinecraftVersion, _forbricInfo);
            IsForbricBlocked = !forbricCheck.IsAllowed;
            ForbricStatusText = forbricCheck.DetailText;
        }
        else
        {
            IsForbricBlocked = false;
            ForbricStatusText = string.Empty;
        }
    }

    private void ValidateNewInstanceForbric()
    {
        if (NewLoaderType == ModLoaderType.Forbric)
        {
            var check = _forbricCatalog.CheckCompatibility(NewMinecraftVersion, _forbricInfo);
            IsNewForbricBlocked = !check.IsAllowed;
            NewForbricValidationText = check.DetailText;
        }
        else
        {
            IsNewForbricBlocked = false;
            NewForbricValidationText = string.Empty;
        }
    }

    [RelayCommand]
    private void OpenCreateOverlay()
    {
        NewName = $"Minecraft {Instances.Count + 1}";
        NewMinecraftVersion = "1.21.4";
        NewLoaderType = ModLoaderType.Vanilla;
        NewLoaderVersion = string.Empty;
        NewPerformanceMode = PerformanceMode.Compatibility;
        NewUseAutoMemory = true;
        ValidateNewInstanceForbric();
        IsCreateOverlayOpen = true;
    }

    [RelayCommand]
    private void CancelCreateOverlay() => IsCreateOverlayOpen = false;

    [RelayCommand]
    private async Task ConfirmCreateAsync()
    {
        try
        {
            var rec = _hardwareDetector.CalculateMemoryRecommendation(_hardware, NewLoaderType);
            var created = await _instanceService.CreateAsync(new CreateInstanceRequest(
                Name: NewName,
                MinecraftVersion: NewMinecraftVersion,
                LoaderType: NewLoaderType,
                LoaderVersion: NewLoaderVersion,
                UseAutoMemory: NewUseAutoMemory,
                MinMemoryMb: rec.RecommendedMinMb,
                MaxMemoryMb: rec.RecommendedMaxMb,
                PerformanceMode: NewPerformanceMode));

            IsCreateOverlayOpen = false;
            await ReloadInstancesAsync(keepSelectionId: created.Id);
            SetStatus($"Created instance '{created.Name}'.", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private async Task SaveSelectedInstanceAsync()
    {
        if (SelectedInstance is null) return;

        try
        {
            SelectedInstance.MinecraftVersion = EditMinecraftVersion.Trim();
            SelectedInstance.LoaderType = EditLoaderType;
            SelectedInstance.LoaderVersion = string.IsNullOrWhiteSpace(EditLoaderVersion) ? null : EditLoaderVersion.Trim();
            SelectedInstance.PerformanceMode = EditPerformanceMode;
            SelectedInstance.PreferredJavaPath = SelectedJavaChoice?.ExecutablePath;
            SelectedInstance.UseAutoMemory = EditUseAutoMemory;
            SelectedInstance.MinMemoryMb = EditMinMemoryMb;
            SelectedInstance.MaxMemoryMb = EditMaxMemoryMb;
            SelectedInstance.Notes = EditNotes;

            await _instanceService.UpdateAsync(SelectedInstance);
            await ReloadInstancesAsync(keepSelectionId: SelectedInstance.Id);
            SetStatus($"Saved settings for '{SelectedInstance.Name}'.", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private void OpenRenameOverlay()
    {
        if (SelectedInstance is null) return;
        RenameInput = SelectedInstance.Name;
        IsRenameOverlayOpen = true;
    }

    [RelayCommand]
    private void CancelRenameOverlay() => IsRenameOverlayOpen = false;

    [RelayCommand]
    private async Task ConfirmRenameAsync()
    {
        if (SelectedInstance is null) return;
        try
        {
            var updated = await _instanceService.RenameAsync(SelectedInstance.Id, RenameInput);
            IsRenameOverlayOpen = false;
            await ReloadInstancesAsync(keepSelectionId: updated.Id);
            SetStatus($"Renamed instance to '{updated.Name}'.", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private async Task CloneSelectedAsync()
    {
        if (SelectedInstance is null) return;
        try
        {
            var cloned = await _instanceService.CloneAsync(SelectedInstance.Id);
            await ReloadInstancesAsync(keepSelectionId: cloned.Id);
            SetStatus($"Cloned instance as '{cloned.Name}'.", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private void OpenSelectedFolder()
    {
        if (SelectedInstance is null) return;
        var dir = _instanceService.GetInstanceDirectory(SelectedInstance.Id);
        System.IO.Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    [RelayCommand]
    private async Task ExportSelectedAsync()
    {
        if (SelectedInstance is null) return;

        var dialog = new SaveFileDialog
        {
            Title = "Export Instance Archive",
            Filter = "ZIP Archive (*.zip)|*.zip",
            FileName = $"{SelectedInstance.Name}-{SelectedInstance.MinecraftVersion}.zip"
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        try
        {
            await _instanceService.ExportAsync(SelectedInstance.Id, dialog.FileName);
            SetStatus($"Exported '{SelectedInstance.Name}' to {System.IO.Path.GetFileName(dialog.FileName)}.", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private void RequestDeleteSelected()
    {
        if (SelectedInstance is null) return;
        var target = SelectedInstance;
        ConfirmTitle = "Confirm Delete Instance";
        ConfirmMessage = $"Are you sure you want to permanently delete '{target.Name}' and all files in its instance directory? Make sure important worlds are backed up first.";
        _pendingConfirmationAction = async () =>
        {
            await _instanceService.DeleteAsync(target.Id, deleteFiles: true);
            await ReloadInstancesAsync();
            SetStatus($"Deleted instance '{target.Name}'.", isError: false);
        };
        IsConfirmOverlayOpen = true;
    }

    [RelayCommand]
    private async Task CreateFullBackupAsync() => await CreateBackupCoreAsync(BackupScope.FullInstance);

    [RelayCommand]
    private async Task CreateWorldBackupAsync() => await CreateBackupCoreAsync(BackupScope.WorldOnly);

    private async Task CreateBackupCoreAsync(BackupScope scope)
    {
        if (SelectedInstance is null) return;
        try
        {
            var record = await _backupService.CreateBackupAsync(
                SelectedInstance.Id,
                scope,
                BackupTriggerType.Manual,
                notes: $"Manual {scope} backup");
            await LoadBackupsAsync(SelectedInstance.Id);
            SetStatus($"Backup created: {System.IO.Path.GetFileName(record.ArchivePath)}", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private void RequestRestoreBackup(string backupId)
    {
        var backup = Backups.FirstOrDefault(b => b.Id == backupId);
        if (backup is null || SelectedInstance is null) return;

        var instanceId = SelectedInstance.Id;
        ConfirmTitle = "Confirm Restore Backup";
        ConfirmMessage = $"Restoring '{backup.ScopeDisplay}' backup ({backup.TimestampDisplay}) will overwrite current files in '{SelectedInstance.Name}'. To avoid losing your only save, create a backup first if unsure. Continue?";
        _pendingConfirmationAction = async () =>
        {
            await _backupService.RestoreBackupAsync(backup.Id);
            await ReloadInstancesAsync(keepSelectionId: instanceId);
            SetStatus($"Restored backup from {backup.TimestampDisplay}.", isError: false);
        };
        IsConfirmOverlayOpen = true;
    }

    [RelayCommand]
    private async Task DeleteBackupAsync(string backupId)
    {
        if (SelectedInstance is null) return;
        try
        {
            await _backupService.DeleteBackupAsync(backupId);
            await LoadBackupsAsync(SelectedInstance.Id);
            SetStatus("Backup deleted.", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private async Task ConfirmPendingActionAsync()
    {
        IsConfirmOverlayOpen = false;
        var action = _pendingConfirmationAction;
        _pendingConfirmationAction = null;
        if (action is null) return;

        try
        {
            await action();
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private void CancelPendingAction()
    {
        _pendingConfirmationAction = null;
        IsConfirmOverlayOpen = false;
    }

    [RelayCommand]
    private async Task RefreshForbricAsync()
    {
        _forbricInfo = await _forbricCatalog.GetSupportInfoAsync(forceRefresh: true);
        ForbricGlobalSummary = _forbricInfo.SummaryText;
        EvaluateEditorDiagnostics();
        ValidateNewInstanceForbric();
    }

    private async Task LoadBackupsAsync(string instanceId)
    {
        var list = await _backupService.GetBackupsForInstanceAsync(instanceId);
        Backups.Clear();
        foreach (var item in list)
        {
            Backups.Add(new BackupItemViewModel(item));
        }
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        IsStatusError = isError;
    }
}
