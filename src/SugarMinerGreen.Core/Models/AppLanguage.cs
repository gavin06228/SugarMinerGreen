namespace SugarMinerGreen.Core.Models;

/// <summary>
/// Supported UI languages for SugarMiner Green.
/// </summary>
public enum AppLanguage
{
    TraditionalChinese,
    SimplifiedChinese,
    English
}

/// <summary>
/// Provides language code mapping and display metadata.
/// </summary>
public static class LanguageCatalog
{
    public sealed record LanguageOption(AppLanguage Language, string Code, string NativeName);

    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
    [
        new(AppLanguage.TraditionalChinese, "zh-TW", "繁體中文（台灣）"),
        new(AppLanguage.SimplifiedChinese, "zh-CN", "简体中文"),
        new(AppLanguage.English, "en-US", "English")
    ];

    public static string ToCode(AppLanguage language) => language switch
    {
        AppLanguage.TraditionalChinese => "zh-TW",
        AppLanguage.SimplifiedChinese => "zh-CN",
        AppLanguage.English => "en-US",
        _ => "zh-TW"
    };

    public static AppLanguage FromCode(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "zh-cn" => AppLanguage.SimplifiedChinese,
        "en-us" or "en" => AppLanguage.English,
        _ => AppLanguage.TraditionalChinese
    };
}
