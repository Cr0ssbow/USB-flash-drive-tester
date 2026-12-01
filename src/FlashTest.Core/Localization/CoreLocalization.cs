using System.Globalization;

namespace FlashTest.Core.Localization;

/// <summary>
/// Central language coordinator for FlashTest.Core messages and auto-detection from the OS UI culture.
/// </summary>
public static class CoreLocalization
{
    public const string AutoLanguage = "auto";
    public const string RussianLanguage = "ru";
    public const string EnglishLanguage = "en";

    public static bool IsEnglish { get; set; }

    public static string T(string ru, string en) => IsEnglish ? en : ru;

    public static string ResolveEffectiveLanguage(string? preference, CultureInfo? systemUiCulture = null)
    {
        if (string.Equals(preference, RussianLanguage, StringComparison.OrdinalIgnoreCase))
            return RussianLanguage;

        if (string.Equals(preference, EnglishLanguage, StringComparison.OrdinalIgnoreCase))
            return EnglishLanguage;

        var culture = systemUiCulture ?? CultureInfo.CurrentUICulture;
        return string.Equals(culture.TwoLetterISOLanguageName, RussianLanguage, StringComparison.OrdinalIgnoreCase)
            ? RussianLanguage
            : EnglishLanguage;
    }
}
