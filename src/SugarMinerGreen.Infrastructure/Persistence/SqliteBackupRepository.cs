using System.Globalization;
using Microsoft.Data.Sqlite;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Persistence;

public sealed class SqliteBackupRepository : IBackupRepository
{
    private readonly SqliteDatabaseInitializer _initializer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public SqliteBackupRepository(IAppPaths paths)
    {
        _initializer = new SqliteDatabaseInitializer(paths.DatabasePath);
    }

    public async Task<IReadOnlyList<InstanceBackupRecord>> GetByInstanceIdAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        var items = new List<InstanceBackupRecord>();
        await using var conn = new SqliteConnection(_initializer.ConnectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, InstanceId, InstanceName, Scope, TriggerType, ArchivePath, SizeBytes, CreatedAtUtc, Notes
            FROM InstanceBackups
            WHERE InstanceId = $instanceId
            ORDER BY CreatedAtUtc DESC;
            """;
        cmd.Parameters.AddWithValue("$instanceId", instanceId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(MapRow(reader));
        }

        return items;
    }

    public async Task<InstanceBackupRecord?> GetByIdAsync(string backupId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        await using var conn = new SqliteConnection(_initializer.ConnectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, InstanceId, InstanceName, Scope, TriggerType, ArchivePath, SizeBytes, CreatedAtUtc, Notes
            FROM InstanceBackups
            WHERE Id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", backupId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? MapRow(reader) : null;
    }

    public async Task SaveAsync(InstanceBackupRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await EnsureInitializedAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR REPLACE INTO InstanceBackups (
                    Id, InstanceId, InstanceName, Scope, TriggerType, ArchivePath, SizeBytes, CreatedAtUtc, Notes)
                VALUES (
                    $id, $instanceId, $instanceName, $scope, $trigger, $archivePath, $sizeBytes, $createdAt, $notes);
                """;
            cmd.Parameters.AddWithValue("$id", record.Id);
            cmd.Parameters.AddWithValue("$instanceId", record.InstanceId);
            cmd.Parameters.AddWithValue("$instanceName", record.InstanceName);
            cmd.Parameters.AddWithValue("$scope", record.Scope.ToString());
            cmd.Parameters.AddWithValue("$trigger", record.TriggerType.ToString());
            cmd.Parameters.AddWithValue("$archivePath", record.ArchivePath);
            cmd.Parameters.AddWithValue("$sizeBytes", record.SizeBytes);
            cmd.Parameters.AddWithValue("$createdAt", record.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$notes", record.Notes ?? string.Empty);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(string backupId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM InstanceBackups WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", backupId);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static InstanceBackupRecord MapRow(SqliteDataReader reader)
    {
        return new InstanceBackupRecord
        {
            Id = reader.GetString(0),
            InstanceId = reader.GetString(1),
            InstanceName = reader.GetString(2),
            Scope = Enum.TryParse<BackupScope>(reader.GetString(3), true, out var scope) ? scope : BackupScope.FullInstance,
            TriggerType = Enum.TryParse<BackupTriggerType>(reader.GetString(4), true, out var trig) ? trig : BackupTriggerType.Manual,
            ArchivePath = reader.GetString(5),
            SizeBytes = reader.GetInt64(6),
            CreatedAtUtc = DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture),
            Notes = reader.GetString(8)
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
