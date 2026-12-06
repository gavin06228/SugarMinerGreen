using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Persistence;

/// <summary>
/// SQLite-backed repository for launcher preferences and visual settings.
/// </summary>
public sealed class SqliteSettingsRepository : ISettingsRepository
{
    private const string KeyLanguage = "Language";
    private const string KeyWallpaperType = "WallpaperType";
    private const string KeyBuiltInWallpaperId = "BuiltInWallpaperId";
    private const string KeyCustomWallpaperPath = "CustomWallpaperPath";
    private const string KeyWallpaperBlurRadius = "WallpaperBlurRadius";
    private const string KeyWallpaperBrightness = "WallpaperBrightness";
    private const string KeyPerformanceMode = "PerformanceMode";
    private const string KeyLastVisitedSection = "LastVisitedSection";
    private const string KeyMicrosoftClientId = "MicrosoftClientId";
    private const string KeyProtectedCurseForgeApiKey = "ProtectedCurseForgeApiKey";
    private const string KeyUpdateManifestUrl = "UpdateManifestUrl";
    private const string KeyDoNotDisturb = "DoNotDisturb";
    private const string KeyBackupPolicyJson = "BackupPolicyJson";

    private readonly SqliteDatabaseInitializer _initializer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public SqliteSettingsRepository(IAppPaths paths)
    {
        DatabasePath = paths.DatabasePath;
        _initializer = new SqliteDatabaseInitializer(DatabasePath);
    }

    public string DatabasePath { get; }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        await using var connection = new SqliteConnection(_initializer.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT SettingKey, SettingValue FROM AppSettings;";

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            values[reader.GetString(0)] = reader.GetString(1);
        }

        var settings = new AppSettings();

        if (values.TryGetValue(KeyLanguage, out var langCode))
            settings.Language = LanguageCatalog.FromCode(langCode);

        if (values.TryGetValue(KeyWallpaperType, out var wpType) &&
            Enum.TryParse<WallpaperType>(wpType, ignoreCase: true, out var parsedWpType))
            settings.WallpaperType = parsedWpType;

        if (values.TryGetValue(KeyBuiltInWallpaperId, out var builtInId) && !string.IsNullOrWhiteSpace(builtInId))
            settings.BuiltInWallpaperId = builtInId;

        if (values.TryGetValue(KeyCustomWallpaperPath, out var customPath))
            settings.CustomWallpaperPath = string.IsNullOrWhiteSpace(customPath) ? null : customPath;

        if (values.TryGetValue(KeyWallpaperBlurRadius, out var blurText) &&
            double.TryParse(blurText, NumberStyles.Float, CultureInfo.InvariantCulture, out var blur))
            settings.WallpaperBlurRadius = blur;

        if (values.TryGetValue(KeyWallpaperBrightness, out var brightText) &&
            double.TryParse(brightText, NumberStyles.Float, CultureInfo.InvariantCulture, out var brightness))
            settings.WallpaperBrightness = brightness;

        if (values.TryGetValue(KeyPerformanceMode, out var perfMode) && !string.IsNullOrWhiteSpace(perfMode))
            settings.PerformanceMode = perfMode;

        if (values.TryGetValue(KeyLastVisitedSection, out var sectionText) &&
            Enum.TryParse<NavSection>(sectionText, ignoreCase: true, out var parsedSection))
            settings.LastVisitedSection = parsedSection;

        if (values.TryGetValue(KeyMicrosoftClientId, out var msClientId))
            settings.MicrosoftClientId = string.IsNullOrWhiteSpace(msClientId) ? null : msClientId;

        if (values.TryGetValue(KeyProtectedCurseForgeApiKey, out var cfKey))
            settings.ProtectedCurseForgeApiKey = string.IsNullOrWhiteSpace(cfKey) ? null : cfKey;

        if (values.TryGetValue(KeyUpdateManifestUrl, out var updUrl))
            settings.UpdateManifestUrl = string.IsNullOrWhiteSpace(updUrl) ? null : updUrl;

        if (values.TryGetValue(KeyDoNotDisturb, out var dndText) && bool.TryParse(dndText, out var dnd))
            settings.DoNotDisturb = dnd;

        if (values.TryGetValue(KeyBackupPolicyJson, out var bpJson) && !string.IsNullOrWhiteSpace(bpJson))
        {
            try
            {
                var policy = JsonSerializer.Deserialize<BackupPolicySettings>(bpJson);
                if (policy is not null) settings.BackupPolicy = policy;
            }
            catch
            {
                // Keep default policy if JSON is corrupted
            }
        }

        return settings.CloneNormalized();
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await EnsureInitializedAsync(cancellationToken);

        var normalized = settings.CloneNormalized();
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        var entries = new (string Key, string Value)[]
        {
            (KeyLanguage, LanguageCatalog.ToCode(normalized.Language)),
            (KeyWallpaperType, normalized.WallpaperType.ToString()),
            (KeyBuiltInWallpaperId, normalized.BuiltInWallpaperId),
            (KeyCustomWallpaperPath, normalized.CustomWallpaperPath ?? string.Empty),
            (KeyWallpaperBlurRadius, normalized.WallpaperBlurRadius.ToString("0.##", CultureInfo.InvariantCulture)),
            (KeyWallpaperBrightness, normalized.WallpaperBrightness.ToString("0.###", CultureInfo.InvariantCulture)),
            (KeyPerformanceMode, normalized.PerformanceMode),
            (KeyLastVisitedSection, normalized.LastVisitedSection.ToString()),
            (KeyMicrosoftClientId, normalized.MicrosoftClientId ?? string.Empty),
            (KeyProtectedCurseForgeApiKey, normalized.ProtectedCurseForgeApiKey ?? string.Empty),
            (KeyUpdateManifestUrl, normalized.UpdateManifestUrl ?? string.Empty),
            (KeyDoNotDisturb, normalized.DoNotDisturb.ToString()),
            (KeyBackupPolicyJson, JsonSerializer.Serialize(normalized.BackupPolicy))
        };

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_initializer.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = """
                INSERT INTO AppSettings (SettingKey, SettingValue, UpdatedAtUtc)
                VALUES ($key, $value, $updatedAt)
                ON CONFLICT(SettingKey) DO UPDATE SET
                    SettingValue = excluded.SettingValue,
                    UpdatedAtUtc = excluded.UpdatedAtUtc;
                """;

            var keyParam = command.Parameters.Add("$key", SqliteType.Text);
            var valueParam = command.Parameters.Add("$value", SqliteType.Text);
            var updatedParam = command.Parameters.Add("$updatedAt", SqliteType.Text);

            foreach (var (key, value) in entries)
            {
                keyParam.Value = key;
                valueParam.Value = value;
                updatedParam.Value = now;
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AppSettings> ResetAsync(CancellationToken cancellationToken = default)
    {
        var defaults = new AppSettings();
        await SaveAsync(defaults, cancellationToken);
        return defaults;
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
