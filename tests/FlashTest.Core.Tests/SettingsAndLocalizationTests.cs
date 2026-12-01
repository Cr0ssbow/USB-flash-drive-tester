using System.Globalization;
using FlashTest.Core.Localization;
using FlashTest.Core.Settings;
using Xunit;

namespace FlashTest.Core.Tests;

public sealed class SettingsAndLocalizationTests
{
    [Fact]
    public void ResolveEffectiveLanguage_RespectsSystemCultureWhenAuto_AndManualOverrides()
    {
        Assert.Equal("ru", CoreLocalization.ResolveEffectiveLanguage("auto", CultureInfo.GetCultureInfo("ru-RU")));
        Assert.Equal("en", CoreLocalization.ResolveEffectiveLanguage("auto", CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal("en", CoreLocalization.ResolveEffectiveLanguage("auto", CultureInfo.GetCultureInfo("de-DE")));
        Assert.Equal("ru", CoreLocalization.ResolveEffectiveLanguage("ru", CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal("en", CoreLocalization.ResolveEffectiveLanguage("en", CultureInfo.GetCultureInfo("ru-RU")));
        Assert.Equal("ru", CoreLocalization.ResolveEffectiveLanguage(null, CultureInfo.GetCultureInfo("ru")));
    }

    [Fact]
    public void AppSettingsStore_SaveAndLoad_RoundTripsThemeAndLanguage()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "FlashTestTests_" + Guid.NewGuid().ToString("N"));
        string settingsPath = Path.Combine(tempDir, "settings.json");

        try
        {
            var initial = AppSettingsStore.Load(settingsPath);
            Assert.Equal("standard", initial.ThemeId);
            Assert.False(initial.IsLightTheme);
            Assert.True(initial.WeatherAnimationEnabled);
            Assert.Equal("auto", initial.LanguagePreference);

            var custom = new AppSettings(
                ThemeId: "aquarium",
                IsLightTheme: true,
                WeatherAnimationEnabled: false,
                LanguagePreference: "en");

            AppSettingsStore.Save(custom, settingsPath);
            var reloaded = AppSettingsStore.Load(settingsPath);

            Assert.Equal("aquarium", reloaded.ThemeId);
            Assert.True(reloaded.IsLightTheme);
            Assert.False(reloaded.WeatherAnimationEnabled);
            Assert.Equal("en", reloaded.LanguagePreference);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void AppSettingsStore_CorruptJson_FallsBackToDefaults()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "FlashTestTests_" + Guid.NewGuid().ToString("N"));
        string settingsPath = Path.Combine(tempDir, "settings.json");

        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(settingsPath, "{not valid json!!!");

            var loaded = AppSettingsStore.Load(settingsPath);
            Assert.Equal("standard", loaded.ThemeId);
            Assert.Equal("auto", loaded.LanguagePreference);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
