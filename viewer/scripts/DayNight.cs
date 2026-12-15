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
    private ShaderEffects _effects = ShaderEffects.None;
    private bool _hidden;
    private double _time = DayCycle.Noon;
    private (long Tick, float Rain, float Thunder, float Flash, int Style, Color Sky, ShaderEffects Fx, (bool Hidden, int View) View)? _applied;
    private Transform3D _sunRest;
    private bool _sceneLightShades;
    private Vector3 _lightDirection;
    private static int _atlasSize;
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

    /// <summary>
    /// Index into <see cref="LightStyle.All"/>: 0 原版, 1 柔和, 2 暖色夜晚, 3 不套用光照, 4 高品質, 5 高品質・電影感.
    /// Choosing a style sets <see cref="Effects"/> to that style's own (none for 原版, 柔和 and 暖色夜晚), with one
    /// exception: a <see cref="Parked"/> choice comes back when its style is the next one picked. Switching to
    /// 「不套用光照」 parks the lit style and its switches (they stay shown, greyed); a slow computer's fallback to 原版
    /// parks the remembered choice. Any other pick drops the parked choice, so no style gets another's switches.
    /// </summary>
    public int StyleIndex
    {
        get => _styleIndex;
        set
        {
            int previous = _styleIndex;
            bool wasLit = Style.Enabled;
            _styleIndex = Math.Clamp(value, 0, LightStyle.All.Count - 1);
            if (!Style.Enabled)
            {
                if (wasLit) Parked = (previous, _effects);
            }
            else
            {
                _effects = Parked is { } p && p.Style == _styleIndex ? p.Effects : Style.Effects ?? ShaderEffects.None;
                Parked = null;
            }
            Update();
        }
    }

    /// <summary>A style and its switches set aside, given back if that style is picked next (see <see cref="StyleIndex"/>).</summary>
    public (int Style, ShaderEffects Effects)? Parked { get; set; }

    /// <summary>
    /// Camera distance to the point it looks at, in blocks: the haze is kept thin in front of that point, and the
    /// shadow reach stretches to cover it within the quality's limits. Applied in steps of about 5 %.
    /// </summary>
    public double ViewDistance
    {
        get => _viewDistance;
        set
        {
            int step = (int)Math.Round(Math.Log(Math.Max(value, 1)) * 20);
            _viewDistance = value;
            if (step != _viewStep) { _viewStep = step; Update(); }
        }
    }
    private double _viewDistance = 64;
    private int _viewStep;

    /// <summary>Whether the shadows (when on) reach the point the camera looks at.</summary>
    public bool ShadowsReachView => ShadowSettings.For(_effects.Quality).Covers(_viewDistance);

    /// <summary>Times the shared shadow map was resized (tests: it must not change at dusk and dawn).</summary>
    public static int AtlasChanges { get; private set; }

    /// <summary>The 「光影效果」 switches in use; any lit style can take them. Changing them only sets uniforms.</summary>
    public ShaderEffects Effects
    {
        get => _effects;
        set { _effects = value; Update(); }
    }

    /// <summary>The effects that actually apply: none under 「不套用光照」.</summary>
    public ShaderEffects ActiveEffects => Style.Enabled ? _effects : ShaderEffects.None;

    /// <summary>
    /// Set while the window shows nothing (minimised or hidden): the shadow map is not drawn then, since Godot would
    /// otherwise render it every frame for no one.
    /// </summary>
    public bool Hidden
    {
        get => _hidden;
        set { if (_hidden != value) { _hidden = value; Update(); } }
    }

    /// <summary>Whether the scene light currently casts shadows (for tests and the memory probe).</summary>
    public bool CastsShadows => _sun is { ShadowEnabled: true, Visible: true };

    /// <param name="sun">Pixels of environment/sun.png and moon_phases.png from the client JAR; null draws plain discs.</param>
    internal void Configure(Godot.Environment environment, Weather weather, DirectionalLight3D? sunLight, Texture2D? sun, Texture2D? moon)
    {
        _environment = environment;
        _weather = weather;
        _sun = sunLight;
        if (sunLight is not null) _sunRest = sunLight.Transform;
        // Without the client JAR (no sun texture either) the terrain uses shaded materials that need the scene light;
        // with it every block and entity shader is lit by the light only for the 「光影效果」.
        _sceneLightShades = sun is null;
        weather.SkyHandledElsewhere = true;
        LightingShader.Ensure();
        _domeShader ??= new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled, depth_draw_never, fog_disabled, shadows_disabled;
            uniform vec3 zenith : source_color;
            uniform vec3 horizon : source_color;
            uniform vec4 glow : source_color;
            uniform vec3 sun_dir;
            uniform vec3 light_dir = vec3(0.0, 1.0, 0.0);
            uniform vec4 shafts : source_color = vec4(0.0);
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
                if (shafts.a > 0.0) {
                    // 「光束」: soft rays fanning out from the sun or moon, and a halo; drawn in the sky only.
                    vec3 s = normalize(light_dir);
                    float facing = dot(d, s);
                    if (facing > 0.0) {
                        vec3 u = normalize(cross(s, abs(s.y) > 0.9 ? vec3(1.0, 0.0, 0.0) : vec3(0.0, 1.0, 0.0)));
                        vec3 v = cross(s, u);
                        float angle = atan(dot(d, v), dot(d, u)) + TIME * 0.01;
                        float rays = 0.5 + 0.5 * sin(angle * 9.0 + 1.7 * sin(angle * 4.0)) * sin(angle * 13.0 - 0.8);
                        float above = smoothstep(-0.12, 0.04, d.y);
                        c += shafts.rgb * shafts.a * above * (pow(facing, 7.0) * rays * 0.45 + pow(facing, 60.0) * 0.6);
                    }
                }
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
        var fx = ActiveEffects;
        var key = ((long)_time, (float)Math.Round(rain, 2), (float)Math.Round(thunder, 2), (float)Math.Round(flash, 2), _styleIndex, _weather.Sky, fx, (_hidden, _viewStep));
        if (_applied == key) return;
        _applied = key;

        double darken = style.Enabled ? DayCycle.SkyDarken(_time, rain, thunder) : 1;
        LightingShader.Apply(style, darken, flash);
        _weather.LightmapHandlesRain = style.Enabled;
        var look = style.Look;
        double tilt = look?.SunTilt ?? (fx.Shadows ? 25 : 0);
        // The haze starts behind what the camera looks at, so that stays clear; Weather hands it over to rain.
        _weather.ExtraFog = (float)style.Fog;
        var haze = fx.Haze ? SunLight.HazeFog(_time, 0, look?.HazeDensity ?? ShaderLook.PlainHazeDensity, _viewDistance) : (0, 0, 0);
        _weather.Haze = ((float)haze.Begin, (float)haze.End, (float)haze.Amount);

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
            var (sx, sy, sz) = SunLight.SunDirection(_time, tilt);
            _domeMaterial.SetShaderParameter("sun_dir", new Vector3((float)sx, (float)sy, (float)sz));

            _celestial.Visible = true;
            // The sun's circle, tilted toward the south when the style (or the shadows) ask for it; 0 is the game's.
            _celestial.Basis = (new Basis(Vector3.Right, (float)(tilt * Math.PI / 180)) *
                new Basis(Vector3.Back, (float)(DayCycle.CelestialAngle(_time) * Math.PI * 2))).Scaled(_celestial.Basis.Scale);
            float clear = 1 - (float)rain;   // the game fades sun, moon and stars out in rain
            // With 「泛光」 the sun and moon are drawn brighter than white, so the glow picks them up.
            float sunBoost = fx.Bloom ? 2.4f : 1, moonBoost = fx.Bloom ? 1.5f : 1;
            _sunMaterial.SetShaderParameter("color", new Color(sunBoost, sunBoost, sunBoost, clear));
            int phase = DayCycle.MoonPhase((long)_time);
            _moonMaterial.SetShaderParameter("uv_rect", new Vector4(phase % 4 * .25f, phase / 4 * .5f, .25f, .5f));
            _moonMaterial.SetShaderParameter("color", new Color(moonBoost, moonBoost, moonBoost, clear));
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
        ApplyEffects(fx, look, tilt, rain, thunder, zenith, horizon, day);
        _weather.Refresh();
    }

    /// <summary>
    /// The 「光影效果」: the shadow-casting light, the effect globals, the sky's shafts, and the Environment's glow,
    /// tonemap, colour grade and haze. Only uniforms, light and Environment properties change here.
    /// </summary>
    private void ApplyEffects(ShaderEffects fx, ShaderLook? look, double tilt, double rain, double thunder, Color zenith, Color horizon, float day)
    {
        if (_environment is null || _weather is null) return;
        var light = SunLight.Shadow(_time, rain, thunder, tilt, look?.ShadowDepth ?? ShaderLook.PlainShadowDepth);
        var visible = SunLight.Shadow(_time, rain, thunder, tilt);   // how much the sun shows, for the glint on water
        var direction = new Vector3((float)light.X, (float)light.Y, (float)light.Z).Normalized();
        var color = new Vector3((float)light.Color.R, (float)light.Color.G, (float)light.Color.B);
        var settings = ShadowSettings.For(fx.Quality);
        // While 「陰影」 is on, the shadow map and the lit shader variant stay as they are all day: at dusk and dawn
        // (strength about 0) and while minimised only the light's shadow is switched off. Resizing the map or swapping
        // shaders there made memory climb (the software renderer keeps what it once allocated).
        bool shadowsOn = fx.Shadows && _sun is not null;
        bool shadows = shadowsOn && light.Strength > .01 && !_hidden;
        if (_sun is not null)
        {
            if (shadowsOn)
            {
                SetAtlas(settings.AtlasSize);
                _sun.ShadowEnabled = shadows;
                _sun.DirectionalShadowMode = settings.Splits > 1 ? DirectionalLight3D.ShadowMode.Parallel2Splits : DirectionalLight3D.ShadowMode.Orthogonal;
                _sun.DirectionalShadowMaxDistance = (float)settings.Reach(_viewDistance);
                _sun.DirectionalShadowBlendSplits = settings.Splits > 1;
                _sun.DirectionalShadowFadeStart = .85f;
                _sun.ShadowBias = .03f;
                _sun.ShadowNormalBias = 1.2f;
                _sun.LightColor = new Color(color.X, color.Y, color.Z);
                _sun.LightEnergy = Mathf.Max(.8f * day, .02f);
                // Turn the light only in steps of about a quarter degree: at 1× that is every second or so, and the
                // shadow edges do not crawl a little every frame.
                var stepped = (direction * 230).Round() / 230;
                if (!stepped.IsEqualApprox(_lightDirection))
                {
                    _lightDirection = stepped;
                    var forward = -stepped.Normalized();
                    _sun.GlobalBasis = Basis.LookingAt(forward, Mathf.Abs(forward.Z) > .95f ? Vector3.Up : Vector3.Back);
                }
            }
            else if (_sun.ShadowEnabled || _lightDirection != Vector3.Zero)
            {
                _sun.ShadowEnabled = false;
                _sun.Transform = _sunRest;
                _sun.LightColor = Colors.White;
                _lightDirection = Vector3.Zero;
                SetAtlas(0);
            }
        }
        // Hidden when nothing needs it (with the JAR it only serves the shadows and the haze's sun scatter); with no
        // shadow to draw the lit shaders then skip their light pass.
        if (_sun is not null) _sun.Visible = shadows || fx.Haze || _sceneLightShades;
        // The block and entity materials take their lit shader variant while 「陰影」 is on, and the variant with wind
        // and glow while one of those is on; otherwise the plain shaders of before.
        LightingShader.SetVariant(shadowsOn, fx.Waving || fx.Bloom);
        float glint = fx.Water ? (float)(visible.Strength * (visible.Moon ? .25 : 1)) : 0;
        LightingShader.ApplyEffects(shadows ? (float)light.Strength : 0, color, direction,
            fx.Waving ? (float)SunLight.Wind(rain, thunder) : 0, fx.Bloom ? 1 : 0, fx.Water ? 1 : 0, glint, zenith, horizon);

        float shafts = fx.SunShafts ? (float)SunLight.Shafts(_time, rain) : 0;
        _domeMaterial.SetShaderParameter("light_dir", direction);
        _domeMaterial.SetShaderParameter("shafts", new Color(color.X, color.Y * .95f, color.Z * .85f, shafts));

        // Glow on what is brighter than white (the boosted sun, emissive blocks, lava, the glint on water).
        _environment.GlowEnabled = fx.Bloom;
        if (fx.Bloom)
        {
            _environment.GlowIntensity = (float)(look?.GlowIntensity ?? .6);
            _environment.GlowStrength = 1;
            _environment.GlowBloom = (float)(look?.GlowBloom ?? 0);
            _environment.GlowHdrThreshold = 1;
            _environment.GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Additive;
        }
        _environment.FogSunScatter = fx.Haze ? .3f : 0;
        // Tonemap and grade belong to the high-quality styles; the grade also keeps the tonemap in Godot's
        // post-process pass, where the sun pass (added in sRGB) is already summed.
        _environment.TonemapMode = look?.Tonemap switch
        {
            ShaderTonemap.Filmic => Godot.Environment.ToneMapper.Filmic,
            ShaderTonemap.Aces => Godot.Environment.ToneMapper.Aces,
            _ => Godot.Environment.ToneMapper.Linear
        };
        _environment.TonemapExposure = (float)(look?.Exposure ?? 1);
        _environment.TonemapWhite = (float)(look?.White ?? 1);
        _weather.Grade = look is null ? null : ((float)look.Brightness, (float)look.Contrast, (float)look.Saturation);
    }

    /// <summary>
    /// Sizes the shared directional shadow map; 0 lets go of it (Godot frees the texture when the size changes and
    /// makes it again only for a light that casts shadows).
    /// </summary>
    private static void SetAtlas(int size)
    {
        int wanted = size > 0 ? size : 256;
        if (_atlasSize == wanted || (size == 0 && _atlasSize == 0)) return;
        _atlasSize = wanted;
        AtlasChanges++;
        RenderingServer.DirectionalShadowAtlasSetSize(wanted, true);
    }
}
