namespace Shadowbox.Core;

/// <summary>
/// Time of day as the game counts it: 24,000 ticks per day, 6,000 is noon, 18,000 midnight. The formulas are the
/// client's own (DimensionType.timeOfDay, ClientLevel.getSkyDarken / getSkyColor / getStarBrightness), so the sky
/// and the light level follow the same curves as in the game. Nothing here simulates the world.
/// </summary>
public static class DayCycle
{
    public const int DayLength = 24000;
    public const long Sunrise = 0, Noon = 6000, Sunset = 12000, Midnight = 18000;

    /// <summary>Real seconds per game day at normal speed (20 minutes).</summary>
    public const double SecondsPerDay = 1200;

    /// <summary>Position of the sun on its circle, 0–1: 0 at noon, 0.5 at midnight (DimensionType.timeOfDay).</summary>
    public static double CelestialAngle(double dayTime)
    {
        double d = Frac(dayTime / DayLength - 0.25);
        double e = 0.5 - Math.Cos(d * Math.PI) / 2;
        return (d * 2 + e) / 3;
    }

    /// <summary>
    /// The game's sky darkening (ClientLevel.getSkyDarken): 1 by day, 0.2 at night, lower in rain and thunder.
    /// <paramref name="rain"/> and <paramref name="thunder"/> are 0–1 levels.
    /// </summary>
    public static double SkyDarken(double dayTime, double rain = 0, double thunder = 0)
    {
        double angle = CelestialAngle(dayTime);
        double g = 1 - Math.Clamp(1 - (Math.Cos(angle * Math.PI * 2) * 2 + 0.2), 0, 1);
        g *= 1 - Math.Clamp(rain, 0, 1) * 5 / 16;
        g *= 1 - Math.Clamp(thunder, 0, 1) * 5 / 16;
        return g * 0.8 + 0.2;
    }

    /// <summary>The lightmap's sky factor (LightTexture): <see cref="SkyDarken"/> × 0.95 + 0.05, or 1 during a lightning flash.</summary>
    public static double SkyFactor(double darken, double flash = 0) =>
        Lerp(darken * 0.95 + 0.05, 1, Math.Clamp(flash, 0, 1));

    /// <summary>How bright the sky colour is, 0–1 (ClientLevel.getSkyColor: cos·2 + 0.5).</summary>
    public static double SkyBrightness(double dayTime) =>
        Math.Clamp(Math.Cos(CelestialAngle(dayTime) * Math.PI * 2) * 2 + 0.5, 0, 1);

    /// <summary>Star brightness 0–0.5 (ClientLevel.getStarBrightness), hidden by rain.</summary>
    public static double StarBrightness(double dayTime, double rain = 0)
    {
        double g = Math.Clamp(1 - (Math.Cos(CelestialAngle(dayTime) * Math.PI * 2) * 2 + 0.25), 0, 1);
        return g * g * 0.5 * (1 - Math.Clamp(rain, 0, 1));
    }

    /// <summary>
    /// How bright the stars are drawn, 0–1: the game's star brightness, times how dark the sky already is (cubed), so
    /// they are next to invisible while the sky is still lit at dusk and dawn and only come out once it is dark.
    /// </summary>
    public static double VisibleStars(double dayTime, double rain = 0) =>
        StarBrightness(dayTime, rain) * 2 * Math.Pow(1 - SkyBrightness(dayTime), 3);

    /// <summary>Moon phase 0–7 (0 full moon), one per day as in the game.</summary>
    public static int MoonPhase(long dayTime) => (int)((dayTime / DayLength % 8 + 8) % 8);

    /// <summary>
    /// Sunrise/sunset glow near the horizon (DimensionSpecialEffects.getSunriseOrSunsetColor): RGB and strength,
    /// or null when the sun is well above or below the horizon.
    /// </summary>
    public static (double R, double G, double B, double A)? SunsetGlow(double dayTime)
    {
        double g = Math.Cos(CelestialAngle(dayTime) * Math.PI * 2);
        if (g < -0.4 || g > 0.4) return null;
        double i = g / 0.4 * 0.5 + 0.5;
        double j = 1 - (1 - Math.Sin(i * Math.PI)) * 0.99;
        return (i * 0.3 + 0.7, i * i * 0.7 + 0.2, 0.2, j * j);
    }

    /// <summary>Direction to the sun (x east, y up): it rises in the east and sets in the west.</summary>
    public static (double X, double Y, double Z) SunDirection(double dayTime)
    {
        double a = CelestialAngle(dayTime) * Math.PI * 2;
        return (-Math.Sin(a), Math.Cos(a), 0);
    }

    /// <summary>Clock time shown to the user: tick 0 is 06:00, 6000 is 12:00.</summary>
    public static string Clock(double dayTime)
    {
        double hours = (Frac(dayTime / DayLength) * 24 + 6) % 24;
        int h = (int)hours, m = (int)((hours - h) * 60);
        return $"{h:00}:{m:00}";
    }

    /// <summary>Normalises any tick count (level.dat's DayTime keeps growing) to 0–23,999.</summary>
    public static long Wrap(long dayTime) => (dayTime % DayLength + DayLength) % DayLength;

    internal static double Frac(double x) => x - Math.Floor(x);
    internal static double Lerp(double a, double b, double t) => a + (b - a) * t;
}

/// <summary>
/// A look for the light: every style is a set of numbers for the same shared shaders (no extra shaders or passes).
/// <see cref="Gamma"/> is the game's brightness option (0 moody, 0.5 default, 1 bright).
/// <see cref="Effects"/> are the 「光影效果」 a style turns on when chosen (none for the first four), and
/// <see cref="Look"/> its tonemap and colour grade (null: the plain output of before).
/// </summary>
public sealed record LightStyle(string Name, bool Enabled, double Gamma, double Ambient, double BlockFactor,
    (double R, double G, double B) BlockTint, (double R, double G, double B) NightTint, (double R, double G, double B) Grade,
    double Fog, double NightSkyFloor, ShaderEffects? Effects = null, ShaderLook? Look = null)
{
    public static readonly LightStyle Vanilla = new("原版", true, 0.5, 0, 1.5, (1, 1, 1), (1, 1, 1), (1, 1, 1), 0, 0.06);
    public static readonly LightStyle Soft = new("柔和", true, 1.0, 0.07, 1.35, (1, 0.95, 0.86), (0.92, 0.95, 1.05), (1.02, 1, 0.97), 0.0012, 0.12);
    public static readonly LightStyle WarmNight = new("暖色夜晚", true, 0.35, 0.02, 1.7, (1.25, 0.88, 0.58), (0.55, 0.72, 1.3), (1.03, 1, 0.95), 0, 0.05);
    public static readonly LightStyle Off = new("不套用光照", false, 0.5, 0, 1.5, (1, 1, 1), (1, 1, 1), (1, 1, 1), 0, 1);
    /// <summary>The vanilla lightmap with every 「光影效果」 on at medium quality.</summary>
    public static readonly LightStyle HighQuality = new("高品質", true, 0.5, 0, 1.5, (1, 1, 1), (0.9, 0.95, 1.1), (1, 1, 1), 0, 0.06,
        ShaderEffects.All, ShaderLook.Balanced);
    /// <summary>Deeper shadows, warmer torches, bluer nights, stronger glow and haze.</summary>
    public static readonly LightStyle Cinematic = new("高品質・電影感", true, 0.4, 0, 1.6, (1.12, 0.94, 0.78), (0.7, 0.8, 1.25), (1.03, 1, 0.95), 0, 0.05,
        ShaderEffects.All, ShaderLook.Cinematic);

    /// <summary>
    /// Every style, by index (0 原版, 1 柔和, 2 暖色夜晚, 3 不套用光照, 4 高品質, 5 高品質・電影感). The indices of the first
    /// four are kept from before; the menu shows them in <see cref="MenuOrder"/>.
    /// </summary>
    public static readonly IReadOnlyList<LightStyle> All = [Vanilla, Soft, WarmNight, Off, HighQuality, Cinematic];

    /// <summary>Indices into <see cref="All"/> in the order of the 「光影」 menu: 不套用光照 stays last.</summary>
    public static readonly IReadOnlyList<int> MenuOrder = [0, 1, 2, 4, 5, 3];
}

/// <summary>
/// The game's lightmap (lightmap.fsh in 1.21.8): turns a sky light level and a block light level (0–15, as stored in
/// the save) into the colour a surface is multiplied by. The shaders compute exactly this; it is here so it can be tested.
/// </summary>
public static class Lightmap
{
    /// <summary>The game's brightness curve for a level 0–1 (DimensionType ambient light lifts the floor).</summary>
    public static double Brightness(double level, double ambient = 0)
    {
        level = Math.Clamp(level, 0, 1);
        double curved = level / (4 - 3 * level);
        return DayCycle.Lerp(curved, 1, ambient);
    }

    /// <summary>
    /// Colour of the sky light (LightTexture: (f, f, 1) blended 35 % towards white, f = sky darkening), tinted
    /// towards the style's night colour as the sky darkens.
    /// </summary>
    public static (double R, double G, double B) SkyLightColor(double darken, LightStyle style)
    {
        double r = DayCycle.Lerp(darken, 1, 0.35), g = r, b = 1;
        double night = Math.Clamp((1 - darken) / 0.8, 0, 1);
        return (r * DayCycle.Lerp(1, style.NightTint.R, night), g * DayCycle.Lerp(1, style.NightTint.G, night),
            b * DayCycle.Lerp(1, style.NightTint.B, night));
    }

    /// <param name="sky">Sky light level 0–15 (fractions allowed after smoothing).</param>
    /// <param name="block">Block light level 0–15.</param>
    /// <param name="skyFactor"><see cref="DayCycle.SkyFactor"/>.</param>
    /// <param name="skyColor"><see cref="SkyLightColor"/>.</param>
    public static (double R, double G, double B) Color(double sky, double block, double skyFactor,
        (double R, double G, double B) skyColor, LightStyle style)
    {
        if (!style.Enabled) return (1, 1, 1);
        double s = Brightness(sky / 15, style.Ambient) * skyFactor;
        double b = Brightness(block / 15, style.Ambient) * style.BlockFactor;
        // The game's "cubic nonsense": block light dips to yellow in the middle and is white when saturated.
        double r = b * style.BlockTint.R, g = b * ((b * 0.6 + 0.4) * 0.6 + 0.4) * style.BlockTint.G,
            bl = b * (b * b * 0.6 + 0.4) * style.BlockTint.B;
        r += skyColor.R * s; g += skyColor.G * s; bl += skyColor.B * s;
        static double Finish(double c, double gamma, double grade)
        {
            c = Math.Clamp(DayCycle.Lerp(c, 0.75, 0.04), 0, 1);
            double inverse = 1 - c;
            c = DayCycle.Lerp(c, 1 - inverse * inverse * inverse * inverse, gamma);
            return Math.Clamp(DayCycle.Lerp(c, 0.75, 0.04) * grade, 0, 1);
        }
        return (Finish(r, style.Gamma, style.Grade.R), Finish(g, style.Gamma, style.Grade.G), Finish(bl, style.Gamma, style.Grade.B));
    }
}

/// <summary>
/// Which stored light a face uses, the way the game's block renderer picks it: a face on the block's boundary takes
/// the light of the cell it looks into, smoothed per corner like the game's smooth lighting; other faces take the
/// block's own cell. Light is packed as sky × 16 + block, the two nibbles of the save.
/// </summary>
public static class BlockLighting
{
    public const byte Daylight = 0xF0;

    public static byte Pack(int sky, int block) => (byte)(Math.Clamp(sky, 0, 15) << 4 | Math.Clamp(block, 0, 15));
    public static int Sky(byte light) => light >> 4;
    public static int Block(byte light) => light & 15;

    /// <summary>
    /// Light at one corner of a face (AmbientOcclusionFace.blend): the average of the cell in front of the face and the
    /// three cells around that corner. Cells with no light at all (solid blocks) count as the centre cell; the
    /// diagonal one is hidden, and replaced by a side, when both sides are solid.
    /// </summary>
    public static (float Sky, float Block) Corner(byte center, byte side1, byte side2, byte corner, bool side1Open, bool side2Open)
    {
        if (!side1Open && !side2Open) corner = side1;
        if (side1 == 0) side1 = center;
        if (side2 == 0) side2 = center;
        if (corner == 0) corner = center;
        return ((Sky(center) + Sky(side1) + Sky(side2) + Sky(corner)) / 4f,
            (Block(center) + Block(side1) + Block(side2) + Block(corner)) / 4f);
    }

    /// <summary>
    /// Light for a face that is not on the block's boundary (slab tops, plants, torches): the block's own cell, raised
    /// to the cell the face points at when that one is open (some partial blocks store no light of their own).
    /// </summary>
    public static byte Inner(byte own, byte along, bool alongOpen) =>
        alongOpen ? Pack(Math.Max(Sky(own), Sky(along)), Math.Max(Block(own), Block(along))) : own;

    /// <summary>Light for a face on the boundary without smoothing; a dark neighbour falls back to the block's own cell.</summary>
    public static byte Flat(byte front, byte own) => front != 0 ? front : own;

    /// <summary>A light-emitting block is never darker than its own light (LevelRenderer.getLightColor).</summary>
    public static float WithEmission(float block, int emission) => Math.Max(block, emission);

    /// <summary>
    /// Light given off by a block state, from the game's block definitions (data, not behaviour). Only matters for
    /// faces that use a neighbour's light: the save already holds the emitted level in the block's own cell.
    /// </summary>
    public static int Emission(string id, IReadOnlyDictionary<string, string>? properties)
    {
        var name = id.StartsWith("minecraft:", StringComparison.Ordinal) ? id[10..] : id;
        bool Lit() => properties?.GetValueOrDefault("lit") == "true";
        int Number(string key, int fallback) => int.TryParse(properties?.GetValueOrDefault(key), out int n) ? n : fallback;
        switch (name)
        {
            case "glowstone" or "sea_lantern" or "shroomlight" or "jack_o_lantern" or "lantern" or "lava" or "lava_cauldron" or
                "beacon" or "fire" or "torch" or "wall_torch" or "end_gateway" or "end_portal" or "conduit" or
                "ochre_froglight" or "verdant_froglight" or "pearlescent_froglight":
                return 15;
            case "end_rod": return 14;
            case "cave_vines" or "cave_vines_plant": return properties?.GetValueOrDefault("berries") == "true" ? 14 : 0;
            case "campfire": return Lit() ? 15 : 0;
            case "soul_campfire": return Lit() ? 10 : 0;
            case "redstone_lamp": return Lit() ? 15 : 0;
            case "furnace" or "blast_furnace" or "smoker": return Lit() ? 13 : 0;
            case "nether_portal": return 11;
            case "crying_obsidian" or "soul_fire" or "soul_lantern" or "soul_torch" or "soul_wall_torch": return 10;
            case "redstone_ore" or "deepslate_redstone_ore": return Lit() ? 9 : 0;
            case "redstone_torch" or "redstone_wall_torch": return Lit() ? 7 : 0;
            case "glow_lichen" or "enchanting_table" or "ender_chest": return 7;
            case "sculk_catalyst": return 6;
            case "amethyst_cluster": return 5;
            case "large_amethyst_bud": return 4;
            case "magma_block": return 3;
            case "medium_amethyst_bud": return 2;
            case "small_amethyst_bud" or "brewing_stand" or "brown_mushroom" or "dragon_egg" or "end_portal_frame" or "sculk_sensor" or
                "calibrated_sculk_sensor":
                return 1;
            case "respawn_anchor": return Math.Clamp(Number("charges", 0), 0, 4) * 15 / 4;
            case "sea_pickle": return properties?.GetValueOrDefault("waterlogged") == "true" ? 3 + 3 * Math.Clamp(Number("pickles", 1), 1, 4) : 0;
            case "light": return Number("level", 15);
        }
        if (name.EndsWith("candle", StringComparison.Ordinal)) return Lit() ? 3 * Math.Clamp(Number("candles", 1), 1, 4) : 0;
        if (name.EndsWith("copper_bulb", StringComparison.Ordinal))
            return !Lit() ? 0 : name.Contains("oxidized") ? 4 : name.Contains("weathered") ? 8 : name.Contains("exposed") ? 12 : 15;
        return 0;
    }
}
