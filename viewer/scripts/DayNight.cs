using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

/// <summary>
/// Time of day and the 「光影」 style. Keeps a game time (0–24,000 ticks, 6,000 = noon) that can stand still or flow
/// (a game day is 20 minutes at 1×), and from it the sky — a gradient dome, the client's sun and moon textures, stars —
/// and the light level every block, liquid and entity is multiplied by. Light levels come from the save; only the
/// game's lightmap is evaluated, through a handful of global shader uniforms (<see cref="LightingShader"/>).
/// Cooperates with <see cref="Weather"/>: rain and thunder darken the light the way the game does, lightning lights it up.
/// </summary>
public partial class DayNight : Node3D
{
    private static readonly Color NightZenith = new(.004f, .006f, .02f), ZenithBlue = new("6b9cf0");
    private Godot.Environment? _environment;
    private Weather? _weather;
    private DirectionalLight3D? _sun;
    private MeshInstance3D _dome = null!, _sunDisc = null!, _moonDisc = null!, _stars = null!;
    private Node3D _celestial = null!;
    private ShaderMaterial _domeMaterial = null!, _sunMaterial = null!, _moonMaterial = null!, _starMaterial = null!;
    private int _styleIndex;
    private double _time = DayCycle.Noon;
    private (long Tick, float Rain, float Thunder, float Flash, int Style, Color Sky)? _applied;
    private static Shader? _domeShader, _celestialShader;

    /// <summary>Time of day 0–24,000 (6,000 noon, 12,000 sunset, 18,000 midnight); setting it keeps the day.</summary>
    public double Time
    {
        get => (_time % DayCycle.DayLength + DayCycle.DayLength) % DayCycle.DayLength;
        set
        {
            _time = Math.Floor(_time / DayCycle.DayLength) * DayCycle.DayLength + (value % DayCycle.DayLength + DayCycle.DayLength) % DayCycle.DayLength;
            Update();
        }
    }

    /// <summary>Game time counted from the world's first day, as level.dat's DayTime (the day sets the moon phase).</summary>
    public double DayTime
    {
        get => _time;
        set { _time = Math.Max(0, value); Update(); }
    }

    /// <summary>Whether time moves on by itself (「時間流動」).</summary>
    public bool Flowing { get; set; } = true;

    /// <summary>Speed while flowing: 1 = the game's 20-minute day.</summary>
    public double Speed { get; set; } = 1;

    public LightStyle Style => LightStyle.All[_styleIndex];

    /// <summary>Index into <see cref="LightStyle.All"/>: 0 原版, 1 柔和, 2 暖色夜晚, 3 不套用光照.</summary>
    public int StyleIndex
    {
        get => _styleIndex;
        set { _styleIndex = Math.Clamp(value, 0, LightStyle.All.Count - 1); Update(); }
    }

    /// <param name="sun">Pixels of environment/sun.png and moon_phases.png from the client JAR; null draws plain discs.</param>
    internal void Configure(Godot.Environment environment, Weather weather, DirectionalLight3D? sunLight, Texture2D? sun, Texture2D? moon)
    {
        _environment = environment;
        _weather = weather;
        _sun = sunLight;
        weather.SkyHandledElsewhere = true;
        LightingShader.Ensure();
        _domeShader ??= new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled, depth_draw_never, fog_disabled, shadows_disabled;
            uniform vec3 zenith : source_color;
            uniform vec3 horizon : source_color;
            uniform vec4 glow : source_color;
            uniform vec3 sun_dir;
            varying vec3 dir;
            void vertex() {
                dir = VERTEX;
            }
            void fragment() {
                vec3 d = normalize(dir);
                vec3 c = mix(horizon, zenith, smoothstep(0.0, 0.55, d.y));
                c = mix(c, horizon * 0.55, smoothstep(0.0, -0.35, d.y));
                float toward = max(dot(normalize(vec3(d.x, 0.0, d.z) + 0.0001), normalize(vec3(sun_dir.x, 0.0, sun_dir.z) + 0.0001)), 0.0);
                c = mix(c, glow.rgb, glow.a * pow(toward, 3.0) * (1.0 - smoothstep(0.0, 0.45, abs(d.y - 0.05))));
                ALBEDO = c;
            }
            """ };
        _celestialShader ??= new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, blend_add, cull_disabled, depth_draw_never, fog_disabled, shadows_disabled;
            uniform sampler2D tex : source_color, filter_nearest;
            uniform bool textured = false;
            uniform bool disc = false;
            uniform vec4 color : source_color = vec4(1.0);
            uniform vec4 uv_rect = vec4(0.0, 0.0, 1.0, 1.0);
            varying float above;
            void vertex() {
                // Below the horizon the ground would hide them in the game; here it is often open (a floating selection).
                vec3 d = normalize((MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz - CAMERA_POSITION_WORLD);
                above = smoothstep(-0.03, 0.06, d.y);
            }
            void fragment() {
                vec4 t = textured ? texture(tex, uv_rect.xy + UV * uv_rect.zw) : vec4(1.0);
                if (disc) t.rgb *= 1.0 - smoothstep(0.38, 0.5, length(UV - 0.5));
                ALBEDO = t.rgb * color.rgb;
                ALPHA = color.a * above;
            }
            """ };
        // Drawn first among see-through things (the dome writes no depth), then sun, moon and stars, then the rest.
        _domeMaterial = new ShaderMaterial { Shader = _domeShader, RenderPriority = (int)Material.RenderPriorityMin };
        _dome = new MeshInstance3D
        {
            Name = "SkyDome", Mesh = new SphereMesh { Radius = 10, Height = 20, RadialSegments = 16, Rings = 8 },
            MaterialOverride = _domeMaterial, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin = 16384
        };
        AddChild(_dome);
        _celestial = new Node3D { Name = "Celestial" };
        AddChild(_celestial);
        // The game draws the sun 30 and the moon 20 units wide at a distance of 100.
        _sunMaterial = Celestial(sun, new Rect2(0, 0, 1, 1));
        _sunDisc = Quad("Sun", 100, 15, _sunMaterial);
        _moonMaterial = Celestial(moon, new Rect2(0, 0, .25f, .5f));
        _moonDisc = Quad("Moon", -100, 10, _moonMaterial);
        _starMaterial = Celestial(null, new Rect2(0, 0, 1, 1));
        _starMaterial.SetShaderParameter("disc", false);   // stars are plain squares, like the game's
        _stars = new MeshInstance3D { Name = "Stars", Mesh = Stars(), MaterialOverride = _starMaterial, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin = 16384 };
        _celestial.AddChild(_stars);
        _applied = null;
        Update();
    }

    private ShaderMaterial Celestial(Texture2D? texture, Rect2 rect)
    {
        var material = new ShaderMaterial { Shader = _celestialShader, RenderPriority = (int)Material.RenderPriorityMin + 1 };
        if (texture is not null) material.SetShaderParameter("tex", texture);
        material.SetShaderParameter("textured", texture is not null);
        material.SetShaderParameter("disc", texture is null);
        material.SetShaderParameter("uv_rect", new Vector4(rect.Position.X, rect.Position.Y, rect.Size.X, rect.Size.Y));
        return material;
    }

    private MeshInstance3D Quad(string name, float height, float half, Material material)
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[] { new(-half, height, -half), new(half, height, -half), new(half, height, half), new(-half, height, half) };
        arrays[(int)Mesh.ArrayType.TexUV] = new Vector2[] { new(0, 0), new(1, 0), new(1, 1), new(0, 1) };
        arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2, 0, 2, 3 };
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        var instance = new MeshInstance3D { Name = name, Mesh = mesh, MaterialOverride = material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin = 16384 };
        _celestial.AddChild(instance);
        return instance;
    }

    /// <summary>1,500 small quads scattered over a sphere of radius 100, like the game's star field (fixed seed).</summary>
    private static ArrayMesh Stars()
    {
        var random = new Random(10842);
        var vertices = new List<Vector3>();
        var indices = new List<int>();
        for (int i = 0; i < 1500; i++)
        {
            var p = new Vector3((float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1);
            float size = .15f + (float)random.NextDouble() * .1f, spin = (float)(random.NextDouble() * Math.PI * 2);
            if (p.LengthSquared() <= .01f || p.LengthSquared() >= 1) continue;
            var centre = p.Normalized() * 100;
            var normal = centre.Normalized();
            var side = normal.Cross(Mathf.Abs(normal.Y) > .9f ? Vector3.Right : Vector3.Up).Normalized().Rotated(normal, spin) * size;
            var up = normal.Cross(side);
            int start = vertices.Count;
            vertices.AddRange([centre - side - up, centre + side - up, centre + side + up, centre - side + up]);
            indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    public override void _Process(double delta)
    {
        if (_environment is null) return;
        if (Flowing) DayTime = _time + Math.Min(delta, .25) * 20 * Speed;
        if (GetViewport()?.GetCamera3D() is { } camera)
        {
            // Centred on the camera and just inside its far plane, so everything in the scene is in front of the sky.
            // Dome radius 10 → 85 % of the far distance; sun, moon and stars (radius 100) → 75 %.
            _dome.GlobalTransform = new Transform3D(Basis.Identity.Scaled(Vector3.One * camera.Far * .085f), camera.GlobalPosition);
            _celestial.GlobalTransform = new Transform3D(_celestial.Basis.Orthonormalized().Scaled(Vector3.One * camera.Far * .0075f), camera.GlobalPosition);
        }
        Update();
    }

    /// <summary>
    /// Applies everything again even if nothing changed here. The light uniforms are global, so another preview window
    /// may have set them for its own time; called when this window gets the focus.
    /// </summary>
    public void Refresh()
    {
        _applied = null;
        Update();
    }

    /// <summary>Applies the current time, weather and style, if anything visible changed since last time.</summary>
    private void Update()
    {
        if (_environment is null || _weather is null) return;
        double rain = _weather.RainLevel, thunder = _weather.ThunderLevel, flash = _weather.Flash;
        var style = Style;
        // Whole ticks are enough: at 1× the light changes far too slowly to see a step.
        var key = ((long)_time, (float)Math.Round(rain, 2), (float)Math.Round(thunder, 2), (float)Math.Round(flash, 2), _styleIndex, _weather.Sky);
        if (_applied == key) return;
        _applied = key;

        double darken = style.Enabled ? DayCycle.SkyDarken(_time, rain, thunder) : 1;
        LightingShader.Apply(style, darken, flash);
        _weather.LightmapHandlesRain = style.Enabled;
        _weather.ExtraFog = (float)style.Fog;

        var sky = _weather.Sky;   // the weather's daytime horizon colour
        Color horizon, zenith;
        var flashColor = new Color("e8ecff");
        float flashBlend = (float)flash * .7f;
        if (!style.Enabled)
        {
            // 不套用光照: the flat sky of before, no sun, moon or stars.
            horizon = zenith = sky.Lerp(flashColor, flashBlend);
            _celestial.Visible = false;
            _domeMaterial.SetShaderParameter("glow", new Color(0, 0, 0, 0));
        }
        else
        {
            float bright = (float)DayCycle.SkyBrightness(_time), floor = (float)style.NightSkyFloor;
            // The game's fog colour: × (b·0.94 + 0.06), blue × (b·0.91 + 0.09).
            horizon = new Color(sky.R * (bright * (1 - floor) + floor), sky.G * (bright * (1 - floor) + floor),
                sky.B * (bright * (1 - floor * 1.5f) + floor * 1.5f));
            var dayZenith = sky.Lerp(ZenithBlue, .6f * (1 - (float)rain));
            zenith = NightZenith.Lerp(dayZenith, bright);
            var glow = DayCycle.SunsetGlow(_time) is { } g && rain < .99
                ? new Color((float)g.R, (float)g.G, (float)g.B, (float)(g.A * (1 - rain)))
                : new Color(0, 0, 0, 0);
            horizon = horizon.Lerp(new Color(glow.R, glow.G, glow.B), glow.A * .25f).Lerp(flashColor, flashBlend);
            zenith = zenith.Lerp(flashColor, flashBlend * .6f);
            _domeMaterial.SetShaderParameter("glow", glow);
            var (sx, sy, sz) = DayCycle.SunDirection(_time);
            _domeMaterial.SetShaderParameter("sun_dir", new Vector3((float)sx, (float)sy, (float)sz));

            _celestial.Visible = true;
            _celestial.Basis = new Basis(Vector3.Back, (float)(DayCycle.CelestialAngle(_time) * Math.PI * 2)).Scaled(_celestial.Basis.Scale);
            float clear = 1 - (float)rain;   // the game fades sun, moon and stars out in rain
            _sunMaterial.SetShaderParameter("color", new Color(1, 1, 1, clear));
            int phase = DayCycle.MoonPhase((long)_time);
            _moonMaterial.SetShaderParameter("uv_rect", new Vector4(phase % 4 * .25f, phase / 4 * .5f, .25f, .5f));
            _moonMaterial.SetShaderParameter("color", new Color(1, 1, 1, clear));
            float stars = (float)DayCycle.VisibleStars(_time, rain);
            _stars.Visible = stars > .005f;
            _starMaterial.SetShaderParameter("color", new Color(1, 1, 1, stars));
        }
        _domeMaterial.SetShaderParameter("zenith", zenith);
        _domeMaterial.SetShaderParameter("horizon", horizon);
        _environment.BackgroundColor = horizon;
        _environment.FogLightColor = horizon;
        // Shaded materials (the simplified look without the client JAR) follow the daylight through the scene light.
        float day = (float)((darken - .2) / .8);
        if (_sun is not null) _sun.LightEnergy = .8f * day;
        _environment.AmbientLightEnergy = .7f * (.25f + .75f * day);
        var open = Lightmap.Color(15, 0, DayCycle.SkyFactor(darken, flash), Lightmap.SkyLightColor(darken, style), style);
        _weather.NightLight = (float)((open.R + open.G + open.B) / 3);
        _weather.Refresh();
    }
}
