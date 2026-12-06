using System.Net.Http;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using SugarMinerGreen.App.Services;
using SugarMinerGreen.App.ViewModels;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;
using SugarMinerGreen.Infrastructure.Auth;
using SugarMinerGreen.Infrastructure.Backup;
using SugarMinerGreen.Infrastructure.Diagnostics;
using SugarMinerGreen.Infrastructure.Instances;
using SugarMinerGreen.Infrastructure.Loaders;
using SugarMinerGreen.Infrastructure.Minecraft;
using SugarMinerGreen.Infrastructure.Notifications;
using SugarMinerGreen.Infrastructure.Persistence;
using SugarMinerGreen.Infrastructure.Platforms;
using SugarMinerGreen.Infrastructure.Security;
using SugarMinerGreen.Infrastructure.SystemDetection;
using SugarMinerGreen.Infrastructure.Updates;
using SugarMinerGreen.Infrastructure.Wallpapers;

namespace SugarMinerGreen.App;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var paths = new AppPaths();
        paths.EnsureDirectoriesCreated();

        ISettingsRepository settingsRepository = new SqliteSettingsRepository(paths);
        var initialSettings = await settingsRepository.LoadAsync();

        var localizationService = new LocalizationService();
        localizationService.ApplyLanguage(initialSettings.Language);

        var services = new ServiceCollection();
        services.AddSingleton<IAppPaths>(paths);
        services.AddSingleton(settingsRepository);
        services.AddSingleton<IWallpaperStorageService, WallpaperStorageService>();
        services.AddSingleton<ILocalizationService>(localizationService);
        services.AddSingleton(initialSettings);

        services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(20) });
        services.AddSingleton<ISecretProtector, DpapiSecretProtector>();
        services.AddSingleton<INotificationService>(sp =>
            new NotificationService(sp.GetRequiredService<IAppPaths>(), initialSettings.DoNotDisturb));

        services.AddSingleton<IJavaDetectorService, JavaDetectorService>();
        services.AddSingleton<IHardwareDetectorService, HardwareDetectorService>();
        services.AddSingleton<IForbricCatalogService, ForbricCatalogService>();
        services.AddSingleton<IInstanceRepository, SqliteInstanceRepository>();
        services.AddSingleton<IBackupRepository, SqliteBackupRepository>();
        services.AddSingleton<IInstanceService, InstanceService>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IBackupPolicyService, BackupPolicyService>();

        services.AddSingleton<IAccountRepository, SqliteAccountRepository>();
        services.AddSingleton<IAuthService, AuthService>();

        services.AddSingleton<IMojangManifestService, MojangManifestService>();
        services.AddSingleton<IModLoaderInstallerService, ModLoaderInstallerService>();
        services.AddSingleton<ICrashAnalyzerService, CrashAnalyzerService>();
        services.AddSingleton<IGameLauncherService, GameLauncherService>();

        services.AddSingleton<IModPlatformService, ModPlatformService>();
        services.AddSingleton<IDownloadQueueService, DownloadQueueService>();
        services.AddSingleton<IConflictDetectorService, ConflictDetectorService>();
        services.AddSingleton<IAppUpdateService, AppUpdateService>();

        services.AddSingleton<PlayViewModel>();
        services.AddSingleton<InstancesViewModel>();
        services.AddSingleton<NewsViewModel>();
        services.AddSingleton<ModsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();

        _serviceProvider = services.BuildServiceProvider();

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }
}
