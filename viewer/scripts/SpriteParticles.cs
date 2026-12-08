using Godot;

namespace Shadowbox.Viewer;

/// <summary>
/// The game's sprite particles (explosion puffs, smoke, note-block notes, rain splashes) drawn as camera-facing
/// quads from the client JAR's own particle textures. All particles share one atlas and one draw call, and the
/// node does no work while nothing is in the air.
/// </summary>
internal partial class SpriteParticles : MultiMeshInstance3D
{
    private struct Particle
    {
        public Vector3 Position, Velocity;
        public float Age, Life, Size, Rise, Drag;
        public Color Color;
        public int First, Count;
    }

    private const int Capacity = 2048, Columns = 8, Cell = 32;
    private static readonly string[] Sprites =
        Enumerable.Range(0, 16).Select(i => "explosion_" + i)
            .Concat(Enumerable.Range(0, 8).Select(i => "generic_" + (7 - i)))
            .Concat(Enumerable.Range(0, 4).Select(i => "splash_" + i)).Append("note").ToArray();
    /// <summary>Texture ids of every sprite used, for loading them while the client JAR is open.</summary>
    public static IEnumerable<string> SpriteNames => Sprites.Select(s => "minecraft:particle/" + s);
    private const int Explosion = 0, Smoke = 16, Drop = 24, Note = 28;

    private readonly List<Particle> _particles = [];
    private readonly List<(Vector3 Position, float Age)> _blasts = [];
    private readonly Random _random = new(7);
    private double _emitClock;

    public int Alive => _particles.Count;

    /// <param name="pixels">Reads a texture such as "minecraft:particle/note"; null when the pack lacks it.</param>
    public void Configure(Func<string, Image?> pixels)
    {
        int rows = (Sprites.Length + Columns - 1) / Columns;
        var atlas = Image.CreateEmpty(Columns * Cell, rows * Cell, false, Image.Format.Rgba8);
        for (int i = 0; i < Sprites.Length; i++)
        {
            Image sprite;
            if (pixels("minecraft:particle/" + Sprites[i]) is { } source)
            {
                sprite = (Image)source.Duplicate();
                sprite.ClearMipmaps();
                sprite.Convert(Image.Format.Rgba8);
                // Animated or oversized sprites: keep the first square frame.
                if (sprite.GetHeight() != sprite.GetWidth())
                    sprite = sprite.GetRegion(new Rect2I(0, 0, sprite.GetWidth(), sprite.GetWidth()));
                if (sprite.GetWidth() != Cell) sprite.Resize(Cell, Cell, Image.Interpolation.Nearest);
            }
            else
            {
                // No client textures: a soft dot, so the effect still reads.
                sprite = Image.CreateEmpty(Cell, Cell, false, Image.Format.Rgba8);
                for (int y = 0; y < Cell; y++)
                for (int x = 0; x < Cell; x++)
                {
                    float d = new Vector2(x - Cell / 2 + .5f, y - Cell / 2 + .5f).Length() / (Cell / 2);
                    sprite.SetPixel(x, y, new Color(1, 1, 1, d < .8f ? 1 : 0));
                }
            }
            atlas.BlitRect(sprite, new Rect2I(0, 0, Cell, Cell), new Vector2I(i % Columns * Cell, i / Columns * Cell));
        }
        var shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled, depth_draw_never;
            uniform sampler2D atlas : source_color, filter_nearest, repeat_disable;
            uniform vec2 grid;
            varying float cell;
            varying vec4 tint;
            void vertex() {
                cell = floor(INSTANCE_CUSTOM.x * 64.0 + 0.5);
                tint = COLOR;
                float size = length(MODEL_MATRIX[0].xyz);
                MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0] * size, INV_VIEW_MATRIX[1] * size,
                    INV_VIEW_MATRIX[2] * size, MODEL_MATRIX[3]);
                MODELVIEW_NORMAL_MATRIX = mat3(MODELVIEW_MATRIX);
            }
            void fragment() {
                vec2 corner = vec2(mod(cell, grid.x), floor(cell / grid.x));
                vec4 texel = texture(atlas, (corner + clamp(UV, 0.001, 0.999)) / grid);
                if (texel.a < 0.05) discard;
                ALBEDO = texel.rgb * tint.rgb;
                ALPHA = texel.a * tint.a;
            }
            """ };
        var material = new ShaderMaterial { Shader = shader };
        material.SetShaderParameter("atlas", ImageTexture.CreateFromImage(atlas));
        material.SetShaderParameter("grid", new Vector2(Columns, rows));
        Multimesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, UseCustomData = true,
            Mesh = new QuadMesh { Size = Vector2.One, Material = material }, InstanceCount = Capacity, VisibleInstanceCount = 0
        };
        // Particles move every frame; a fixed, generous box avoids recomputing bounds.
        CustomAabb = new Aabb(new Vector3(-4096, -512, -4096), new Vector3(8192, 1536, 8192));
        CastShadow = ShadowCastingSetting.Off;
    }

    private float Next() => (float)_random.NextDouble();

    private void Add(Particle particle)
    {
        if (_particles.Count < Capacity) _particles.Add(particle);
    }

    /// <summary>A TNT-sized blast: for 8 ticks, 6 puffs a tick scattered up to 4 blocks out, as the game's explosion emitter does.</summary>
    public void Explode(Vector3 centre) => _blasts.Add((centre, 0));

    /// <summary>One smoke puff; <paramref name="scale"/> 2.5 is the game's "large smoke".</summary>
    public void Puff(Vector3 position, float scale = 1)
    {
        float shade = Next() * .3f;
        Add(new Particle
        {
            Position = position, Velocity = new Vector3(Next() - .5f, Next() - .5f, Next() - .5f) * .4f,
            Life = (int)(8 / (Next() * .8f + .2f)) * scale / 20f, Size = .2f * (Next() * .5f + .5f) * 2 * scale,
            Rise = 1.6f, Drag = .96f, Color = new Color(shade, shade, shade), First = Smoke, Count = 8
        });
    }

    /// <summary>The smoke of lava meeting water: 8 large puffs just above the new block.</summary>
    public void Fizz(Vector3 cell)
    {
        for (int i = 0; i < 8; i++) Puff(cell + new Vector3(Next(), 1.2f, Next()), 2.5f);
    }

    /// <summary>A note-block note, coloured by pitch (0–24) as in the game.</summary>
    public void PlayNote(Vector3 position, int note)
    {
        float hue = note / 24f;
        float Channel(float shift) => Mathf.Max(0, Mathf.Sin((hue + shift) * Mathf.Tau) * .65f + .35f);
        Add(new Particle
        {
            Position = position, Velocity = new Vector3(0, 4, 0), Life = .3f, Size = .6f, Drag = .66f,
            Color = new Color(Channel(0), Channel(1 / 3f), Channel(2 / 3f)), First = Note, Count = 1
        });
    }

    public void Splash(Vector3 position)
    {
        Add(new Particle
        {
            Position = position, Velocity = new Vector3((Next() - .5f) * 1.2f, Next() * 2 + 2, (Next() - .5f) * 1.2f),
            Life = (int)(8 / (Next() * .8f + .2f)) / 20f * .5f, Size = .2f * (Next() * .5f + .5f) * 2, Rise = -24,
            Drag = .98f, Color = Colors.White, First = Drop + _random.Next(4), Count = 1
        });
    }

    public override void _Process(double delta)
    {
        if (Multimesh is null || _particles.Count == 0 && _blasts.Count == 0)
        {
            if (Multimesh is { VisibleInstanceCount: > 0 }) Multimesh.VisibleInstanceCount = 0;
            return;
        }
        float dt = (float)Math.Min(delta, .1);
        _emitClock += dt;
        while (_emitClock >= .05)
        {
            _emitClock -= .05;
            for (int i = _blasts.Count - 1; i >= 0; i--)
            {
                var (centre, age) = _blasts[i];
                for (int n = 0; n < 6; n++)
                {
                    float shade = Next() * .6f + .4f;
                    Add(new Particle
                    {
                        Position = centre + new Vector3(Next() - Next(), Next() - Next(), Next() - Next()) * 4,
                        Life = (6 + _random.Next(4)) / 20f, Size = 4 * (1 - age / 8 * .5f),
                        Color = new Color(shade, shade, shade), First = Explosion, Count = 16, Drag = 1
                    });
                }
                if (age + 1 >= 8) _blasts.RemoveAt(i);
                else _blasts[i] = (centre, age + 1);
            }
        }
        int shown = 0;
        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            var p = _particles[i];
            p.Age += dt;
            if (p.Age >= p.Life) { _particles.RemoveAt(i); continue; }
            p.Velocity = (p.Velocity + Vector3.Up * p.Rise * dt) * Mathf.Pow(p.Drag, dt * 20);
            p.Position += p.Velocity * dt;
            _particles[i] = p;
        }
        foreach (var p in _particles)
        {
            int sprite = p.First + Math.Min(p.Count - 1, (int)(p.Age / p.Life * p.Count));
            Multimesh.SetInstanceTransform(shown, new Transform3D(Basis.FromScale(Vector3.One * p.Size), p.Position));
            Multimesh.SetInstanceColor(shown, p.Color);
            Multimesh.SetInstanceCustomData(shown, new Color(sprite / 64f, 0, 0, 0));
            shown++;
        }
        Multimesh.VisibleInstanceCount = shown;
    }
}
