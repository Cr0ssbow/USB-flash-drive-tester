using System.Text.Json;
using FlashTest.Core.Localization;
using FlashTest.Core.Themes;

namespace FlashTest.Core.Settings;

public sealed record AppSettings(
    string ThemeId = ThemeCatalog.DefaultThemeId,
    bool IsLightTheme = false,
    bool WeatherAnimationEnabled = true,
    string LanguagePreference = CoreLocalization.AutoLanguage);

/// <summary>
/// Persists user UI preferences (selected theme, dark/light polarity, weather animation, and language)
/// under <c>%LocalAppData%\FlashTest\settings.json</c>.
/// </summary>
public static class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string DefaultSettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FlashTest",
        "settings.json");

    public static AppSettings Load(string? filePath = null)
    {
        string path = filePath ?? DefaultSettingsPath;
        try
        {
            if (!File.Exists(path))
                return new AppSettings();

            string json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded is null)
                return new AppSettings();

            string validThemeId = ThemeCatalog.FindById(loaded.ThemeId).Id;
            string lang = loaded.LanguagePreference is CoreLocalization.RussianLanguage or CoreLocalization.EnglishLanguage
                ? loaded.LanguagePreference
                : CoreLocalization.AutoLanguage;

            return loaded with
            {
                ThemeId = validThemeId,
                LanguagePreference = lang
            };
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings, string? filePath = null)
    {
        string path = filePath ?? DefaultSettingsPath;
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(path, json);
        }
        catch
        {
            // Ignore settings write failure on read-only paths
        }
    }
}
