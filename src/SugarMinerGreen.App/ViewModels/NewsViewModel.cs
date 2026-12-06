using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.App.ViewModels;

public sealed partial class NewsViewModel : ObservableObject
{
    private readonly IMojangManifestService _manifestService;

    public NewsViewModel(IMojangManifestService manifestService)
    {
        _manifestService = manifestService;
    }

    public ObservableCollection<MinecraftVersionSummary> Versions { get; } = [];

    [ObservableProperty]
    private bool _includeSnapshots;

    [ObservableProperty]
    private string _statusMessage = "Loading official Mojang release feed...";

    public async Task InitializeAsync() => await RefreshFeedAsync(forceRefresh: false);

    partial void OnIncludeSnapshotsChanged(bool value) => _ = RefreshFeedAsync(forceRefresh: false);

    [RelayCommand]
    private Task RefreshAsync() => RefreshFeedAsync(forceRefresh: true);

    private async Task RefreshFeedAsync(bool forceRefresh)
    {
        try
        {
            StatusMessage = "Fetching Mojang official version manifest...";
            var list = await _manifestService.GetVersionsAsync(IncludeSnapshots, forceRefresh);
            Versions.Clear();
            foreach (var item in list.Take(40))
            {
                Versions.Add(item);
            }
            StatusMessage = $"Loaded {Versions.Count} official Mojang entries from piston-meta.mojang.com.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Unable to reach Mojang feed: {ex.Message}";
        }
    }
}
