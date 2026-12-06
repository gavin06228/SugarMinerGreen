using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using SugarMinerGreen.Core.Interfaces;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.Infrastructure.Auth;

/// <summary>
/// Handles Microsoft OAuth2 (Device Code -> Xbox Live -> XSTS -> Minecraft Services),
/// LittleSkin Yggdrasil (with authlib-injector), and Offline Local Test accounts.
/// Never stores plaintext passwords; protects all tokens via DPAPI.
/// </summary>
public sealed class AuthService : IAuthService
{
    public const string LittleSkinYggdrasilRoot = "https://littleskin.cn/api/yggdrasil";
    private const string AuthlibInjectorLatestUrl = "https://authlib-injector.yushi.moe/artifact/latest.json";

    private readonly IAppPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly IAccountRepository _accountRepository;
    private readonly ISecretProtector _secretProtector;
    private readonly ISettingsRepository _settingsRepository;

    public AuthService(
        IAppPaths paths,
        HttpClient httpClient,
        IAccountRepository accountRepository,
        ISecretProtector secretProtector,
        ISettingsRepository settingsRepository)
    {
        _paths = paths;
        _httpClient = httpClient;
        _accountRepository = accountRepository;
        _secretProtector = secretProtector;
        _settingsRepository = settingsRepository;
    }

    public Task<IReadOnlyList<StoredAccount>> GetAccountsAsync(CancellationToken cancellationToken = default) =>
        _accountRepository.GetAllAsync(cancellationToken);

    public Task<StoredAccount?> GetActiveAccountAsync(CancellationToken cancellationToken = default) =>
        _accountRepository.GetActiveAsync(cancellationToken);

    public Task SetActiveAccountAsync(string accountId, CancellationToken cancellationToken = default) =>
        _accountRepository.SetActiveAsync(accountId, cancellationToken);

    public Task DeleteAccountAsync(string accountId, CancellationToken cancellationToken = default) =>
        _accountRepository.DeleteAsync(accountId, cancellationToken);

    public async Task<StoredAccount> CreateOfflineTestAccountAsync(string username, CancellationToken cancellationToken = default)
    {
        var clean = string.IsNullOrWhiteSpace(username) ? "SugarPlayer" : username.Trim();
        var account = new StoredAccount
        {
            Id = Guid.NewGuid().ToString("N"),
            AccountType = AccountType.OfflineTest,
            Username = clean,
            Uuid = LaunchAccount.CreateOfflineUuid(clean),
            IsActive = true,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        };

        await _accountRepository.SaveAsync(account, cancellationToken);
        return account;
    }

    public async Task<LittleSkinAuthResponse> LoginLittleSkinAsync(
        string emailOrUsername,
        string password,
        string? selectedProfileId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(emailOrUsername) || string.IsNullOrWhiteSpace(password))
        {
            return new LittleSkinAuthResponse(false, false, [], null, "Email/username and password are required.");
        }

        var clientToken = Guid.NewGuid().ToString("N");
        var payload = new
        {
            username = emailOrUsername.Trim(),
            password,
            clientToken,
            requestUser = false,
            agent = new { name = "Minecraft", version = 1 }
        };

        using var response = await _httpClient.PostAsJsonAsync(
            $"{LittleSkinYggdrasilRoot}/authserver/authenticate",
            payload,
            cancellationToken);

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new LittleSkinAuthResponse(false, false, [], null, ExtractYggdrasilError(body, (int)response.StatusCode));
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var accessToken = root.GetProperty("accessToken").GetString() ?? string.Empty;
        var returnedClientToken = root.TryGetProperty("clientToken", out var ctEl) ? ctEl.GetString() ?? clientToken : clientToken;

        var profiles = new List<YggdrasilProfileOption>();
        if (root.TryGetProperty("availableProfiles", out var availEl) && availEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in availEl.EnumerateArray())
            {
                var id = p.GetProperty("id").GetString() ?? string.Empty;
                var name = p.GetProperty("name").GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
                {
                    profiles.Add(new YggdrasilProfileOption(id, name));
                }
            }
        }

        YggdrasilProfileOption? chosen = null;
        if (root.TryGetProperty("selectedProfile", out var selEl) && selEl.ValueKind == JsonValueKind.Object)
        {
            chosen = new YggdrasilProfileOption(
                selEl.GetProperty("id").GetString() ?? string.Empty,
                selEl.GetProperty("name").GetString() ?? string.Empty);
        }
        else if (!string.IsNullOrWhiteSpace(selectedProfileId))
        {
            chosen = profiles.FirstOrDefault(p => string.Equals(p.Id, selectedProfileId, StringComparison.OrdinalIgnoreCase));
            if (chosen is not null)
            {
                // Bind selectedProfile via Yggdrasil refresh endpoint
                accessToken = await RefreshYggdrasilWithProfileAsync(accessToken, returnedClientToken, chosen, cancellationToken);
            }
        }
        else if (profiles.Count == 1)
        {
            chosen = profiles[0];
            accessToken = await RefreshYggdrasilWithProfileAsync(accessToken, returnedClientToken, chosen, cancellationToken);
        }

        if (chosen is null)
        {
            if (profiles.Count > 1)
            {
                return new LittleSkinAuthResponse(false, true, profiles, null, "Select one character profile to finish LittleSkin login.");
            }

            return new LittleSkinAuthResponse(false, false, [], null, "No Minecraft character profile found on this LittleSkin account. Create a character on LittleSkin first.");
        }

        var stored = new StoredAccount
        {
            Id = $"littleskin-{chosen.Id}",
            AccountType = AccountType.LittleSkin,
            Username = chosen.Name,
            Uuid = chosen.Id,
            YggdrasilApiRoot = LittleSkinYggdrasilRoot,
            ProtectedAccessToken = _secretProtector.Protect(accessToken),
            ClientToken = returnedClientToken,
            IsActive = true,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        };

        await _accountRepository.SaveAsync(stored, cancellationToken);
        return new LittleSkinAuthResponse(true, false, profiles, stored, null);
    }

    public async Task<MicrosoftDeviceCodeInfo> StartMicrosoftDeviceCodeAsync(
        string azureClientId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(azureClientId))
        {
            throw new InvalidOperationException("An approved Azure App Client ID is required for Microsoft OAuth.");
        }

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = azureClientId.Trim(),
            ["scope"] = "XboxLive.signin offline_access"
        });

        using var response = await _httpClient.PostAsync(
            "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode",
            content,
            cancellationToken);

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Microsoft device code request failed ({(int)response.StatusCode}): {body}");
        }

        using var doc = JsonDocument.Parse(body);
        var r = doc.RootElement;
        return new MicrosoftDeviceCodeInfo(
            DeviceCode: r.GetProperty("device_code").GetString()!,
            UserCode: r.GetProperty("user_code").GetString()!,
            VerificationUri: r.GetProperty("verification_uri").GetString()!,
            ExpiresInSeconds: r.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 900,
            IntervalSeconds: r.TryGetProperty("interval", out var iv) ? Math.Max(2, iv.GetInt32()) : 5,
            Message: r.TryGetProperty("message", out var msg) ? msg.GetString() ?? string.Empty : string.Empty);
    }

    public async Task<StoredAccount> CompleteMicrosoftDeviceCodeAsync(
        string azureClientId,
        MicrosoftDeviceCodeInfo deviceCode,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(deviceCode.ExpiresInSeconds);
        string? msAccessToken = null;
        string? msRefreshToken = null;
        int expiresIn = 3600;

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(deviceCode.IntervalSeconds), cancellationToken);

            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                ["client_id"] = azureClientId.Trim(),
                ["device_code"] = deviceCode.DeviceCode
            });

            using var resp = await _httpClient.PostAsync(
                "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
                content,
                cancellationToken);

            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(body);

            if (resp.IsSuccessStatusCode)
            {
                msAccessToken = doc.RootElement.GetProperty("access_token").GetString();
                msRefreshToken = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
                expiresIn = doc.RootElement.TryGetProperty("expires_in", out var ei) ? ei.GetInt32() : 3600;
                break;
            }

            var err = doc.RootElement.TryGetProperty("error", out var errEl) ? errEl.GetString() : "unknown";
            if (err == "authorization_pending")
            {
                continue;
            }

            if (err == "slow_down")
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                continue;
            }

            throw new InvalidOperationException($"Microsoft OAuth error ({err}): {body}");
        }

        if (string.IsNullOrWhiteSpace(msAccessToken))
        {
            throw new TimeoutException("Microsoft login timed out before user authorization completed.");
        }

        var (mcToken, uuid, username, mcExpiresIn) = await ExchangeMicrosoftTokenForMinecraftAsync(msAccessToken, cancellationToken);

        var stored = new StoredAccount
        {
            Id = $"msa-{uuid}",
            AccountType = AccountType.Microsoft,
            Username = username,
            Uuid = uuid,
            ProtectedAccessToken = _secretProtector.Protect(mcToken),
            ProtectedRefreshToken = msRefreshToken is null ? null : _secretProtector.Protect(msRefreshToken),
            TokenExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Min(expiresIn, mcExpiresIn)),
            IsActive = true,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        };

        await _accountRepository.SaveAsync(stored, cancellationToken);
        return stored;
    }

    public async Task<LaunchAccount> ResolveLaunchAccountAsync(StoredAccount account, CancellationToken cancellationToken = default)
    {
        if (account.AccountType == AccountType.OfflineTest)
        {
            return LaunchAccount.CreateOfflineTest(account.Username);
        }

        if (account.AccountType == AccountType.LittleSkin)
        {
            var token = _secretProtector.Unprotect(account.ProtectedAccessToken ?? string.Empty);
            token = await ValidateOrRefreshLittleSkinAsync(account, token, cancellationToken);
            var injectorPath = await EnsureAuthlibInjectorJarAsync(cancellationToken);

            return new LaunchAccount
            {
                Username = account.Username,
                Uuid = account.Uuid,
                AccessToken = token,
                UserType = "mojang",
                IsOfflineTest = false,
                AuthlibInjectorJarPath = injectorPath,
                YggdrasilApiRoot = account.YggdrasilApiRoot ?? LittleSkinYggdrasilRoot
            };
        }

        // Microsoft account
        var mcToken = _secretProtector.Unprotect(account.ProtectedAccessToken ?? string.Empty);
        if (account.TokenExpiresAtUtc is not null && account.TokenExpiresAtUtc.Value <= DateTimeOffset.UtcNow.AddMinutes(5))
        {
            var settings = await _settingsRepository.LoadAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(settings.MicrosoftClientId) && !string.IsNullOrWhiteSpace(account.ProtectedRefreshToken))
            {
                var refresh = _secretProtector.Unprotect(account.ProtectedRefreshToken);
                mcToken = await RefreshMicrosoftAccountAsync(account, settings.MicrosoftClientId!, refresh, cancellationToken);
            }
        }

        return new LaunchAccount
        {
            Username = account.Username,
            Uuid = account.Uuid,
            AccessToken = mcToken,
            UserType = "msa",
            IsOfflineTest = false
        };
    }

    public async Task<string?> EnsureAuthlibInjectorJarAsync(CancellationToken cancellationToken = default)
    {
        var dir = Path.Combine(_paths.SharedDirectory, "authlib");
        Directory.CreateDirectory(dir);
        var jarPath = Path.Combine(dir, "authlib-injector.jar");
        if (File.Exists(jarPath) && new FileInfo(jarPath).Length > 10000)
        {
            return jarPath;
        }

        var metaJson = await _httpClient.GetStringAsync(AuthlibInjectorLatestUrl, cancellationToken);
        using var doc = JsonDocument.Parse(metaJson);
        var downloadUrl = doc.RootElement.GetProperty("download_url").GetString()
            ?? throw new InvalidOperationException("Missing authlib-injector download_url.");

        string? expectedSha256 = null;
        if (doc.RootElement.TryGetProperty("checksums", out var cs) && cs.TryGetProperty("sha256", out var shaEl))
        {
            expectedSha256 = shaEl.GetString();
        }

        var bytes = await _httpClient.GetByteArrayAsync(downloadUrl, cancellationToken);
        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("authlib-injector SHA-256 verification failed.");
            }
        }

        await File.WriteAllBytesAsync(jarPath, bytes, cancellationToken);
        return jarPath;
    }

    private async Task<string> RefreshYggdrasilWithProfileAsync(
        string accessToken,
        string clientToken,
        YggdrasilProfileOption profile,
        CancellationToken cancellationToken)
    {
        var payload = new
        {
            accessToken,
            clientToken,
            selectedProfile = new { id = profile.Id, name = profile.Name }
        };

        using var resp = await _httpClient.PostAsJsonAsync(
            $"{LittleSkinYggdrasilRoot}/authserver/refresh",
            payload,
            cancellationToken);
        resp.EnsureSuccessStatusCode();

        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("accessToken").GetString() ?? accessToken;
    }

    private async Task<string> ValidateOrRefreshLittleSkinAsync(
        StoredAccount account,
        string currentToken,
        CancellationToken cancellationToken)
    {
        var apiRoot = account.YggdrasilApiRoot ?? LittleSkinYggdrasilRoot;
        using var valResp = await _httpClient.PostAsJsonAsync(
            $"{apiRoot}/authserver/validate",
            new { accessToken = currentToken, clientToken = account.ClientToken },
            cancellationToken);

        if (valResp.IsSuccessStatusCode)
        {
            return currentToken;
        }

        using var refResp = await _httpClient.PostAsJsonAsync(
            $"{apiRoot}/authserver/refresh",
            new { accessToken = currentToken, clientToken = account.ClientToken },
            cancellationToken);

        if (!refResp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("LittleSkin session expired. Please sign in again.");
        }

        var body = await refResp.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(body);
        var nextToken = doc.RootElement.GetProperty("accessToken").GetString() ?? currentToken;
        account.ProtectedAccessToken = _secretProtector.Protect(nextToken);
        account.LastUsedAtUtc = DateTimeOffset.UtcNow;
        await _accountRepository.SaveAsync(account, cancellationToken);
        return nextToken;
    }

    private async Task<string> RefreshMicrosoftAccountAsync(
        StoredAccount account,
        string clientId,
        string refreshToken,
        CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["refresh_token"] = refreshToken,
            ["scope"] = "XboxLive.signin offline_access"
        });

        using var resp = await _httpClient.PostAsync(
            "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
            content,
            cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Microsoft session expired. Please sign in again.");
        }

        using var doc = JsonDocument.Parse(body);
        var msAccess = doc.RootElement.GetProperty("access_token").GetString()!;
        var newRefresh = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : refreshToken;
        var (mcToken, _, _, mcExp) = await ExchangeMicrosoftTokenForMinecraftAsync(msAccess, cancellationToken);

        account.ProtectedAccessToken = _secretProtector.Protect(mcToken);
        if (!string.IsNullOrWhiteSpace(newRefresh))
        {
            account.ProtectedRefreshToken = _secretProtector.Protect(newRefresh);
        }
        account.TokenExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(mcExp);
        account.LastUsedAtUtc = DateTimeOffset.UtcNow;
        await _accountRepository.SaveAsync(account, cancellationToken);
        return mcToken;
    }

    private async Task<(string McToken, string Uuid, string Username, int ExpiresIn)> ExchangeMicrosoftTokenForMinecraftAsync(
        string msAccessToken,
        CancellationToken cancellationToken)
    {
        // 1. Xbox Live
        using var xblResp = await _httpClient.PostAsJsonAsync(
            "https://user.auth.xboxlive.com/user/authenticate",
            new
            {
                Properties = new
                {
                    AuthMethod = "RPS",
                    SiteName = "user.auth.xboxlive.com",
                    RpsTicket = $"d={msAccessToken}"
                },
                RelyingParty = "http://auth.xboxlive.com",
                TokenType = "JWT"
            },
            cancellationToken);
        xblResp.EnsureSuccessStatusCode();
        using var xblDoc = JsonDocument.Parse(await xblResp.Content.ReadAsStringAsync(cancellationToken));
        var xblToken = xblDoc.RootElement.GetProperty("Token").GetString()!;
        var uhs = xblDoc.RootElement.GetProperty("DisplayClaims").GetProperty("xui")[0].GetProperty("uhs").GetString()!;

        // 2. XSTS
        using var xstsResp = await _httpClient.PostAsJsonAsync(
            "https://xsts.auth.xboxlive.com/xsts/authorize",
            new
            {
                Properties = new { SandboxId = "RETAIL", UserTokens = new[] { xblToken } },
                RelyingParty = "rp://api.minecraftservices.com/",
                TokenType = "JWT"
            },
            cancellationToken);
        xstsResp.EnsureSuccessStatusCode();
        using var xstsDoc = JsonDocument.Parse(await xstsResp.Content.ReadAsStringAsync(cancellationToken));
        var xstsToken = xstsDoc.RootElement.GetProperty("Token").GetString()!;

        // 3. Minecraft Services Login
        using var mcResp = await _httpClient.PostAsJsonAsync(
            "https://api.minecraftservices.com/authentication/login_with_xbox",
            new { identityToken = $"XBL3.0 x={uhs};{xstsToken}" },
            cancellationToken);
        var mcBody = await mcResp.Content.ReadAsStringAsync(cancellationToken);
        if (!mcResp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Minecraft Services login failed ({(int)mcResp.StatusCode}). Ensure your Azure Client ID is approved by Microsoft/Mojang: {mcBody}");
        }

        using var mcDoc = JsonDocument.Parse(mcBody);
        var mcToken = mcDoc.RootElement.GetProperty("access_token").GetString()!;
        var expiresIn = mcDoc.RootElement.TryGetProperty("expires_in", out var ei) ? ei.GetInt32() : 86400;

        // 4. Profile
        using var profReq = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
        profReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mcToken);
        using var profResp = await _httpClient.SendAsync(profReq, cancellationToken);
        var profBody = await profResp.Content.ReadAsStringAsync(cancellationToken);
        if (!profResp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Account does not own Minecraft Java Edition or profile fetch failed: {profBody}");
        }

        using var profDoc = JsonDocument.Parse(profBody);
        var uuid = profDoc.RootElement.GetProperty("id").GetString()!;
        var username = profDoc.RootElement.GetProperty("name").GetString()!;
        return (mcToken, uuid, username, expiresIn);
    }

    private static string ExtractYggdrasilError(string body, int statusCode)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("errorMessage", out var msg))
            {
                return msg.GetString() ?? $"HTTP {statusCode}";
            }
        }
        catch
        {
        }

        return $"LittleSkin authentication failed (HTTP {statusCode}).";
    }
}
