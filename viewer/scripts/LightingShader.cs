using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

/// <summary>
/// Global shader uniforms shared by the block, liquid and entity shaders, and the lightmap function they all use.
/// Changing the time of day, the weather or the 「光影」 style only sets these few numbers: no shader or material is
/// created or changed, so it costs no memory. The function is <see cref="Lightmap.Color"/> written in GLSL.
/// </summary>
internal static class LightingShader
{
    private static readonly (string Name, RenderingServer.GlobalShaderParameterType Type, Variant Value)[] Globals =
    [
        ("sb_light_on", RenderingServer.GlobalShaderParameterType.Float, 1f),
        ("sb_sky_factor", RenderingServer.GlobalShaderParameterType.Float, 1f),
        ("sb_sky_color", RenderingServer.GlobalShaderParameterType.Vec3, Vector3.One),
        ("sb_block_factor", RenderingServer.GlobalShaderParameterType.Float, 1.5f),
        ("sb_block_tint", RenderingServer.GlobalShaderParameterType.Vec3, Vector3.One),
        ("sb_gamma", RenderingServer.GlobalShaderParameterType.Float, .5f),
        ("sb_ambient", RenderingServer.GlobalShaderParameterType.Float, 0f),
        ("sb_grade", RenderingServer.GlobalShaderParameterType.Vec3, Vector3.One),
        // 「光影效果」 (all off: the shaders then give exactly the output of before).
        ("sb_sun_share", RenderingServer.GlobalShaderParameterType.Float, 0f),
        ("sb_sun_color", RenderingServer.GlobalShaderParameterType.Vec3, Vector3.One),
        ("sb_sun_dir", RenderingServer.GlobalShaderParameterType.Vec3, Vector3.Up),
        ("sb_wave", RenderingServer.GlobalShaderParameterType.Float, 0f),
        ("sb_glow", RenderingServer.GlobalShaderParameterType.Float, 0f),
        ("sb_water", RenderingServer.GlobalShaderParameterType.Float, 0f),
        ("sb_glint", RenderingServer.GlobalShaderParameterType.Float, 0f),
        ("sb_sky_zenith", RenderingServer.GlobalShaderParameterType.Vec3, Vector3.One),
        ("sb_sky_horizon", RenderingServer.GlobalShaderParameterType.Vec3, Vector3.One),
    ];

    private static bool _registered;

    /// <summary>Registers the globals once; must run before the first shader that uses them is compiled.</summary>
    public static void Ensure()
    {
        if (_registered) return;
        _registered = true;
        // Added at run time (listing the existing ones is editor-only); the project file declares none.
        foreach (var (name, type, value) in Globals) RenderingServer.GlobalShaderParameterAdd(name, type, value);
    }

    /// <summary>
    /// GLSL for the shaders: the globals and <c>sb_lightmap(sky, block)</c> with levels as 0–1 (level / 15).
    /// Evaluated per vertex, so the extra cost per pixel is one multiply. Also the shared pieces of the 「光影效果」:
    /// splitting the light into shade and direct sun (<c>sb_sun_split</c>), the sun pass (<c>sb_sun_light</c>), the wind
    /// (<c>sb_wave_offset</c>) and the vertex flags (<see cref="VertexFlags"/>).
    /// </summary>
    public const string Code = """

        global uniform float sb_light_on;
        global uniform float sb_sky_factor;
        global uniform vec3 sb_sky_color;
        global uniform float sb_block_factor;
        global uniform vec3 sb_block_tint;
        global uniform float sb_gamma;
        global uniform float sb_ambient;
        global uniform vec3 sb_grade;
        global uniform float sb_sun_share;
        global uniform vec3 sb_sun_color;
        global uniform vec3 sb_sun_dir;
        global uniform float sb_wave;
        global uniform float sb_glow;
        global uniform float sb_water;
        global uniform float sb_glint;
        global uniform vec3 sb_sky_zenith;
        global uniform vec3 sb_sky_horizon;
        vec3 sb_lightmap(float sky, float block) {
            if (sb_light_on < 0.5) return vec3(1.0);
            sky = clamp(sky, 0.0, 1.0); block = clamp(block, 0.0, 1.0);
            float s = mix(sky / (4.0 - 3.0 * sky), 1.0, sb_ambient) * sb_sky_factor;
            float b = mix(block / (4.0 - 3.0 * block), 1.0, sb_ambient) * sb_block_factor;
            vec3 c = vec3(b, b * ((b * 0.6 + 0.4) * 0.6 + 0.4), b * (b * b * 0.6 + 0.4)) * sb_block_tint + sb_sky_color * s;
            c = clamp(mix(c, vec3(0.75), 0.04), 0.0, 1.0);
            vec3 inverse = 1.0 - c;
            c = mix(c, 1.0 - inverse * inverse * inverse * inverse, sb_gamma);
            return clamp(mix(c, vec3(0.75), 0.04) * sb_grade, 0.0, 1.0);
        }
        // With shadows on, the light is split: base is what a face in shadow keeps, extra what direct sun or moon
        // light adds on top. The shadow takes away the sun's share of the part of the light that comes from the sky
        // (a torch-lit wall in shadow stays lit by the torch). With shadows off, extra is 0 and base the plain lightmap.
        void sb_sun_split(float sky, float block, out vec3 base, out vec3 extra) {
            base = sb_lightmap(sky, block);
            extra = vec3(0.0);
            if (sb_sun_share <= 0.0 || sky <= 0.0 || sb_light_on < 0.5) return;
            sky = clamp(sky, 0.0, 1.0); block = clamp(block, 0.0, 1.0);
            float s = mix(sky / (4.0 - 3.0 * sky), 1.0, sb_ambient) * sb_sky_factor * dot(sb_sky_color, vec3(1.0 / 3.0));
            float b = mix(block / (4.0 - 3.0 * block), 1.0, sb_ambient) * sb_block_factor;
            float share = sb_sun_share * s / max(s + b, 0.0001);
            extra = base * share * sb_sun_color;
            base *= 1.0 - share;
        }
        vec3 sb_to_srgb(vec3 c) {
            return max(1.055 * pow(max(c, vec3(0.0)), vec3(1.0 / 2.4)) - 0.055, vec3(0.0));
        }
        vec3 sb_to_linear(vec3 c) {
            return pow((max(c, vec3(0.0)) + 0.055) / 1.055, vec3(2.4));
        }
        // DIFFUSE_LIGHT for the shadow-casting sun: amount 0 (shadowed) to 1 (fully sunlit). Godot's Compatibility
        // renderer draws a shadowed light in a pass of its own. Measured on this renderer (Godot 4.7.2, Mesa): the base
        // pass lands in the frame as it is, the light pass output (DIFFUSE_LIGHT × ALBEDO) is converted to sRGB before
        // it is added, and the ALBEDO the light pass sees is the base pass's colour squared. So ask for the light whose
        // sRGB value is exactly the extra colour (surface colour × extra); see docs/shaders.md.
        vec3 sb_sun_light(vec3 surface, vec3 base, vec3 extra, float amount) {
            if (amount <= 0.001 || extra.r + extra.g + extra.b <= 0.0) return vec3(0.0);
            vec3 seen = max(surface, vec3(0.00001));
            vec3 colour = sqrt(seen);
            // Sunlit faces a little brighter than the plain lightmap (× 1.1), for a clearer light and shadow contrast.
            return sb_to_linear(clamp(colour * extra * amount * 1.1, 0.0, 1.0)) / seen;
        }
        // Wind: leaves (1) jitter a little, hanging plants (2) swing, plants (3–15) sway more the higher the vertex.
        // Depends only on the world position and time, so vertices shared by neighbouring blocks move together.
        vec3 sb_wave_offset(float wave, vec3 p, float t) {
            if (sb_wave <= 0.0 || wave < 0.5) return vec3(0.0);
            float gust = 0.65 + 0.35 * sin(t * 0.37 + p.x * 0.045 + p.z * 0.031);
            float phase = p.x * 0.73 + p.z * 0.51 + p.y * 0.29;
            if (wave < 1.5)
                return vec3(sin(t * 2.3 + phase * 1.7), 0.6 * sin(t * 1.9 + phase * 2.3), cos(t * 2.1 + phase * 1.3)) * (0.06 * sb_wave * gust);
            vec3 sway = vec3(sin(t * 1.8 + phase) + 0.35 * sin(t * 3.1 + phase * 2.0), 0.0, 0.6 * cos(t * 1.4 + phase * 1.3)) * gust;
            if (wave < 2.5) return sway * (0.05 * sb_wave);
            return sway * (0.11 * sb_wave * (wave - 3.0) / 12.0);
        }
        vec3 sb_axis(float axis) {
            if (axis < 0.5) return vec3(0.0, 1.0, 0.0);
            if (axis < 1.5) return vec3(1.0, 0.0, 0.0);
            if (axis < 2.5) return vec3(-1.0, 0.0, 0.0);
            if (axis < 3.5) return vec3(0.0, 1.0, 0.0);
            if (axis < 4.5) return vec3(0.0, -1.0, 0.0);
            if (axis < 5.5) return vec3(0.0, 0.0, 1.0);
            return vec3(0.0, 0.0, -1.0);
        }

        """;

    // Names made once: with time flowing these are set about 20 times a second.
    private static readonly StringName LightOn = "sb_light_on", SkyFactor = "sb_sky_factor", SkyColor = "sb_sky_color",
        BlockFactor = "sb_block_factor", BlockTint = "sb_block_tint", Gamma = "sb_gamma", Ambient = "sb_ambient", Grade = "sb_grade";

    /// <summary>Sets the globals for a style, the sky darkening (time and weather) and a lightning flash (0–1).</summary>
    public static void Apply(LightStyle style, double darken, double flash)
    {
        Ensure();
        var sky = Lightmap.SkyLightColor(darken, style);
        RenderingServer.GlobalShaderParameterSet(LightOn, style.Enabled ? 1f : 0f);
        RenderingServer.GlobalShaderParameterSet(SkyFactor, (float)DayCycle.SkyFactor(darken, flash));
        RenderingServer.GlobalShaderParameterSet(SkyColor, new Vector3((float)sky.R, (float)sky.G, (float)sky.B));
        RenderingServer.GlobalShaderParameterSet(BlockFactor, (float)style.BlockFactor);
        RenderingServer.GlobalShaderParameterSet(BlockTint, new Vector3((float)style.BlockTint.R, (float)style.BlockTint.G, (float)style.BlockTint.B));
        RenderingServer.GlobalShaderParameterSet(Gamma, (float)style.Gamma);
        RenderingServer.GlobalShaderParameterSet(Ambient, (float)style.Ambient);
        RenderingServer.GlobalShaderParameterSet(Grade, new Vector3((float)style.Grade.R, (float)style.Grade.G, (float)style.Grade.B));
    }

    private static readonly StringName SunShare = "sb_sun_share", SunColor = "sb_sun_color", SunDir = "sb_sun_dir", Wave = "sb_wave",
        Glow = "sb_glow", Water = "sb_water", Glint = "sb_glint", Zenith = "sb_sky_zenith", Horizon = "sb_sky_horizon";

    /// <summary>
    /// Sets the 「光影效果」 globals. <paramref name="sunShare"/> is the share of open-air light that shadows take away
    /// (0 = no shadow split; must be 0 whenever the scene light casts no shadow), <paramref name="wave"/> the wind
    /// (0 = still), <paramref name="glow"/> the emissive boost, <paramref name="water"/> 0/1, <paramref name="glint"/> the
    /// sun's reflection on water. Sky colours are sRGB, as the sky dome's.
    /// </summary>
    public static void ApplyEffects(float sunShare, Vector3 sunColor, Vector3 sunDirection, float wave, float glow, float water,
        float glint, Color zenith, Color horizon)
    {
        Ensure();
        RenderingServer.GlobalShaderParameterSet(SunShare, sunShare);
        RenderingServer.GlobalShaderParameterSet(SunColor, sunColor);
        RenderingServer.GlobalShaderParameterSet(SunDir, sunDirection.Normalized());
        RenderingServer.GlobalShaderParameterSet(Wave, wave);
        RenderingServer.GlobalShaderParameterSet(Glow, glow);
        RenderingServer.GlobalShaderParameterSet(Water, water);
        RenderingServer.GlobalShaderParameterSet(Glint, glint);
        var z = zenith.SrgbToLinear();
        var h = horizon.SrgbToLinear();
        RenderingServer.GlobalShaderParameterSet(Zenith, new Vector3(z.R, z.G, z.B));
        RenderingServer.GlobalShaderParameterSet(Horizon, new Vector3(h.R, h.G, h.B));
    }

    private static readonly List<(WeakReference<ShaderMaterial> Material, Shader Plain, Shader Effects, Shader Lit)> Tracked = [];
    private static bool _lit, _effects;

    /// <summary>Whether block and entity materials use their lit variant (only while the sun casts shadows).</summary>
    public static bool Lit => _lit;

    /// <summary>Whether materials not lit use their variant with wind and glow (only while one of those is on).</summary>
    public static bool Effects => _effects;

    /// <summary>
    /// Gives a block or entity material the variant of its shared shader that fits the current state, and keeps track
    /// of it so <see cref="SetVariant"/> can switch it later. All shaders are from a fixed set made once.
    /// </summary>
    /// <param name="plain">Unshaded, exactly the shader of before.</param>
    /// <param name="effects">Unshaded with wind and glow (may be <paramref name="plain"/> when it has neither).</param>
    /// <param name="lit">Lit: the sun adds its light and shadow in <c>light()</c>; also has wind and glow.</param>
    public static void Track(ShaderMaterial material, Shader plain, Shader effects, Shader lit)
    {
        material.Shader = Pick(plain, effects, lit);
        if (Tracked.Count > 64 && Tracked.Count % 64 == 0) Tracked.RemoveAll(t => !t.Material.TryGetTarget(out var m) || !GodotObject.IsInstanceValid(m));
        Tracked.Add((new WeakReference<ShaderMaterial>(material), plain, effects, lit));
    }

    private static Shader Pick(Shader plain, Shader effects, Shader lit) => _lit ? lit : _effects ? effects : plain;

    /// <summary>
    /// Switches every tracked material between its plain shader (the look and cost of before), its unshaded one with
    /// wind and glow, and its lit one. Under software rendering even a branch on a uniform that is off costs time
    /// (both sides run), so the cheap variant carries no effect code at all. A few hundred property changes; no
    /// shader is created.
    /// </summary>
    public static void SetVariant(bool lit, bool effects)
    {
        if (_lit == lit && _effects == effects) return;
        _lit = lit;
        _effects = effects;
        Tracked.RemoveAll(t => !t.Material.TryGetTarget(out var m) || !GodotObject.IsInstanceValid(m));
        foreach (var (reference, plain, withEffects, litShader) in Tracked)
            if (reference.TryGetTarget(out var material)) material.Shader = Pick(plain, withEffects, litShader);
    }

    /// <summary>Light for an entity standing in a cell, as MultiMesh custom data (r sky, g block).</summary>
    public static Color Instance(byte light) => new(BlockLighting.Sky(light) / 15f, BlockLighting.Block(light) / 15f, 0, 1);

    /// <summary>Light baked into an entity mesh's vertex colour: r sky, g = 1 − block, so a mesh without colours is in daylight.</summary>
    public static Color Vertex(byte light) => new(BlockLighting.Sky(light) / 15f, 1 - BlockLighting.Block(light) / 15f, 1, 1);
}
