using System.Globalization;
using Microsoft.Data.Sqlite;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Persistence;

public sealed class SqliteAccountRepository : IAccountRepository
{
    private readonly SqliteDatabaseInitializer _initializer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public SqliteAccountRepository(IAppPaths paths)
    {
        _initializer = new SqliteDatabaseInitializer(paths.DatabasePath);
    }

    public async Task<IReadOnlyList<StoredAccount>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        var items = new List<StoredAccount>();
        await using var conn = new SqliteConnection(_initializer.ConnectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, AccountType, Username, Uuid, YggdrasilApiRoot,
                   ProtectedAccessToken, ProtectedRefreshToken, ClientToken,
                   TokenExpiresAtUtc, IsActive, CreatedAtUtc, LastUsedAtUtc
            FROM Accounts
            ORDER BY IsActive DESC, LastUsedAtUtc DESC;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(MapRow(reader));
        }

        return items;
    }

    public async Task<StoredAccount?> GetActiveAsync(CancellationToken cancellationToken = default)
    {
        var all = await GetAllAsync(cancellationToken);
        return all.FirstOrDefault(a => a.IsActive) ?? all.FirstOrDefault();
    }

    public async Task SaveAsync(StoredAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        await EnsureInitializedAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var tx = await conn.BeginTransactionAsync(cancellationToken);

            if (account.IsActive)
            {
                await using var clearCmd = conn.CreateCommand();
                clearCmd.Transaction = (SqliteTransaction)tx;
                clearCmd.CommandText = "UPDATE Accounts SET IsActive = 0;";
                await clearCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var cmd = conn.CreateCommand();
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = """
                INSERT OR REPLACE INTO Accounts (
                    Id, AccountType, Username, Uuid, YggdrasilApiRoot,
                    ProtectedAccessToken, ProtectedRefreshToken, ClientToken,
                    TokenExpiresAtUtc, IsActive, CreatedAtUtc, LastUsedAtUtc)
                VALUES (
                    $id, $type, $user, $uuid, $ygg,
                    $accTok, $refTok, $cliTok,
                    $exp, $active, $created, $used);
                """;
            cmd.Parameters.AddWithValue("$id", account.Id);
            cmd.Parameters.AddWithValue("$type", account.AccountType.ToString());
            cmd.Parameters.AddWithValue("$user", account.Username);
            cmd.Parameters.AddWithValue("$uuid", account.Uuid);
            cmd.Parameters.AddWithValue("$ygg", (object?)account.YggdrasilApiRoot ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$accTok", (object?)account.ProtectedAccessToken ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$refTok", (object?)account.ProtectedRefreshToken ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cliTok", (object?)account.ClientToken ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$exp",
                account.TokenExpiresAtUtc.HasValue
                    ? account.TokenExpiresAtUtc.Value.ToString("O", CultureInfo.InvariantCulture)
                    : DBNull.Value);
            cmd.Parameters.AddWithValue("$active", account.IsActive ? 1 : 0);
            cmd.Parameters.AddWithValue("$created", account.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$used", account.LastUsedAtUtc.ToString("O", CultureInfo.InvariantCulture));

            await cmd.ExecuteNonQueryAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetActiveAsync(string accountId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var tx = await conn.BeginTransactionAsync(cancellationToken);

            await using var cmd1 = conn.CreateCommand();
            cmd1.Transaction = (SqliteTransaction)tx;
            cmd1.CommandText = "UPDATE Accounts SET IsActive = 0;";
            await cmd1.ExecuteNonQueryAsync(cancellationToken);

            await using var cmd2 = conn.CreateCommand();
            cmd2.Transaction = (SqliteTransaction)tx;
            cmd2.CommandText = "UPDATE Accounts SET IsActive = 1, LastUsedAtUtc = $now WHERE Id = $id;";
            cmd2.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd2.Parameters.AddWithValue("$id", accountId);
            await cmd2.ExecuteNonQueryAsync(cancellationToken);

            await tx.CommitAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(string accountId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = new SqliteConnection(_initializer.ConnectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Accounts WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", accountId);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static StoredAccount MapRow(SqliteDataReader reader)
    {
        return new StoredAccount
        {
            Id = reader.GetString(0),
            AccountType = Enum.TryParse<AccountType>(reader.GetString(1), true, out var t) ? t : AccountType.OfflineTest,
            Username = reader.GetString(2),
            Uuid = reader.GetString(3),
            YggdrasilApiRoot = reader.IsDBNull(4) ? null : reader.GetString(4),
            ProtectedAccessToken = reader.IsDBNull(5) ? null : reader.GetString(5),
            ProtectedRefreshToken = reader.IsDBNull(6) ? null : reader.GetString(6),
            ClientToken = reader.IsDBNull(7) ? null : reader.GetString(7),
            TokenExpiresAtUtc = reader.IsDBNull(8) ? null : DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture),
            IsActive = reader.GetInt32(9) == 1,
            CreatedAtUtc = DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture),
            LastUsedAtUtc = DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture)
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
