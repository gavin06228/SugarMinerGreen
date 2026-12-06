using System.IO.Compression;
using System.Text.Json;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Instances;

/// <summary>
/// Manages isolated Minecraft instance directories, metadata, cloning, renaming, and ZIP export.
/// </summary>
public sealed class InstanceService : IInstanceService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly IAppPaths _paths;
    private readonly IInstanceRepository _repository;
    private readonly IForbricCatalogService _forbricCatalog;

    public InstanceService(
        IAppPaths paths,
        IInstanceRepository repository,
        IForbricCatalogService forbricCatalog)
    {
        _paths = paths;
        _repository = repository;
        _forbricCatalog = forbricCatalog;
    }

    public string GetInstanceDirectory(string instanceId) =>
        Path.Combine(_paths.InstancesDirectory, instanceId);

    public Task<IReadOnlyList<GameInstance>> GetAllAsync(CancellationToken cancellationToken = default) =>
        _repository.GetAllAsync(cancellationToken);

    public async Task<GameInstance> CreateAsync(CreateInstanceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Instance name cannot be empty.", nameof(request));
        }

        var mcVersion = request.MinecraftVersion.Trim();
        if (string.IsNullOrWhiteSpace(mcVersion))
        {
            throw new ArgumentException("Minecraft version cannot be empty.", nameof(request));
        }

        if (request.LoaderType == ModLoaderType.Forbric)
        {
            var supportInfo = await _forbricCatalog.GetSupportInfoAsync(cancellationToken: cancellationToken);
            var check = _forbricCatalog.CheckCompatibility(mcVersion, supportInfo);
            if (!check.IsAllowed)
            {
                throw new InvalidOperationException(check.DetailText);
            }
        }

        var now = DateTimeOffset.UtcNow;
        var instance = new GameInstance
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            MinecraftVersion = mcVersion,
            LoaderType = request.LoaderType,
            LoaderVersion = string.IsNullOrWhiteSpace(request.LoaderVersion) ? null : request.LoaderVersion.Trim(),
            PreferredJavaPath = string.IsNullOrWhiteSpace(request.PreferredJavaPath) ? null : request.PreferredJavaPath.Trim(),
            UseAutoMemory = request.UseAutoMemory,
            MinMemoryMb = Math.Max(512, request.MinMemoryMb),
            MaxMemoryMb = Math.Max(Math.Max(512, request.MinMemoryMb), request.MaxMemoryMb),
            PerformanceMode = request.PerformanceMode,
            Notes = request.Notes?.Trim() ?? string.Empty,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        EnsureInstanceStructure(instance);
        await _repository.SaveAsync(instance, cancellationToken);
        return instance;
    }

    public async Task<GameInstance> RenameAsync(string instanceId, string newName, CancellationToken cancellationToken = default)
    {
        var trimmed = (newName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new ArgumentException("New instance name cannot be empty.", nameof(newName));
        }

        var existing = await _repository.GetByIdAsync(instanceId, cancellationToken)
            ?? throw new KeyNotFoundException($"Instance '{instanceId}' not found.");

        existing.Name = trimmed;
        existing.UpdatedAtUtc = DateTimeOffset.UtcNow;

        EnsureInstanceStructure(existing);
        await _repository.SaveAsync(existing, cancellationToken);
        return existing;
    }

    public async Task<GameInstance> CloneAsync(string instanceId, string? newName = null, CancellationToken cancellationToken = default)
    {
        var source = await _repository.GetByIdAsync(instanceId, cancellationToken)
            ?? throw new KeyNotFoundException($"Instance '{instanceId}' not found.");

        var all = await _repository.GetAllAsync(cancellationToken);
        var existingNames = new HashSet<string>(all.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);

        var candidateName = string.IsNullOrWhiteSpace(newName) ? $"{source.Name} (Copy)" : newName.Trim();
        int suffix = 2;
        while (existingNames.Contains(candidateName))
        {
            candidateName = $"{source.Name} (Copy {suffix++})";
        }

        var cloned = source.CloneWith(Guid.NewGuid().ToString("N"), candidateName);
        var sourceDir = GetInstanceDirectory(source.Id);
        var destDir = GetInstanceDirectory(cloned.Id);

        if (Directory.Exists(sourceDir))
        {
            await Task.Run(() => CopyDirectoryRecursive(sourceDir, destDir), cancellationToken);
        }

        EnsureInstanceStructure(cloned);
        await _repository.SaveAsync(cloned, cancellationToken);
        return cloned;
    }

    public async Task UpdateAsync(GameInstance instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);

        if (instance.LoaderType == ModLoaderType.Forbric)
        {
            var supportInfo = await _forbricCatalog.GetSupportInfoAsync(cancellationToken: cancellationToken);
            var check = _forbricCatalog.CheckCompatibility(instance.MinecraftVersion, supportInfo);
            if (!check.IsAllowed)
            {
                throw new InvalidOperationException(check.DetailText);
            }
        }

        instance.MinMemoryMb = Math.Max(512, instance.MinMemoryMb);
        instance.MaxMemoryMb = Math.Max(instance.MinMemoryMb, instance.MaxMemoryMb);
        instance.UpdatedAtUtc = DateTimeOffset.UtcNow;

        EnsureInstanceStructure(instance);
        await _repository.SaveAsync(instance, cancellationToken);
    }

    public async Task DeleteAsync(string instanceId, bool deleteFiles, CancellationToken cancellationToken = default)
    {
        await _repository.DeleteAsync(instanceId, cancellationToken);

        if (deleteFiles)
        {
            var dir = GetInstanceDirectory(instanceId);
            if (Directory.Exists(dir))
            {
                await Task.Run(() => Directory.Delete(dir, recursive: true), cancellationToken);
            }
        }
    }

    public async Task ExportAsync(string instanceId, string destinationZipPath, CancellationToken cancellationToken = default)
    {
        var instance = await _repository.GetByIdAsync(instanceId, cancellationToken)
            ?? throw new KeyNotFoundException($"Instance '{instanceId}' not found.");

        EnsureInstanceStructure(instance);

        var parentDir = Path.GetDirectoryName(Path.GetFullPath(destinationZipPath));
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        if (File.Exists(destinationZipPath))
        {
            File.Delete(destinationZipPath);
        }

        var instanceDir = GetInstanceDirectory(instance.Id);
        await Task.Run(() => ZipFile.CreateFromDirectory(instanceDir, destinationZipPath, CompressionLevel.Optimal, includeBaseDirectory: false), cancellationToken);
    }

    public void EnsureInstanceStructure(GameInstance instance)
    {
        var dir = GetInstanceDirectory(instance.Id);
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "mods"));
        Directory.CreateDirectory(Path.Combine(dir, "saves"));
        Directory.CreateDirectory(Path.Combine(dir, "resourcepacks"));
        Directory.CreateDirectory(Path.Combine(dir, "shaderpacks"));
        Directory.CreateDirectory(Path.Combine(dir, "datapacks"));
        Directory.CreateDirectory(Path.Combine(dir, "config"));
        Directory.CreateDirectory(Path.Combine(dir, "logs"));

        var manifestPath = Path.Combine(dir, "sugarmine-instance.json");
        var json = JsonSerializer.Serialize(instance, JsonOptions);
        File.WriteAllText(manifestPath, json);
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            var destSub = Path.Combine(destDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSub);
        }
    }
}
