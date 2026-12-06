using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using SugarMinerGreen.Core.Interfaces;

namespace SugarMinerGreen.Infrastructure.Security;

/// <summary>
/// Encrypts and decrypts sensitive tokens using Windows DPAPI scoped to the current user.
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] AppEntropy = Encoding.UTF8.GetBytes("SugarMinerGreen.DPAPI.v1");

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return string.Empty;
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI protection requires Windows.");
        }

        return ProtectWindows(plaintext);
    }

    public string Unprotect(string protectedText)
    {
        if (string.IsNullOrWhiteSpace(protectedText))
        {
            return string.Empty;
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI unprotection requires Windows.");
        }

        return UnprotectWindows(protectedText);
    }

    [SupportedOSPlatform("windows")]
    private static string ProtectWindows(string plaintext)
    {
        var raw = Encoding.UTF8.GetBytes(plaintext);
        var encrypted = ProtectedData.Protect(raw, AppEntropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(encrypted);
    }

    [SupportedOSPlatform("windows")]
    private static string UnprotectWindows(string protectedText)
    {
        var encrypted = Convert.FromBase64String(protectedText);
        var decrypted = ProtectedData.Unprotect(encrypted, AppEntropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(decrypted);
    }
}
