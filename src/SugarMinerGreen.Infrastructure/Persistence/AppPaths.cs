using SugarMinerGreen.Core.Interfaces;

namespace SugarMinerGreen.Infrastructure.Persistence;

/// <summary>
/// Resolves per-user or portable data storage directories for SugarMiner Green.
/// </summary>
public sealed class AppPaths : IAppPaths
{
    public AppPaths(string? customDataRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(customDataRoot))
        {
            DataDirectory = Path.GetFullPath(customDataRoot);
        }
        else
        {
            var portableDir = Path.Combine(AppContext.BaseDirectory, "PortableData");
            if (Directory.Exists(portableDir))
            {
                DataDirectory = portableDir;
            }
            else
            {
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                DataDirectory = Path.Combine(localAppData, "SugarMinerGreen");
            }
        }

        DatabasePath = Path.Combine(DataDirectory, "sugarmine.db");
        WallpapersDirectory = Path.Combine(DataDirectory, "wallpapers");
        InstancesDirectory = Path.Combine(DataDirectory, "instances");
        BackupsDirectory = Path.Combine(DataDirectory, "backups");
        SharedDirectory = Path.Combine(DataDirectory, "shared");
    }

    public string DataDirectory { get; }
    public string DatabasePath { get; }
    public string WallpapersDirectory { get; }
    public string InstancesDirectory { get; }
    public string BackupsDirectory { get; }
    public string SharedDirectory { get; }

    public void EnsureDirectoriesCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(WallpapersDirectory);
        Directory.CreateDirectory(InstancesDirectory);
        Directory.CreateDirectory(BackupsDirectory);
        Directory.CreateDirectory(SharedDirectory);
    }
}
