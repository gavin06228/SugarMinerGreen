using System.Globalization;
using Microsoft.Data.Sqlite;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Persistence;

public sealed class SqliteInstanceRepository : IInstanceRepository
{
    private readonly SqliteDatabaseInitializer _initializer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public SqliteInstanceRepository(IAppPaths paths)
    {
        _initializer = new SqliteDatabaseInitializer(paths.DatabasePath);
    }

    public async Task<IReadOnlyList<GameInstance>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        var items = new List<GameInstance>();
        await using var conn = new SqliteConnection(_initializer.ConnectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Name, MinecraftVersion, LoaderType, LoaderVersion,
                   OfficialJavaMajorVersion, PreferredJavaPath, UseAutoMemory,
                   MinMemoryMb, MaxMemoryMb, PerformanceMode, Notes,
                   CreatedAtUtc, UpdatedAtUtc, LastPlayedAtUtc
            FROM GameInstances
            ORDER BY UpdatedAtUtc DESC;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(MapRow(reader));
        }

        return items;
    }

    public async Task<GameInstance?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        await using var conn = new SqliteConnection(_initializer.ConnectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Name, MinecraftVersion, LoaderType, LoaderVersion,
                   OfficialJavaMajorVersion, PreferredJavaPath, UseAutoMemory,
                   MinMemoryMb, MaxMemoryMb, PerformanceMode, Notes,
                   CreatedAtUtc, UpdatedAtUtc, LastPlayedAtUtc
            FROM GameInstances
            WHERE Id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? MapRow(reader) : null;
    }

    public async Task SaveAsync(GameInstance instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        await EnsureInitializedAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO GameInstances (
                    Id, Name, MinecraftVersion, LoaderType, LoaderVersion,
                    OfficialJavaMajorVersion, PreferredJavaPath, UseAutoMemory,
                    MinMemoryMb, MaxMemoryMb, PerformanceMode, Notes,
                    CreatedAtUtc, UpdatedAtUtc, LastPlayedAtUtc)
                VALUES (
                    $id, $name, $mcVersion, $loaderType, $loaderVersion,
                    $officialJava, $preferredJava, $useAutoMemory,
                    $minMem, $maxMem, $perfMode, $notes,
                    $createdAt, $updatedAt, $lastPlayedAt)
                ON CONFLICT(Id) DO UPDATE SET
                    Name = excluded.Name,
                    MinecraftVersion = excluded.MinecraftVersion,
                    LoaderType = excluded.LoaderType,
                    LoaderVersion = excluded.LoaderVersion,
                    OfficialJavaMajorVersion = excluded.OfficialJavaMajorVersion,
                    PreferredJavaPath = excluded.PreferredJavaPath,
                    UseAutoMemory = excluded.UseAutoMemory,
                    MinMemoryMb = excluded.MinMemoryMb,
                    MaxMemoryMb = excluded.MaxMemoryMb,
                    PerformanceMode = excluded.PerformanceMode,
                    Notes = excluded.Notes,
                    UpdatedAtUtc = excluded.UpdatedAtUtc,
                    LastPlayedAtUtc = excluded.LastPlayedAtUtc;
                """;

            cmd.Parameters.AddWithValue("$id", instance.Id);
            cmd.Parameters.AddWithValue("$name", instance.Name);
            cmd.Parameters.AddWithValue("$mcVersion", instance.MinecraftVersion);
            cmd.Parameters.AddWithValue("$loaderType", instance.LoaderType.ToString());
            cmd.Parameters.AddWithValue("$loaderVersion", (object?)instance.LoaderVersion ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$officialJava", (object?)instance.OfficialJavaMajorVersion ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$preferredJava", (object?)instance.PreferredJavaPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$useAutoMemory", instance.UseAutoMemory ? 1 : 0);
            cmd.Parameters.AddWithValue("$minMem", instance.MinMemoryMb);
            cmd.Parameters.AddWithValue("$maxMem", instance.MaxMemoryMb);
            cmd.Parameters.AddWithValue("$perfMode", instance.PerformanceMode.ToString());
            cmd.Parameters.AddWithValue("$notes", instance.Notes ?? string.Empty);
            cmd.Parameters.AddWithValue("$createdAt", instance.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$updatedAt", instance.UpdatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$lastPlayedAt",
                instance.LastPlayedAtUtc.HasValue
                    ? instance.LastPlayedAtUtc.Value.ToString("O", CultureInfo.InvariantCulture)
                    : DBNull.Value);

            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM GameInstances WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static GameInstance MapRow(SqliteDataReader reader)
    {
        return new GameInstance
        {
            Id = reader.GetString(0),
            Name = reader.GetString(1),
            MinecraftVersion = reader.GetString(2),
            LoaderType = Enum.TryParse<ModLoaderType>(reader.GetString(3), true, out var loader) ? loader : ModLoaderType.Vanilla,
            LoaderVersion = reader.IsDBNull(4) ? null : reader.GetString(4),
            OfficialJavaMajorVersion = reader.IsDBNull(5) ? null : reader.GetInt32(5),
            PreferredJavaPath = reader.IsDBNull(6) ? null : reader.GetString(6),
            UseAutoMemory = reader.GetInt32(7) == 1,
            MinMemoryMb = reader.GetInt32(8),
            MaxMemoryMb = reader.GetInt32(9),
            PerformanceMode = Enum.TryParse<PerformanceMode>(reader.GetString(10), true, out var perf) ? perf : PerformanceMode.Compatibility,
            Notes = reader.GetString(11),
            CreatedAtUtc = DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture),
            UpdatedAtUtc = DateTimeOffset.Parse(reader.GetString(13), CultureInfo.InvariantCulture),
            LastPlayedAtUtc = reader.IsDBNull(14) ? null : DateTimeOffset.Parse(reader.GetString(14), CultureInfo.InvariantCulture)
        };
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized) return;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_initialized)
            {
                await _initializer.InitializeAsync(cancellationToken);
                _initialized = true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
