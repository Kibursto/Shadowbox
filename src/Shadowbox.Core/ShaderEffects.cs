namespace Shadowbox.Core;

/// <summary>Shadow map size and reach for the 「陰影品質」 choice (低／中／高).</summary>
public enum ShadowQuality { Low, Medium, High }

/// <summary>
/// The 「光影效果」 switches, layered on top of a style's lightmap. Each one is a uniform or Environment change in the
/// viewer: turning any of them on or off compiles nothing and rebuilds no mesh.
/// </summary>
/// <param name="Shadows">Sun (by day) or moon (by night) shadows from one shadow-casting directional light.</param>
/// <param name="Waving">Leaves, grass, flowers, crops and vines move in the wind (vertex shader).</param>
/// <param name="Water">Animated water surface with a sky reflection and a sun glint.</param>
/// <param name="Bloom">Glow around bright things (emissive blocks, the sun) plus the style's tonemap and colour grade.</param>
/// <param name="SunShafts">Rays around the sun and moon drawn in the sky dome.</param>
/// <param name="Haze">Distance haze that follows the time of day (thicker at dawn and dusk).</param>
public sealed record ShaderEffects(bool Shadows, ShadowQuality Quality, bool Waving, bool Water, bool Bloom, bool SunShafts, bool Haze)
{
    public static readonly ShaderEffects None = new(false, ShadowQuality.Medium, false, false, false, false, false);
    public static readonly ShaderEffects All = new(true, ShadowQuality.Medium, true, true, true, true, true);

    public bool Any => Shadows || Waving || Water || Bloom || SunShafts || Haze;

    /// <summary>The spec that <see cref="With"/> turns back into these switches, e.g. "none,shadows,water,high".</summary>
    public string Spec
    {
        get
        {
            var parts = new List<string> { "none" };
            if (Shadows) parts.Add("shadows");
            if (Waving) parts.Add("waving");
            if (Water) parts.Add("water");
            if (Bloom) parts.Add("bloom");
            if (SunShafts) parts.Add("shafts");
            if (Haze) parts.Add("haze");
            parts.Add(Quality.ToString().ToLowerInvariant());
            return string.Join(",", parts);
        }
    }

    /// <summary>Whether these switches differ from what choosing <paramref name="style"/> sets (shown as 「（自訂）」).</summary>
    public bool IsCustomFor(LightStyle style) => style.Enabled && this != (style.Effects ?? None);

    /// <summary>
    /// Applies a test/command-line spec such as "none,shadows,high" or "-bloom": comma-separated "all", "none", an
    /// effect name (shadows, waving, water, bloom, shafts, haze) to turn on, "-name" to turn off, or low/medium/high.
    /// </summary>
    public ShaderEffects With(string spec)
    {
        var result = this;
        foreach (var raw in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            bool on = !raw.StartsWith('-');
            var name = raw.TrimStart('-').ToLowerInvariant();
            result = name switch
            {
                "all" => All with { Quality = result.Quality },
                "none" => None with { Quality = result.Quality },
                "shadows" => result with { Shadows = on },
                "waving" => result with { Waving = on },
                "water" => result with { Water = on },
                "bloom" => result with { Bloom = on },
                "shafts" => result with { SunShafts = on },
                "haze" => result with { Haze = on },
                "low" => result with { Quality = ShadowQuality.Low },
                "medium" => result with { Quality = ShadowQuality.Medium },
                "high" => result with { Quality = ShadowQuality.High },
                _ => throw new ArgumentException("Unknown effect: " + raw)
            };
        }
        return result;
    }
}

/// <summary>
/// The post-processing look of a high-quality style: tonemap, exposure, contrast and saturation, glow strength and the
/// tilt of the sun's path (so noon shadows are not straight down). Generic techniques only.
/// </summary>
public sealed record ShaderLook(ShaderTonemap Tonemap, double Exposure, double White, double Contrast, double Saturation,
    double Brightness, double GlowIntensity, double GlowBloom, double SunTilt, double HazeDensity, double ShadowDepth)
{
    /// <summary>Balanced: the vanilla colours a little richer, with shadows; no tonemap curve.</summary>
    public static readonly ShaderLook Balanced = new(ShaderTonemap.Linear, 1.0, 1, 1.06, 1.15, 1.0, .5, 0, 25, .0009, .65);
    /// <summary>Cinematic: deeper shadows, a filmic (ACES) curve, more glow and a thicker haze.</summary>
    public static readonly ShaderLook Cinematic = new(ShaderTonemap.Aces, 1.05, 6, 1.12, 1.12, 1.0, .75, .03, 32, .0011, .75);

    /// <summary>Shadow depth and haze density when a style without its own look (原版 and others) turns them on.</summary>
    public const double PlainShadowDepth = .65, PlainHazeDensity = .001;
}

public enum ShaderTonemap { Linear, Filmic, Aces }

/// <summary>Size and reach of the directional shadow map for a <see cref="ShadowQuality"/>.</summary>
/// <param name="AtlasSize">Side of the square depth texture, in pixels (16-bit depth).</param>
/// <param name="Distance">How far from the camera shadows are drawn, in blocks; beyond it the plain lightmap remains.</param>
/// <param name="Splits">1 = one orthogonal map; 2 = two cascades (sharper near the camera).</param>
/// <param name="MaxDistance">How far the reach may stretch when the camera is far away (same map, coarser shadows).</param>
public sealed record ShadowSettings(int AtlasSize, double Distance, int Splits, double MaxDistance)
{
    public static ShadowSettings For(ShadowQuality quality) => quality switch
    {
        ShadowQuality.Low => new(512, 40, 1, 64),
        ShadowQuality.High => new(4096, 160, 2, 384),
        _ => new(2048, 96, 2, 256)
    };

    /// <summary>
    /// Shadow reach for a camera <paramref name="viewDistance"/> blocks from what it looks at: enough to cover the
    /// target and a margin around it, between <see cref="Distance"/> and <see cref="MaxDistance"/>. The map keeps its
    /// size, so memory does not change; far away the shadows only get coarser.
    /// </summary>
    public double Reach(double viewDistance) => Math.Clamp(viewDistance + 48, Distance, MaxDistance);

    /// <summary>Whether shadows reach the point the camera looks at (else the UI says to come closer).</summary>
    public bool Covers(double viewDistance) => viewDistance + 16 <= Reach(viewDistance);

    /// <summary>Bytes of the depth texture (16 bits a pixel): what the shadow map adds to video (here: process) memory.</summary>
    public long Bytes => (long)AtlasSize * AtlasSize * 2;
}

/// <summary>
/// Where the shadow-casting light comes from and how strong its shadows are, for a time of day and the weather. Pure,
/// so it is tested without Godot.
/// </summary>
public static class SunLight
{
    /// <summary>Share of the sky light that is direct sunlight at full strength (the rest is the sky's own glow).</summary>
    public const double DayShare = 1.0, MoonShare = .7;

    /// <summary>
    /// Direction toward the sun (x east, y up, z south), its daily circle tilted <paramref name="tiltDegrees"/> toward
    /// the south so that noon shadows fall to the north instead of straight down.
    /// </summary>
    public static (double X, double Y, double Z) SunDirection(double dayTime, double tiltDegrees)
    {
        var (x, y, _) = DayCycle.SunDirection(dayTime);
        double t = tiltDegrees * Math.PI / 180;
        return (x, y * Math.Cos(t), y * Math.Sin(t));
    }

    /// <summary>
    /// The light that casts shadows: the sun by day, the moon (opposite the sun) by night. Strength 0–1 is how much of
    /// the open-air light a shadow takes away, times <paramref name="depth"/>: it fades out as the sun or moon nears the
    /// horizon (so the switch between them happens while neither casts a shadow), the moon's is weaker, and clouds
    /// take it away (rain mostly, a thunderstorm fully).
    /// </summary>
    public static (double X, double Y, double Z, double Strength, bool Moon, (double R, double G, double B) Color) Shadow(
        double dayTime, double rain, double thunder, double tiltDegrees, double depth = 1)
    {
        var (x, y, z) = SunDirection(dayTime, tiltDegrees);
        bool moon = y < 0;
        if (moon) (x, y, z) = (-x, -y, -z);
        double elevation = y;
        double strength = Smooth(.02, .22, elevation) * (moon ? MoonShare : DayShare);
        strength *= 1 - .9 * Math.Clamp(rain, 0, 1);
        strength *= 1 - Math.Clamp(thunder, 0, 1);
        strength = Math.Clamp(strength * depth, 0, 1);
        (double R, double G, double B) color;
        if (moon) color = (.72, .82, 1.0);
        else
        {
            // Low sun is orange, high sun a little warm.
            double high = Smooth(.04, .5, elevation);
            color = (1.0, DayCycle.Lerp(.66, .97, high), DayCycle.Lerp(.42, .9, high));
        }
        return (x, y, z, strength, moon, color);
    }

    /// <summary>
    /// The block shader's split of a face's light (the GLSL <c>sb_sun_split</c>, here so it can be tested): base is what
    /// the face keeps in shadow, extra what direct light adds. The shadow takes <paramref name="share"/> of the part of
    /// the light that comes from the sky, so caves (no sky light) are untouched and torch-lit walls stay lit.
    /// </summary>
    public static ((double R, double G, double B) Base, (double R, double G, double B) Extra) Split(double sky, double block,
        double skyFactor, (double R, double G, double B) skyColor, LightStyle style, double share, (double R, double G, double B) sunColor)
    {
        var full = Lightmap.Color(sky, block, skyFactor, skyColor, style);
        if (share <= 0 || sky <= 0 || !style.Enabled) return (full, (0, 0, 0));
        double s = Lightmap.Brightness(sky / 15, style.Ambient) * skyFactor * (skyColor.R + skyColor.G + skyColor.B) / 3;
        double b = Lightmap.Brightness(block / 15, style.Ambient) * style.BlockFactor;
        double part = share * s / Math.Max(s + b, 1e-4);
        return ((full.R * (1 - part), full.G * (1 - part), full.B * (1 - part)),
            (full.R * part * sunColor.R, full.G * part * sunColor.G, full.B * part * sunColor.B));
    }

    /// <summary>How hard the wind blows plants: 1 in clear weather, up to 1.8 in rain and 3 in a thunderstorm.</summary>
    public static double Wind(double rain, double thunder) =>
        1 + .8 * Math.Clamp(rain, 0, 1) + 1.2 * Math.Clamp(thunder, 0, 1);

    /// <summary>
    /// Haze density added to the fog, per block: thickest around sunrise and sunset, thinner at noon and at night,
    /// none in rain (the rain's own fog takes over).
    /// </summary>
    public static double Haze(double dayTime, double rain, double density)
    {
        var (_, y, _) = DayCycle.SunDirection(dayTime);
        double twilight = 1 - Smooth(.08, .45, Math.Abs(y));
        return density * (.45 + .55 * twilight) * (1 - Math.Clamp(rain, 0, 1));
    }

    /// <summary>
    /// The haze as a depth fog that starts just behind the point the camera looks at (<paramref name="viewDistance"/>
    /// blocks away) and reaches <c>Amount</c> (0–1) at <c>End</c>. What the camera looks at stays entirely clear: an
    /// exponential fog, even capped to a few percent there, visibly tints dark colours, because Godot mixes the fog
    /// colour in linear light (measured: 8 % turned a blue channel of 60 into about 100).
    /// </summary>
    public static (double Begin, double End, double Amount) HazeFog(double dayTime, double rain, double density, double viewDistance)
    {
        double begin = Math.Max(viewDistance, 1) * 1.15 + 8;
        return (begin, begin + HazeReach, Math.Clamp(Haze(dayTime, rain, density) * HazeScale, 0, .4));
    }

    /// <summary>Blocks over which the haze builds up behind the target, and density → most haze.</summary>
    public const double HazeReach = 128, HazeScale = 250;

    /// <summary>
    /// Strength of the sun shafts in the sky, 0–1: strongest when the sun is low, gone below the horizon and in rain.
    /// At night the moon gets a faint version.
    /// </summary>
    public static double Shafts(double dayTime, double rain)
    {
        var (_, y, _) = DayCycle.SunDirection(dayTime);
        double clear = 1 - Math.Clamp(rain, 0, 1);
        if (y >= -.02) return clear * (.35 + .65 * (1 - Smooth(.1, .6, y))) * Smooth(-.02, .06, y);
        return clear * .2 * Smooth(.05, .3, -y);
    }

    internal static double Smooth(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}

/// <summary>How a block's faces move in the wind.</summary>
public enum WaveKind { None, Leaves, Plant, TallLower, TallUpper, Hanging, Underwater }

/// <summary>
/// Per-vertex extra data the block shader reads: the face's axis (for the shadow's normal offset and sunlit sides),
/// how much the vertex waves, and whether the block gives off light (for the glow). Packed into one byte that rides in
/// the vertex colour's alpha (unused before), so the vertex buffer does not grow.
/// Layout: bits 0–2 axis (0 unknown or slanted, 1 +X, 2 −X, 3 +Y, 4 −Y, 5 +Z, 6 −Z), bits 3–6 wave (0–15), bit 7 emissive.
/// Alpha = 1 − byte / 255, so old meshes and meshes without the data (alpha 1) read as "nothing special".
/// </summary>
public static class VertexFlags
{
    public const int Leaves = 1, Hanging = 2, SwayBase = 3, SwayLevels = 12;

    /// <summary>Axis code for a face normal: the axis it is within ~25° of, else 0 (plants' slanted crosses).</summary>
    public static int Axis(double x, double y, double z)
    {
        double ax = Math.Abs(x), ay = Math.Abs(y), az = Math.Abs(z), len = Math.Sqrt(x * x + y * y + z * z);
        if (len < 1e-6) return 0;
        if (ax >= ay && ax >= az) return ax / len > .9 ? (x > 0 ? 1 : 2) : 0;
        if (ay >= az) return ay / len > .9 ? (y > 0 ? 3 : 4) : 0;
        return az / len > .9 ? (z > 0 ? 5 : 6) : 0;
    }

    /// <summary>
    /// Wave code 0–15 for a vertex at height <paramref name="y"/> (0–1 within the block): leaves and vines move as a
    /// whole; plants sway more the higher the vertex is and stay rooted at the bottom.
    /// </summary>
    public static int Wave(WaveKind kind, double y)
    {
        y = Math.Clamp(y, 0, 1);
        double sway = kind switch
        {
            WaveKind.Plant or WaveKind.Underwater => y,
            WaveKind.TallLower => y * .5,
            WaveKind.TallUpper => .5 + y * .5,
            _ => -1
        };
        if (kind == WaveKind.Leaves) return Leaves;
        if (kind == WaveKind.Hanging) return Hanging;
        if (sway <= 0) return 0;
        return SwayBase + (int)Math.Round(sway * SwayLevels);
    }

    public static byte Pack(int axis, int wave, bool emissive) =>
        (byte)(Math.Clamp(axis, 0, 7) | Math.Clamp(wave, 0, 15) << 3 | (emissive ? 128 : 0));

    public static (int Axis, int Wave, bool Emissive) Unpack(byte code) => (code & 7, code >> 3 & 15, code >= 128);

    /// <summary>The vertex colour alpha carrying <paramref name="code"/>.</summary>
    public static float Alpha(byte code) => 1 - code / 255f;

    /// <summary>Sway amplitude 0–1 of a wave code (what the shader computes).</summary>
    public static double Sway(int wave) => wave >= SwayBase ? (wave - SwayBase) / (double)SwayLevels : 0;

    /// <summary>Which blocks move in the wind, from their id and state (data, not behaviour).</summary>
    public static WaveKind Kind(string id, IReadOnlyDictionary<string, string>? properties = null)
    {
        var name = id.StartsWith("minecraft:", StringComparison.Ordinal) ? id[10..] : id;
        if (name.EndsWith("_leaves", StringComparison.Ordinal)) return WaveKind.Leaves;
        switch (name)
        {
            case "vine" or "cave_vines" or "cave_vines_plant" or "weeping_vines" or "weeping_vines_plant" or "hanging_roots":
                // Stacks of blocks: the whole block moves with its position, so stacked pieces stay joined.
                return WaveKind.Hanging;
            case "tall_grass" or "large_fern" or "sunflower" or "lilac" or "rose_bush" or "peony" or "pitcher_plant" or "tall_seagrass":
                return properties?.GetValueOrDefault("half") == "upper" ? WaveKind.TallUpper : WaveKind.TallLower;
            case "seagrass" or "kelp" or "kelp_plant":
                // Rooted at the bottom of each block, so a kelp column stays fixed at the sea floor.
                return WaveKind.Underwater;
            case "short_grass" or "grass" or "fern" or "dead_bush" or "dandelion" or "poppy" or "blue_orchid" or "allium" or
                "azure_bluet" or "red_tulip" or "orange_tulip" or "white_tulip" or "pink_tulip" or "oxeye_daisy" or "cornflower" or
                "lily_of_the_valley" or "wither_rose" or "torchflower" or "torchflower_crop" or "pitcher_crop" or "wheat" or
                "carrots" or "potatoes" or "beetroots" or "sweet_berry_bush" or "nether_sprouts" or "crimson_roots" or
                "warped_roots" or "short_dry_grass" or "tall_dry_grass" or "bush" or "firefly_bush" or "open_eyeblossom" or
                "closed_eyeblossom" or "cactus_flower":
                return WaveKind.Plant;
        }
        if (name.EndsWith("_sapling", StringComparison.Ordinal)) return WaveKind.Plant;
        return WaveKind.None;
    }
}

/// <summary>What kind of graphics the viewer runs on, for the cost warnings of the 「光影效果」.</summary>
public enum GpuClass { Unknown, Dedicated, Integrated, Software }

public static class Gpu
{
    /// <summary>
    /// Classifies a graphics adapter from its name and Godot's adapter type (RenderingDevice.DeviceType: 0 other,
    /// 1 integrated, 2 discrete, 3 virtual, 4 CPU). The OpenGL renderer often reports 0, so the name decides then.
    /// </summary>
    public static GpuClass Classify(string? adapterName, int deviceType)
    {
        var name = (adapterName ?? "").ToLowerInvariant();
        if (deviceType == 4 || name.Contains("llvmpipe") || name.Contains("softpipe") || name.Contains("lavapipe") ||
            name.Contains("swiftshader") || name.Contains("software") || name.Contains("basic render"))
            return GpuClass.Software;
        if (deviceType == 1) return GpuClass.Integrated;
        if (deviceType == 2) return GpuClass.Dedicated;
        if (name.Contains("intel") && !name.Contains("arc")) return GpuClass.Integrated;
        if (name.Contains("radeon(tm) graphics") || name.Contains("radeon graphics") || name.Contains("vega ") && name.Contains("graphics"))
            return GpuClass.Integrated;
        if (name.Contains("geforce") || name.Contains("rtx") || name.Contains("quadro") || name.Contains("radeon rx") ||
            name.Contains("radeon pro") || name.Contains("arc"))
            return GpuClass.Dedicated;
        return GpuClass.Unknown;
    }

    /// <summary>Whether the 「光影效果」 are likely slow here (software rendering or integrated graphics): warn.</summary>
    public static bool LikelySlow(GpuClass gpu) => gpu is GpuClass.Software or GpuClass.Integrated;
}

/// <summary>
/// The 「光影」 choice remembered between runs: style index and effect switches, stored as one line such as
/// "style=4;fx=none,shadows,water,medium". <paramref name="Parked"/> is a choice set aside that picking its style
/// again gives back: the style used before 「不套用光照」, or the one a slow computer fell back from
/// ("prev=4;prevfx=…").
/// </summary>
public sealed record LightPreferences(int Style, ShaderEffects Effects, (int Style, ShaderEffects Effects)? Parked = null)
{
    public static readonly LightPreferences Default = new(0, ShaderEffects.None);

    public string Format() => $"style={Style};fx={Effects.Spec}" + (Parked is { } p ? $";prev={p.Style};prevfx={p.Effects.Spec}" : "");

    /// <summary>Reads <see cref="Format"/>'s text; anything unreadable gives <see cref="Default"/>.</summary>
    public static LightPreferences Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Default;
        try
        {
            int style = 0, prev = -1;
            var effects = ShaderEffects.None;
            ShaderEffects? prevEffects = null;
            foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var kv = part.Split('=', 2);
                if (kv.Length != 2) continue;
                if (kv[0] == "style" && int.TryParse(kv[1], out var s) && s >= 0 && s < LightStyle.All.Count) style = s;
                else if (kv[0] == "fx") effects = ShaderEffects.None.With(kv[1]);
                else if (kv[0] == "prev" && int.TryParse(kv[1], out var p) && p >= 0 && p < LightStyle.All.Count) prev = p;
                else if (kv[0] == "prevfx") prevEffects = ShaderEffects.None.With(kv[1]);
            }
            return new(style, effects, prev >= 0 && prevEffects is { } pe ? (prev, pe) : null);
        }
        catch (ArgumentException) { return Default; }
    }

    /// <summary>
    /// What to apply at start: the remembered choice, except that heavy effects (shadows or glow) are not restored
    /// under software rendering (then 原版 without effects, and <c>FellBack</c> says to tell the user). Integrated
    /// graphics keep the choice (only warned), and cheap effects alone (water, waving, shafts, haze) are restored.
    /// A fallback parks the remembered choice, so picking that style again brings its switches back.
    /// </summary>
    public (LightPreferences Applied, bool FellBack) Restore(GpuClass gpu)
    {
        bool heavy = LightStyle.All[Style].Enabled && (Effects.Shadows || Effects.Bloom);
        return heavy && gpu == GpuClass.Software ? (Default with { Parked = (Style, Effects) }, true) : (this, false);
    }
}
