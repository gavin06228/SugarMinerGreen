namespace SugarMinerGreen.Core.Models;

public enum AccountType
{
    Microsoft,
    LittleSkin,
    OfflineTest
}

public sealed class StoredAccount
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public AccountType AccountType { get; set; } = AccountType.OfflineTest;
    public string Username { get; set; } = "SugarPlayer";
    public string Uuid { get; set; } = string.Empty;
    public string? YggdrasilApiRoot { get; set; }
    public string? ProtectedAccessToken { get; set; }
    public string? ProtectedRefreshToken { get; set; }
    public string? ClientToken { get; set; }
    public DateTimeOffset? TokenExpiresAtUtc { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastUsedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public string DisplayBadge => AccountType switch
    {
        AccountType.Microsoft => "Microsoft",
        AccountType.LittleSkin => "LittleSkin (Yggdrasil)",
        _ => "Offline Test"
    };
}

public sealed record MicrosoftDeviceCodeInfo(
    string DeviceCode,
    string UserCode,
    string VerificationUri,
    int ExpiresInSeconds,
    int IntervalSeconds,
    string Message);

public sealed record YggdrasilProfileOption(string Id, string Name);

public sealed record LittleSkinAuthResponse(
    bool Success,
    bool RequiresProfileSelection,
    IReadOnlyList<YggdrasilProfileOption> Profiles,
    StoredAccount? Account,
    string? ErrorMessage);
