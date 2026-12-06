using Microsoft.Data.Sqlite;

namespace SugarMinerGreen.Infrastructure.Persistence;

/// <summary>
/// Initializes and migrates the SQLite schema for SugarMiner Green.
/// </summary>
public sealed class SqliteDatabaseInitializer
{
    private readonly string _connectionString;

    public SqliteDatabaseInitializer(string databasePath)
    {
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public string ConnectionString => _connectionString;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        const string sql = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS SchemaVersion (
                Version INTEGER NOT NULL PRIMARY KEY,
                AppliedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS AppSettings (
                SettingKey TEXT NOT NULL PRIMARY KEY,
                SettingValue TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS CustomJavaPaths (
                ExecutablePath TEXT NOT NULL PRIMARY KEY,
                AddedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS GameInstances (
                Id TEXT NOT NULL PRIMARY KEY,
                Name TEXT NOT NULL,
                MinecraftVersion TEXT NOT NULL,
                LoaderType TEXT NOT NULL,
                LoaderVersion TEXT NULL,
                OfficialJavaMajorVersion INTEGER NULL,
                PreferredJavaPath TEXT NULL,
                UseAutoMemory INTEGER NOT NULL,
                MinMemoryMb INTEGER NOT NULL,
                MaxMemoryMb INTEGER NOT NULL,
                PerformanceMode TEXT NOT NULL,
                Notes TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                LastPlayedAtUtc TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS InstanceBackups (
                Id TEXT NOT NULL PRIMARY KEY,
                InstanceId TEXT NOT NULL,
                InstanceName TEXT NOT NULL,
                Scope TEXT NOT NULL,
                TriggerType TEXT NOT NULL,
                ArchivePath TEXT NOT NULL,
                SizeBytes INTEGER NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                Notes TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Accounts (
                Id TEXT NOT NULL PRIMARY KEY,
                AccountType TEXT NOT NULL,
                Username TEXT NOT NULL,
                Uuid TEXT NOT NULL,
                YggdrasilApiRoot TEXT NULL,
                ProtectedAccessToken TEXT NULL,
                ProtectedRefreshToken TEXT NULL,
                ClientToken TEXT NULL,
                TokenExpiresAtUtc TEXT NULL,
                IsActive INTEGER NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                LastUsedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS NotificationHistory (
                Id TEXT NOT NULL PRIMARY KEY,
                Category TEXT NOT NULL,
                Title TEXT NOT NULL,
                Message TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                IsRead INTEGER NOT NULL,
                SuppressedByDnd INTEGER NOT NULL
            );

            INSERT OR IGNORE INTO SchemaVersion (Version, AppliedAtUtc)
            VALUES (1, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

            INSERT OR IGNORE INTO SchemaVersion (Version, AppliedAtUtc)
            VALUES (2, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

            INSERT OR IGNORE INTO SchemaVersion (Version, AppliedAtUtc)
            VALUES (3, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
            """;

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
