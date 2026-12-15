using Godot;

namespace Shadowbox.Viewer;

public enum WeatherKind { Clear, Rain, Thunder, Snow }

/// <summary>
/// Weather that can be changed at any moment: clear, rain, thunderstorm or snow, with a strength. It is drawn the
/// way the game draws it — sheets of the client's own rain.png / snow.png in the columns around the camera, each
/// starting at the highest block of its column, so it does not rain under a roof — and eases in and out over a few
/// seconds as the game's rain level does. The sky, fog and overall brightness follow. With "rain", cold biomes get
/// snow and dry ones nothing, as in the game; "snow" forces snow everywhere. Nothing in the world is changed.
/// </summary>
public partial class Weather : Node3D
{
    private const int Radius = 10;
    private static readonly Color ClearSky = new("a1c9f2"), RainSky = new("78879a"), StormSky = new("59626f"), SnowSky = new("c3ccd6");

    private Godot.Environment? _environment;
    private MeshInstance3D _sheets = null!, _bolt = null!;
    private ShaderMaterial _material = null!;
    private SpriteParticles? _particles;
    private int _width, _depth, _floor = 63;
    private int[] _top = [];
    private byte[] _fall = [];     // 0 none, 1 rain, 2 snow
    private float _level, _storm, _snow, _flash, _boltTime, _nextBolt = 4, _splashClock;
    private Vector3 _builtAt = new(float.MaxValue, 0, 0);
    private WeatherKind _builtKind;
    private readonly Random _random = new(11);

    public WeatherKind Kind { get; private set; }
    /// <summary>0–1: how heavy the rain or snow is once it has eased in.</summary>
    public float Strength { get; private set; } = 1;
    /// <summary>How much of the requested weather has arrived, 0–1.</summary>
    public float Level => _level;
    /// <summary>The kind of rain or snow sheets now drawn (it follows <see cref="Kind"/> once little is falling).</summary>
    public WeatherKind Showing => _builtKind;
    /// <summary>How much of what falls is snow, 0–1.</summary>
    public float SnowAmount => _snow;
    /// <summary>Seconds for weather to arrive or clear; the game's is 5.</summary>
    public float EaseSeconds { get; set; } = 5;
    /// <summary>Where the view is centred; rain splashes land around it.</summary>
    public Vector3 Focus { get; set; }
    public int Lightning { get; private set; }

    /// <summary>The game's rain level (0–1), snow included: it darkens the light and hides the sun.</summary>
    public float RainLevel => _level;
    /// <summary>The game's thunder level (0–1).</summary>
    public float ThunderLevel => _storm * _level;
    /// <summary>Lightning flash, 0–1.</summary>
    public float Flash { get; private set; }
    /// <summary>The weather's daytime sky colour, before night and lightning.</summary>
    public Color Sky { get; private set; } = ClearSky;
    /// <summary>Set by <see cref="DayNight"/>: the sky colour is drawn there, with the time of day.</summary>
    internal bool SkyHandledElsewhere { get; set; }
    /// <summary>Set by <see cref="DayNight"/> while lighting is on: rain darkens the light there, as in the game.</summary>
    internal bool LightmapHandlesRain { get; set; }
    /// <summary>Fog of the 「光影」 style, added to the weather's.</summary>
    internal float ExtraFog { get; set; }

    /// <summary>
    /// The 「薄霧」 haze as a depth fog (begin and end in blocks from the camera, most fog 0–1), used while there is no
    /// weather or style fog; it starts behind what the camera looks at, so that stays clear.
    /// </summary>
    internal (float Begin, float End, float Amount) Haze { get; set; }
    /// <summary>
    /// Colour grade of a high-quality 「光影」 style (brightness, contrast, saturation), combined with the weather's own
    /// adjustment; null for the other styles.
    /// </summary>
    internal (float Brightness, float Contrast, float Saturation)? Grade { get; set; }
    /// <summary>Brightness of open-air light (night makes rain and snow darker too).</summary>
    internal float NightLight { get; set; } = 1;

    /// <summary>
    /// Jumps to the requested weather without easing, sheets included (a rebuilt view keeps what was on screen).
    /// </summary>
    public void Settle()
    {
        _level = Kind == WeatherKind.Clear ? 0 : Strength;
        _storm = Kind == WeatherKind.Thunder ? 1 : 0;
        _snow = Kind == WeatherKind.Snow ? 1 : 0;
        if (Kind != WeatherKind.Clear)
        {
            _builtKind = Kind;
            _builtAt = new(float.MaxValue, 0, 0);
        }
        if (_environment is not null) Apply();
    }

    /// <summary>Applies the settings above at once, even when the weather itself is settled.</summary>
    internal void Refresh()
    {
        if (_environment is not null) Apply();
    }

    public void Set(WeatherKind kind, float strength = 1)
    {
        Kind = kind;
        Strength = Mathf.Clamp(strength, 0, 1);
    }

    /// <param name="rain">Pixels of environment/rain.png and snow.png from the client JAR; null draws plain streaks and dots.</param>
    internal void Configure(Godot.Environment environment, Image? rain, Image? snow, SpriteParticles? particles)
    {
        _environment = environment;
        _particles = particles;
        var shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled, depth_draw_never;
            uniform sampler2D rain : source_color, filter_nearest, repeat_enable;
            uniform sampler2D snow : source_color, filter_nearest, repeat_enable;
            uniform float level = 0.0;
            uniform float light = 1.0;
            void fragment() {
                // COLOR: r = this column's speed, g = its phase, b = 1 for snow, a = fade with distance.
                float ticks = TIME * 20.0;
                vec4 texel;
                if (COLOR.b < 0.5) {
                    texel = texture(rain, vec2(UV.x, UV.y - ticks * (3.0 + COLOR.r) / 32.0 + COLOR.g * 8.0));
                    texel.a *= (COLOR.a * 0.5 + 0.5) * level;
                } else {
                    texel = texture(snow, vec2(UV.x + COLOR.g * 4.0 + ticks * 0.01 * (COLOR.r - 0.5),
                        UV.y - ticks / 512.0 * (1.0 + COLOR.r) + COLOR.g * 8.0));
                    texel.a *= (COLOR.a * 0.3 + 0.5) * level;
                }
                ALBEDO = texel.rgb * light;
                ALPHA = texel.a;
            }
            """ };
        _material = new ShaderMaterial { Shader = shader };
        _material.SetShaderParameter("rain", Sheet(rain, false));
        _material.SetShaderParameter("snow", Sheet(snow, true));
        _sheets = new MeshInstance3D { Name = "Precipitation", MaterialOverride = _material, Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_sheets);
        _bolt = new MeshInstance3D
        {
            Name = "Lightning", Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(.92f, .94f, 1, .85f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                DisableFog = true
            }
        };
        AddChild(_bolt);
        Apply();
    }

    private static ImageTexture Sheet(Image? image, bool snow)
    {
        if (image is not null) return ImageTexture.CreateFromImage(image);
        // Stand-in for previews opened without the client JAR.
        var made = Image.CreateEmpty(64, 256, false, Image.Format.Rgba8);
        var random = new Random(snow ? 5 : 3);
        for (int i = 0; i < (snow ? 160 : 70); i++)
        {
            int x = random.Next(64), y = random.Next(256), length = snow ? 2 : 14 + random.Next(18);
            for (int d = 0; d < length; d++)
                made.SetPixel(snow ? (x + d % 2) % 64 : x, (y + (snow ? d / 2 : d)) % 256, snow ? new Color(1, 1, 1, .9f) : new Color(.45f, .55f, .9f, .6f));
        }
        return ImageTexture.CreateFromImage(made);
    }

    /// <summary>
    /// Tells the weather where the ground is. <paramref name="top"/> holds, per column of the scene (x + z·width),
    /// the highest block rain lands on (int.MinValue where unknown); <paramref name="fall"/> what falls there in
    /// rain: 0 nothing, 1 rain, 2 snow.
    /// </summary>
    public void SetSurface(int width, int depth, int[] top, byte[] fall)
    {
        (_width, _depth, _top, _fall) = (width, depth, top, fall);
        var known = top.Where(y => y != int.MinValue).ToArray();
        _floor = known.Length > 0 ? known.Min() : 63;
        _builtAt = new(float.MaxValue, 0, 0);
    }

    /// <summary>Raises a column, for things drawn outside the saved terrain (a machine replay).</summary>
    public void Cover(int x, int z, int y)
    {
        if ((uint)x < _width && (uint)z < _depth && _top[x + z * _width] < y) _top[x + z * _width] = y;
    }

    private (int Top, int Fall) Column(int x, int z)
    {
        if ((uint)x >= _width || (uint)z >= _depth) return (_floor, 1);
        int top = _top[x + z * _width];
        return (top == int.MinValue ? _floor : top, _fall[x + z * _width]);
    }

    public override void _Process(double delta)
    {
        if (_environment is null) return;
        float dt = (float)Math.Min(delta, .25), step = EaseSeconds <= 0 ? 1 : dt / EaseSeconds;
        float level = Kind == WeatherKind.Clear ? 0 : Strength;
        bool settled = Mathf.IsEqualApprox(_level, level) && _level == 0 && _storm == 0 && _flash == 0 && !_bolt.Visible;
        if (settled && !_sheets.Visible) return;   // clear and calm: nothing to draw or update
        _level = Mathf.MoveToward(_level, level, step);
        _storm = Mathf.MoveToward(_storm, Kind == WeatherKind.Thunder ? 1 : 0, step);
        _snow = Mathf.MoveToward(_snow, Kind == WeatherKind.Snow ? 1 : 0, step);
        // The kind of sheet only switches while little is falling, so rain does not turn to snow in mid-air; with no
        // easing (EaseSeconds 0) it switches at once, or the level would jump up and be pulled down every frame.
        if (_builtKind != Kind && Kind != WeatherKind.Clear && (EaseSeconds <= 0 || _level < .05f || (_builtKind == WeatherKind.Snow) == (Kind == WeatherKind.Snow)))
        {
            _builtKind = Kind;
            _builtAt = new(float.MaxValue, 0, 0);
        }
        if (_builtKind != Kind && Kind != WeatherKind.Clear) _level = Mathf.MoveToward(_level, 0, step * 2);

        Thunder(dt);
        Apply();
        _sheets.Visible = _level > .001f;
        if (!_sheets.Visible) return;
        if (GetViewport()?.GetCamera3D() is not { } camera) return;
        var eye = camera.GlobalPosition;
        if (eye.DistanceSquaredTo(_builtAt) > .04f) Build(eye);
        Splashes(dt);
    }

    /// <summary>Ease progress (level ÷ strength) at which the haze has faded out and the weather's own fog starts.</summary>
    internal const float HazeHandover = .25f;

    private void Apply()
    {
        var sky = ClearSky.Lerp(RainSky, _level * (1 - _snow)).Lerp(SnowSky, _level * _snow).Lerp(StormSky, _storm * _level);
        float flash = _flash > 0 ? Mathf.Clamp(_flash * 6, 0, 1) : 0;
        Sky = sky;
        Flash = flash;
        if (!SkyHandledElsewhere)
        {
            _environment!.BackgroundColor = sky.Lerp(new Color("e8ecff"), flash * .7f);
            _environment.FogLightColor = _environment.BackgroundColor;
        }
        float weatherFog = .0035f * _level * (1 + _snow) * (1 + _storm * .5f);
        bool hazy = Haze.Amount > .001f && ExtraFog <= 0;
        // How far the weather has eased in or out (0–1), whatever the strength slider says: steady rain at any
        // strength is past the hand-over and gets its full fog.
        float progress = Strength > .001f ? Math.Min(_level / Strength, 1) : 1;
        if (!hazy || progress >= HazeHandover)
        {
            // Rain, snow and the style's own fog: exponential, as before. With the haze on, the weather's fog grows
            // from nothing after the hand-over, so neither fog jumps.
            if (hazy) weatherFog *= (progress - HazeHandover) / (1 - HazeHandover);
            _environment!.FogMode = Godot.Environment.FogModeEnum.Exponential;
            _environment.FogEnabled = weatherFog > 0 || ExtraFog > 0;
            _environment.FogDensity = weatherFog + ExtraFog;
        }
        else
        {
            // The haze, fading out while rain or snow eases in (one Environment has one kind of fog).
            _environment!.FogMode = Godot.Environment.FogModeEnum.Depth;
            _environment.FogEnabled = true;
            _environment.FogDensity = Haze.Amount * (1 - progress / HazeHandover);   // depth mode: the most fog, at the end
            _environment.FogDepthBegin = Haze.Begin;
            _environment.FogDepthEnd = Haze.End;
            _environment.FogDepthCurve = 1;
        }
        // With lighting on, rain and thunder already take light away through the lightmap, as in the game.
        float darker = LightmapHandlesRain ? 0 : .2f * _level * (1 - _snow * .6f) + .1f * _storm * _level;
        var grade = Grade ?? (1, 1, 1);
        _environment.AdjustmentEnabled = _level > .001f || flash > 0 || Grade is not null;
        _environment.AdjustmentBrightness = (1 - darker + flash * (LightmapHandlesRain ? .15f : .35f)) * grade.Brightness;
        _environment.AdjustmentContrast = grade.Contrast;
        _environment.AdjustmentSaturation = (1 - .3f * _level) * grade.Saturation;
        _material.SetShaderParameter("level", _level);
        _material.SetShaderParameter("light", (1 - .25f * _storm + flash * .4f) * Mathf.Max(NightLight, .15f));
    }

    /// <summary>One sheet per column within reach of the camera, facing it, from the column's top block upward.</summary>
    private void Build(Vector3 eye)
    {
        _builtAt = eye;
        var vertices = new List<Vector3>();
        var uv = new List<Vector2>();
        var colors = new List<Color>();
        var indices = new List<int>();
        int cx = Mathf.FloorToInt(eye.X), cy = Mathf.FloorToInt(eye.Y), cz = Mathf.FloorToInt(eye.Z);
        bool forceSnow = _builtKind == WeatherKind.Snow;
        for (int z = cz - Radius; z <= cz + Radius; z++)
        for (int x = cx - Radius; x <= cx + Radius; x++)
        {
            var (top, fall) = Column(x, z);
            if (forceSnow) fall = 2;
            if (fall == 0) continue;
            int low = Math.Max(cy - Radius, top + 1), high = Math.Max(cy + Radius, top + 1);
            if (low >= high) continue;
            float dx = x + .5f - eye.X, dz = z + .5f - eye.Z, distance = Mathf.Sqrt(dx * dx + dz * dz);
            if (distance > Radius) continue;
            // Half a block to either side, at right angles to the line of sight.
            var side = distance < .001f ? new Vector3(.5f, 0, 0) : new Vector3(-dz, 0, dx) / distance * .5f;
            uint hash = unchecked((uint)(x * 3129871) ^ (uint)(z * 116129781));
            hash = hash * hash * 42317861 + hash * 11;
            var color = new Color((hash >> 8 & 255) / 255f, (hash >> 16 & 255) / 255f, fall == 2 ? 1 : 0,
                1 - distance * distance / (Radius * Radius));
            int start = vertices.Count;
            var centre = new Vector3(x + .5f, 0, z + .5f);
            vertices.AddRange([centre - side + Vector3.Up * high, centre + side + Vector3.Up * high,
                centre + side + Vector3.Up * low, centre - side + Vector3.Up * low]);
            uv.AddRange([new(0, -high * .25f), new(1, -high * .25f), new(1, -low * .25f), new(0, -low * .25f)]);
            colors.AddRange([color, color, color, color]);
            indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
        }
        if (vertices.Count == 0) { _sheets.Mesh = null; return; }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uv.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = colors.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _sheets.Mesh = mesh;
    }

    /// <summary>Raindrops splashing on the blocks around the centre of the view.</summary>
    private void Splashes(float dt)
    {
        if (_particles is null || _builtKind == WeatherKind.Snow) return;
        _splashClock += dt * 20 * 12 * _level * _level;
        while (_splashClock >= 1)
        {
            _splashClock -= 1;
            float angle = (float)_random.NextDouble() * Mathf.Tau, reach = Mathf.Sqrt((float)_random.NextDouble()) * 14;
            float x = Focus.X + Mathf.Cos(angle) * reach, z = Focus.Z + Mathf.Sin(angle) * reach;
            var (top, fall) = Column(Mathf.FloorToInt(x), Mathf.FloorToInt(z));
            if (fall == 1) _particles.Splash(new Vector3(x, top + 1.05f, z));
        }
    }

    private void Thunder(float dt)
    {
        if (_flash > 0) _flash = Math.Max(0, _flash - dt);
        if (_bolt.Visible && (_boltTime -= dt) <= 0) _bolt.Visible = false;
        if (Kind != WeatherKind.Thunder || _storm * _level < .6f) return;
        if ((_nextBolt -= dt) > 0) return;
        _nextBolt = 3 + (float)_random.NextDouble() * 9;
        Strike();
    }

    /// <summary>A bolt somewhere around the view: a jagged column from the clouds to the top block, and a flash.</summary>
    public void Strike()
    {
        Lightning++;
        _flash = .28f;
        _boltTime = .35f;
        float angle = (float)_random.NextDouble() * Mathf.Tau, reach = 12 + (float)_random.NextDouble() * 50;
        float x = Focus.X + Mathf.Cos(angle) * reach, z = Focus.Z + Mathf.Sin(angle) * reach;
        var point = new Vector3(x, Column(Mathf.FloorToInt(x), Mathf.FloorToInt(z)).Top + 1, z);
        var vertices = new List<Vector3>();
        var indices = new List<int>();
        void Branch(Vector3 from, float height, float width, int depth)
        {
            var at = from;
            while (at.Y < from.Y + height)
            {
                var next = at + new Vector3((float)_random.NextDouble() * 10 - 5, 16, (float)_random.NextDouble() * 10 - 5);
                foreach (var across in new[] { Vector3.Right, Vector3.Back })
                {
                    int start = vertices.Count;
                    vertices.AddRange([at - across * width, at + across * width, next + across * width, next - across * width]);
                    indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
                }
                if (depth < 2 && _random.Next(4) == 0) Branch(at, 40, width * .5f, depth + 1);
                at = next;
            }
        }
        Branch(point, 150, .45f, 0);
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _bolt.Mesh = mesh;
        _bolt.Visible = true;
    }
}
