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
    /// Evaluated per vertex, so the extra cost per pixel is one multiply.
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

    /// <summary>Light for an entity standing in a cell, as MultiMesh custom data (r sky, g block).</summary>
    public static Color Instance(byte light) => new(BlockLighting.Sky(light) / 15f, BlockLighting.Block(light) / 15f, 0, 1);

    /// <summary>Light baked into an entity mesh's vertex colour: r sky, g = 1 − block, so a mesh without colours is in daylight.</summary>
    public static Color Vertex(byte light) => new(BlockLighting.Sky(light) / 15f, 1 - BlockLighting.Block(light) / 15f, 1, 1);
}
