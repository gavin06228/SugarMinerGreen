using System.Windows;
using SugarMinerGreen.Core.Models;

namespace SugarMinerGreen.App.Services;

public interface ILocalizationService
{
    AppLanguage CurrentLanguage { get; }
    event EventHandler? LanguageChanged;
    void ApplyLanguage(AppLanguage language);
    string GetString(string key);
}

/// <summary>
/// Dynamically swaps merged XAML language ResourceDictionaries for zero-restart UI translation.
/// </summary>
public sealed class LocalizationService : ILocalizationService
{
    private const string DictionaryPrefix = "Resources/Strings/Strings.";
    private ResourceDictionary? _activeDictionary;

    public AppLanguage CurrentLanguage { get; private set; } = AppLanguage.TraditionalChinese;

    public event EventHandler? LanguageChanged;

    public void ApplyLanguage(AppLanguage language)
    {
        var code = LanguageCatalog.ToCode(language);
        var uri = new Uri($"{DictionaryPrefix}{code}.xaml", UriKind.Relative);
        var nextDictionary = new ResourceDictionary { Source = uri };

        var merged = Application.Current?.Resources.MergedDictionaries;
        if (merged is not null)
        {
            if (_activeDictionary is not null)
            {
                merged.Remove(_activeDictionary);
            }
            else
            {
                var existing = merged.FirstOrDefault(d =>
                    d.Source is not null &&
                    d.Source.OriginalString.Contains(DictionaryPrefix, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    merged.Remove(existing);
                }
            }

            merged.Add(nextDictionary);
        }

        _activeDictionary = nextDictionary;
        CurrentLanguage = language;
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public string GetString(string key)
    {
        if (Application.Current?.TryFindResource(key) is string value)
        {
            return value;
        }

        if (_activeDictionary is not null && _activeDictionary.Contains(key) && _activeDictionary[key] is string local)
        {
            return local;
        }

        return key;
    }
}
