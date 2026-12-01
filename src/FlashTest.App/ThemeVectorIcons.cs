using System.Windows.Media;
using FlashTest.Core.Themes;

namespace FlashTest.App;

/// <summary>
/// Crisp 24x24 vector icon geometries used across the navigation drawer and Themes section,
/// replacing blurry/bitmap system emojis with DPI-independent Liquid Glass vector graphics.
/// </summary>
internal static class ThemeVectorIcons
{
    public static Geometry CollapseArrow { get; } = Parse("M 15,6 L 9,12 L 15,18");
    public static Geometry MenuLines { get; } = Parse("M 4,7 H 20 M 4,12 H 20 M 4,17 H 20");
    public static Geometry Diagnostics { get; } = Parse("M 10.5,4 A 6.5,6.5 0 1 0 10.5,17 A 6.5,6.5 0 1 0 10.5,4 M 15.5,15.5 L 20.5,20.5");
    public static Geometry Downloads { get; } = Parse("M 12,3 A 9,9 0 1 0 12,21 A 9,9 0 1 0 12,3 M 3.5,12 H 20.5 M 12,3 C 15.2,6.2 15.2,17.8 12,21 M 12,3 C 8.8,6.2 8.8,17.8 12,21");
    public static Geometry Palette { get; } = Parse("M 12,3 C 6.8,3 3,6.9 3,11.6 C 3,14.8 5.4,16.8 8.2,16.8 C 9.4,16.8 10.1,17.6 10.1,18.6 C 10.1,20 11.2,21 12.6,21 C 17.5,21 21,17 21,11.9 C 21,6.9 16.9,3 12,3 Z M 7.5,10 A 1,1 0 1 0 7.5,10.01 M 11,7.5 A 1,1 0 1 0 11,7.51 M 15.5,9 A 1,1 0 1 0 15.5,9.01");
    public static Geometry Thermometer { get; } = Parse("M 14,14.76 V 5 A 2,2 0 0 0 10,5 V 14.76 A 4,4 0 1 0 14,14.76 Z M 12,11 V 16");
    public static Geometry Moon { get; } = Parse("M 20,14.2 A 8,8 0 0 1 9.8,4 A 8,8 0 1 0 20,14.2 Z");
    public static Geometry Sun { get; } = Parse("M 12,7.5 A 4.5,4.5 0 1 0 12,16.5 A 4.5,4.5 0 1 0 12,7.5 M 12,2.5 V 4.5 M 12,19.5 V 21.5 M 5.3,5.3 L 6.7,6.7 M 17.3,17.3 L 18.7,18.7 M 2.5,12 H 4.5 M 19.5,12 H 21.5 M 5.3,18.7 L 6.7,17.3 M 17.3,6.7 L 18.7,5.3");

    public static Geometry GridAll { get; } = Parse("M 4,4 H 10 V 10 H 4 Z M 14,4 H 20 V 10 H 14 Z M 4,14 H 10 V 20 H 4 Z M 14,14 H 20 V 20 H 14 Z");
    public static Geometry Crystal { get; } = Parse("M 12,2.5 L 20.5,9 L 12,21.5 L 3.5,9 Z M 3.5,9 H 20.5");
    public static Geometry Snowflake { get; } = Parse("M 12,2.5 V 21.5 M 3.8,7.2 L 20.2,16.8 M 20.2,7.2 L 3.8,16.8 M 9.5,5 L 12,7.5 L 14.5,5 M 9.5,19 L 12,16.5 L 14.5,19");
    public static Geometry Rain { get; } = Parse("M 6.5,13.5 H 17.5 A 3.5,3.5 0 0 0 18,6.6 A 4.8,4.8 0 0 0 8.8,5.4 A 3.8,3.8 0 0 0 6.5,13.5 Z M 8,17 L 6.8,20.5 M 12.2,17 L 11,20.5 M 16.4,17 L 15.2,20.5");
    public static Geometry Leaf { get; } = Parse("M 19,5 C 11.5,5 6.5,9.5 6.5,17 C 14,17 19,12.5 19,5 Z M 6.5,17 L 4.2,20.2 M 6.5,17 C 10.5,13 14.5,9 19,5");
    public static Geometry Sparkles { get; } = Parse("M 11,3 L 12.8,8.2 L 18,10 L 12.8,11.8 L 11,17 L 9.2,11.8 L 4,10 L 9.2,8.2 Z M 18.5,15 L 19.4,17.6 L 22,18.5 L 19.4,19.4 L 18.5,22 L 17.6,19.4 L 15,18.5 L 17.6,17.6 Z");
    public static Geometry Bolt { get; } = Parse("M 13,2.5 L 5,13.5 H 11.5 L 10.5,21.5 L 19,10.5 H 12.5 Z");
    public static Geometry Cosmos { get; } = Parse("M 12,7.2 A 4.8,4.8 0 1 0 12,16.8 A 4.8,4.8 0 1 0 12,7.2 M 3,15 C 7.5,11 16.5,11 21,9 M 18.5,4.5 V 6.5 M 17.5,5.5 H 19.5");
    public static Geometry Waves { get; } = Parse("M 3,9.5 C 6,7 9,12 12,9.5 C 15,7 18,12 21,9.5 M 3,15 C 6,12.5 9,17.5 12,15 C 15,12.5 18,17.5 21,15");
    public static Geometry Flame { get; } = Parse("M 12.5,3 C 12.5,3 18,7.8 18,13.5 A 6,6 0 0 1 6,13.5 C 6,10.6 7.8,8.4 9.2,7.2 C 9.2,9.4 10.4,10.5 11.4,10.5 C 12.6,10.5 12.5,7.2 12.5,3 Z");
    public static Geometry Fireplace { get; } = Parse("M 4,20 H 20 M 6,20 V 11 A 6,6 0 0 1 18,11 V 20 M 12.2,9 C 12.2,9 15.2,12 15.2,15 A 3.2,3.2 0 0 1 8.8,15 C 8.8,13 10.4,11 12.2,9 Z");
    public static Geometry Fish { get; } = Parse("M 3.5,12 C 7,7.5 13,7.5 16.5,12 C 13,16.5 7,16.5 3.5,12 Z M 16.5,12 L 20.5,8.5 V 15.5 Z M 7.2,11.2 A 0.7,0.7 0 1 0 7.2,11.21");
    public static Geometry Bonsai { get; } = Parse("M 6,19 H 18 L 16.8,21 H 7.2 Z M 12,19 C 12,15 10,13 12,10.5 M 6.5,10.5 A 3.4,2.8 0 1 1 11,7 A 3.8,3.2 0 1 1 17.5,10.8 A 2.8,2.4 0 1 1 6.5,10.5 Z");
    public static Geometry Translate { get; } = Parse("M 3,6 H 13 M 8,4 V 6 C 8,9.8 5.8,12.5 3.5,14 M 5,9 C 6,10.8 8,12.5 10.5,13.6 M 13.5,20 L 17,11 L 20.5,20 M 14.7,17.2 H 19.3");

    public static Geometry GetWeatherIcon(WeatherEffectKind kind) => kind switch
    {
        WeatherEffectKind.None => Crystal,
        WeatherEffectKind.Snow => Snowflake,
        WeatherEffectKind.RainAndPetals => Rain,
        WeatherEffectKind.SunMotes => Sun,
        WeatherEffectKind.AutumnLeaves => Leaf,
        WeatherEffectKind.AuroraStars => Sparkles,
        WeatherEffectKind.NeonSparks => Bolt,
        WeatherEffectKind.CosmicStars => Cosmos,
        WeatherEffectKind.OceanBubbles => Waves,
        WeatherEffectKind.Embers => Flame,
        WeatherEffectKind.Fireplace => Fireplace,
        WeatherEffectKind.Aquarium => Fish,
        WeatherEffectKind.Bonsai => Bonsai,
        _ => Crystal
    };

    private static Geometry Parse(string pathData)
    {
        var geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    }
}

