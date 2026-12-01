using FlashTest.Core.Themes;
using Xunit;

namespace FlashTest.Core.Tests;

public sealed class ThemeCatalogTests
{
    [Fact]
    public void GetThemes_IncludesStandardFourSeasonsAndCustomThemes()
    {
        var themes = ThemeCatalog.GetThemes();

        Assert.True(themes.Count >= 13);
        Assert.Contains(themes, t => t.Id == ThemeCatalog.DefaultThemeId && t.WeatherEffect == WeatherEffectKind.None);

        // Four seasons with distinct seasonal weather effects
        Assert.Contains(themes, t => t.Id == "winter-snow" && t.WeatherEffect == WeatherEffectKind.Snow);
        Assert.Contains(themes, t => t.Id == "spring-rain" && t.WeatherEffect == WeatherEffectKind.RainAndPetals);
        Assert.Contains(themes, t => t.Id == "summer-sun" && t.WeatherEffect == WeatherEffectKind.SunMotes);
        Assert.Contains(themes, t => t.Id == "autumn-leaves" && t.WeatherEffect == WeatherEffectKind.AutumnLeaves);

        // Additional custom themes including Fireplace, Aquarium, and Bonsai
        Assert.Contains(themes, t => t.Id == "aurora" && t.WeatherEffect == WeatherEffectKind.AuroraStars);
        Assert.Contains(themes, t => t.Id == "cyberpunk" && t.WeatherEffect == WeatherEffectKind.NeonSparks);
        Assert.Contains(themes, t => t.Id == "cosmos" && t.WeatherEffect == WeatherEffectKind.CosmicStars);
        Assert.Contains(themes, t => t.Id == "ocean" && t.WeatherEffect == WeatherEffectKind.OceanBubbles);
        Assert.Contains(themes, t => t.Id == "sunset-ember" && t.WeatherEffect == WeatherEffectKind.Embers);
        Assert.Contains(themes, t => t.Id == "fireplace" && t.WeatherEffect == WeatherEffectKind.Fireplace);
        Assert.Contains(themes, t => t.Id == "aquarium" && t.WeatherEffect == WeatherEffectKind.Aquarium);
        Assert.Contains(themes, t => t.Id == "bonsai" && t.WeatherEffect == WeatherEffectKind.Bonsai);
    }

    [Fact]
    public void EveryTheme_HasLocalizedRussianAndEnglishMetadata()
    {
        foreach (var theme in ThemeCatalog.GetThemes())
        {
            Assert.False(string.IsNullOrWhiteSpace(theme.GetName(isEnglish: false)));
            Assert.False(string.IsNullOrWhiteSpace(theme.GetName(isEnglish: true)));
            Assert.False(string.IsNullOrWhiteSpace(theme.GetCategory(isEnglish: true)));
            Assert.False(string.IsNullOrWhiteSpace(theme.GetWeatherLabel(isEnglish: true)));
            Assert.False(string.IsNullOrWhiteSpace(theme.GetDescription(isEnglish: true)));
            Assert.NotEqual(theme.GetName(isEnglish: false), theme.GetName(isEnglish: true));
        }
    }

    [Fact]
    public void EveryTheme_HasUniqueIdAndDistinctDarkAndLightPalettes()
    {
        var themes = ThemeCatalog.GetThemes();
        Assert.Equal(themes.Count, themes.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count());

        foreach (var theme in themes)
        {
            Assert.False(string.IsNullOrWhiteSpace(theme.Name));
            Assert.False(string.IsNullOrWhiteSpace(theme.WeatherLabel));
            Assert.False(string.IsNullOrWhiteSpace(theme.Description));
            Assert.Equal(3, theme.PreviewHexColors.Count);

            var dark = theme.GetPalette(isLight: false);
            var light = theme.GetPalette(isLight: true);

            Assert.NotEqual(dark.WindowBgTop, light.WindowBgTop);
            Assert.NotEqual(dark.PrimaryText, light.PrimaryText);
            Assert.NotEqual(dark.GlassCardTop, light.GlassCardTop);
            Assert.StartsWith("#", dark.AccentPrimary);
            Assert.StartsWith("#", light.AccentPrimary);
        }
    }

    [Fact]
    public void FindById_ReturnsRequestedThemeOrFallsBackToDefault()
    {
        var winter = ThemeCatalog.FindById("winter-snow");
        Assert.Equal("winter-snow", winter.Id);

        var fallbackUnknown = ThemeCatalog.FindById("does-not-exist");
        Assert.Equal(ThemeCatalog.DefaultThemeId, fallbackUnknown.Id);

        var fallbackNull = ThemeCatalog.FindById(null);
        Assert.Equal(ThemeCatalog.DefaultThemeId, fallbackNull.Id);
    }

    [Fact]
    public void AllPaletteHexColors_HaveValidArgbOrRgbFormat()
    {
        var hexRegex = new System.Text.RegularExpressions.Regex("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$");
        var stringProps = typeof(ThemeSurfacePalette).GetProperties()
            .Where(p => p.PropertyType == typeof(string))
            .ToArray();

        foreach (var theme in ThemeCatalog.GetThemes())
        {
            foreach (var swatch in theme.PreviewHexColors)
            {
                Assert.Matches(hexRegex, swatch);
            }

            foreach (var palette in new[] { theme.DarkPalette, theme.LightPalette })
            {
                foreach (var prop in stringProps)
                {
                    var value = (string?)prop.GetValue(palette);
                    Assert.NotNull(value);
                    Assert.Matches(hexRegex, value);
                }
            }
        }
    }
}

