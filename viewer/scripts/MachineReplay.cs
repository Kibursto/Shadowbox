using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

/// <summary>
/// A recorded machine with a switch, drawn inside the read-only scene. The recording (tools/Shadowbox.MachineRecorder:
/// per-tick block changes and entities from the real game running a copy of the world) is cut into start, loop and
/// stop by <see cref="MachineRecording"/>; this node draws whatever frame <see cref="MachinePlayback"/> is on.
/// Blocks are rebuilt with the client's block models when they change; pistons slide their loads; primed TNT,
/// dropped items, explosions, smoke and notes are drawn the way the game draws them. Nothing is simulated here.
/// </summary>
internal partial class MachineReplay : Node3D
{
    private MachineRecording _recording = null!;
    private MachinePlayback _playback = null!;
    private readonly Dictionary<Vector3I, Voxel> _blocks = new();
    private MinecraftAssets _assets = null!;
    private SavedTerrain? _outside;
    private AreaReport _report = null!;
    private Vector3I _origin, _min, _max;
    private readonly Node3D _machine = new() { Name = "Machine" };
    private const int SectionSize = 8;
    private readonly Dictionary<Vector3I, Node3D> _sections = new();
    private readonly HashSet<Vector3I> _dirtySections = new();
    private readonly Dictionary<string, Material> _materials = new();
    private readonly Dictionary<string, bool> _occluding = new();
    private Func<Voxel, bool> _occlusionTest = _ => true;
    private readonly List<MeshInstance3D> _tntPool = [], _flashPool = [], _itemPool = [], _movingPool = [];
    private Material _flashMaterial = null!;
    private readonly Dictionary<string, Mesh> _itemMeshes = new(), _stateMeshes = new();
    private readonly Node3D _actors = new() { Name = "ReplayActors" };
    private Mesh _tntMesh = null!;
    private SpriteParticles _particles = null!;
    // Entities are drawn one tick behind, gliding from where they were to where they are, as the game's client does.
    private Dictionary<string, MachineEntity> _before = new(), _now = new();
    private IReadOnlyList<MovingBlock> _moving = [];
    private double _clock;

    public MachineRecording Recording => _recording;
    public MachinePhase Phase => _playback.Phase;
    public bool On => _playback.On;
    public int Frame => _playback.Frame;
    /// <summary>Seconds until a switch that could not act at once takes effect.</summary>
    public float PendingSeconds => _playback.PendingTicks / 20f;
    public int TntCount { get; private set; }
    public int ItemCount { get; private set; }
    public int Explosions { get; private set; }
    public int Moving => _moving.Count;
    /// <summary>Mesh rebuilds and their total time, for measuring playback cost.</summary>
    public int Rebuilds { get; private set; }
    public double RebuildMilliseconds { get; private set; }
    /// <summary>Centre of the moving parts, in scene coordinates.</summary>
    public Vector3 Centre => new((_min.X + _max.X + 1) / 2f - _origin.X, (_min.Y + _max.Y + 1) / 2f, (_min.Z + _max.Z + 1) / 2f - _origin.Z);
    public float Radius => ((Vector3)(_max - _min)).Length() / 2 + 2;

    public void Switch(bool on) => _playback.Switch(on);

    /// <summary>
    /// The part of the recorded box this replay draws itself: everything that ever changes, plus one block around
    /// it. The rest of the box never moves and stays part of the static scene.
    /// </summary>
    public static (Vector3I Min, Vector3I Max) Box(MachineRecording recording)
    {
        var cells = recording.StateAt(0).Keys.ToArray();
        if (cells.Length == 0) return (new(recording.Min.X, recording.Min.Y, recording.Min.Z), new(recording.Max.X, recording.Max.Y, recording.Max.Z));
        int Clamp(int value, int low, int high) => Math.Clamp(value, low, high);
        return (new(Clamp(cells.Min(c => c.X) - 1, recording.Min.X, recording.Max.X), Clamp(cells.Min(c => c.Y) - 1, recording.Min.Y, recording.Max.Y),
                Clamp(cells.Min(c => c.Z) - 1, recording.Min.Z, recording.Max.Z)),
            new(Clamp(cells.Max(c => c.X) + 1, recording.Min.X, recording.Max.X), Clamp(cells.Max(c => c.Y) + 1, recording.Min.Y, recording.Max.Y),
                Clamp(cells.Max(c => c.Z) + 1, recording.Min.Z, recording.Max.Z)));
    }

    public void Load(MachineRecording recording, MinecraftAssets assets, AreaReport report, SavedTerrain? outside)
    {
        _recording = recording;
        _playback = new MachinePlayback(recording);
        _assets = assets;
        _report = report;
        _outside = outside;
        _origin = new Vector3I(report.Selection.MinX, 0, report.Selection.MinZ);
        (_min, _max) = Box(recording);
        foreach (var c in recording.Frames[0].Changes)
            if (Inside(c.X, c.Y, c.Z) && c.State != MachineRecording.Air) _blocks[new(c.X, c.Y, c.Z)] = Parse(new(c.X, c.Y, c.Z), c.State);
        _occlusionTest = TexturedMeshBuilder.OcclusionTest(assets);
        _flashMaterial = new StandardMaterial3D
        {
            AlbedoColor = new Color(1, 1, 1, .55f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha
        };
        AddChild(_machine);
        AddChild(_actors);
        _particles = new SpriteParticles { Name = "Particles" };
        _particles.Configure(id => TryPixels(id));
        AddChild(_particles);
        _tntMesh = BlockMesh("minecraft:tnt", centred: true);
        // Meshes for everything a piston will carry, built up front so the first push does not stutter.
        foreach (var state in recording.Frames.SelectMany(f => f.Moving).Select(m => m.State).Distinct())
        {
            StateMesh(state);
            if (MachineRecording.Name(state) == "minecraft:piston_head") StateMesh(state.Replace("short=false", "short=true"));
            if (MachineRecording.Name(state) is "minecraft:piston" or "minecraft:sticky_piston")
            {
                StateMesh(state.Replace("extended=false", "extended=true"));
                StateMesh(HeadOf(state, false));
                StateMesh(HeadOf(state, true));
            }
        }
        MarkAll();
        Rebuild();
    }

    public override void _Process(double delta)
    {
        if (_playback is null) return;
        bool idle = _playback.Phase == MachinePhase.Off && !_playback.On;
        if (idle && _dirtySections.Count == 0 && _now.Count == 0 && _before.Count == 0) { _clock = 0; return; }
        _clock += Math.Min(delta, .25);
        while (_clock >= .05)
        {
            _clock -= .05;
            Step();
        }
        if (_dirtySections.Count > 0) Rebuild();
        DrawActors((float)Math.Clamp(_clock / .05, 0, 1));
    }

    private void Step()
    {
        var step = _playback.Advance();
        _before = _now;
        if (step is null) { _now = new(); _moving = []; return; }
        var frame = _recording.Frames[step.Frame];
        foreach (var change in step.Changes)
        {
            var cell = new Vector3I(change.X, change.Y, change.Z);
            if (!Inside(cell.X, cell.Y, cell.Z)) continue;
            _blocks.TryGetValue(cell, out var old);
            MarkDirty(cell);
            if (change.State == MachineRecording.Air) _blocks.Remove(cell);
            else _blocks[cell] = Parse(cell, change.State);
            if (!step.Jumped) Effects(cell, old, change.State);
        }
        _now = new Dictionary<string, MachineEntity>();
        foreach (var e in frame.Entities) _now[e.Uuid] = e;
        if (step.Jumped) _before = Matched(_before, _now);
        else
            foreach (var (uuid, gone) in _before)
                if (gone.Id == "minecraft:tnt" && !_now.ContainsKey(uuid))
                {
                    Explosions++;
                    _particles.Explode(Scene(gone) + new Vector3(0, .5f, 0));
                }
        foreach (var e in frame.Entities)
            if (e.Id == "minecraft:tnt") _particles.Puff(Scene(e) + new Vector3(0, 1, 0));
        _moving = frame.Moving;
        TntCount = frame.Entities.Count(e => e.Id == "minecraft:tnt");
        ItemCount = frame.Entities.Count(e => e.Id == "minecraft:item");
    }

    /// <summary>What the game shows when a block changes: smoke where lava turns to stone, a note above a note block.</summary>
    private void Effects(Vector3I cell, Voxel? old, string state)
    {
        string name = MachineRecording.Name(state);
        var at = new Vector3(cell.X - _origin.X, cell.Y, cell.Z - _origin.Z);
        if (old is null && name is "minecraft:cobblestone" or "minecraft:stone" or "minecraft:obsidian" or "minecraft:basalt" &&
            Neighbours(cell).Any(n => _blocks.TryGetValue(n, out var block) && block.Id == "minecraft:lava"))
            _particles.Fizz(at);
        if (name == "minecraft:note_block" && MachineRecording.Property(state, "powered") == "true" &&
            old?.Properties?.GetValueOrDefault("powered") == "false" && !_blocks.ContainsKey(cell + Vector3I.Up))
            _particles.PlayNote(at + new Vector3(.5f, 1.2f, .5f), int.TryParse(MachineRecording.Property(state, "note"), out int note) ? note : 0);
    }

    private static IEnumerable<Vector3I> Neighbours(Vector3I cell) =>
        [cell + Vector3I.Up, cell + Vector3I.Down, cell + Vector3I.Left, cell + Vector3I.Right, cell + Vector3I.Forward, cell + Vector3I.Back];

    /// <summary>
    /// After a jump to another part of the recording the entities are different ones in much the same places.
    /// Each new entity takes over the nearest old one of its kind, so it glides into place rather than popping.
    /// </summary>
    private static Dictionary<string, MachineEntity> Matched(Dictionary<string, MachineEntity> old, Dictionary<string, MachineEntity> now)
    {
        var result = new Dictionary<string, MachineEntity>();
        var free = old.Values.ToList();
        foreach (var (uuid, e) in now)
        {
            int best = -1;
            double distance = 4;
            for (int i = 0; i < free.Count; i++)
            {
                var o = free[i];
                if (o.Id != e.Id || o.Item != e.Item || e.Id == "minecraft:tnt" && Math.Abs(o.Fuse - e.Fuse) > 1) continue;
                double d = (o.X - e.X) * (o.X - e.X) + (o.Y - e.Y) * (o.Y - e.Y) + (o.Z - e.Z) * (o.Z - e.Z);
                if (d < distance) { distance = d; best = i; }
            }
            if (best < 0) continue;
            result[uuid] = free[best];
            free.RemoveAt(best);
        }
        return result;
    }

    private Vector3 Scene(MachineEntity e) => new((float)e.X - _origin.X, (float)e.Y, (float)e.Z - _origin.Z);

    private static Voxel Parse(Vector3I cell, string state)
    {
        int open = state.IndexOf('[');
        if (open < 0) return new Voxel(cell.X, cell.Y, cell.Z, state);
        var properties = state[(open + 1)..^1].Split(',').Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => p[1]);
        return new Voxel(cell.X, cell.Y, cell.Z, state[..open], properties);
    }

    private static Vector3I SectionOf(Vector3I cell) =>
        new(Mathf.FloorToInt(cell.X / (float)SectionSize), Mathf.FloorToInt(cell.Y / (float)SectionSize),
            Mathf.FloorToInt(cell.Z / (float)SectionSize));

    /// <summary>Marks the cell's section, plus neighbours whose faces it can hide, for rebuilding.</summary>
    private void MarkDirty(Vector3I cell)
    {
        _dirtySections.Add(SectionOf(cell));
        foreach (var next in Neighbours(cell)) _dirtySections.Add(SectionOf(next));
    }

    private void MarkAll()
    {
        foreach (var cell in _blocks.Keys) _dirtySections.Add(SectionOf(cell));
    }

    private bool Inside(int x, int y, int z) =>
        x >= _min.X && x <= _max.X && y >= _min.Y && y <= _max.Y && z >= _min.Z && z <= _max.Z;

    private bool Occludes(int x, int y, int z)
    {
        if (!Inside(x, y, z)) return _outside?.Occludes(x, y, z) == true;
        if (!_blocks.TryGetValue(new(x, y, z), out var block)) return false;
        var key = block.Id + (block.Properties is { Count: > 0 } p ? string.Join(",", p.Select(kv => kv.Key + "=" + kv.Value)) : "");
        if (!_occluding.TryGetValue(key, out var result)) _occluding[key] = result = _occlusionTest(block);
        return result;
    }

    private void Rebuild()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var dirty = _dirtySections.ToHashSet();
        _dirtySections.Clear();
        var bySection = _blocks.Values.GroupBy(v => SectionOf(new(v.X, v.Y, v.Z)))
            .Where(g => dirty.Contains(g.Key)).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var section in dirty)
        {
            if (_sections.Remove(section, out var old)) { _machine.RemoveChild(old); old.QueueFree(); }
            if (!bySection.TryGetValue(section, out var blocks)) continue;
            var node = new Node3D();
            var terrain = blocks.Where(v => !SavedWorldContents.DrawnByEntityRenderer(v.Id)).ToList();
            if (terrain.Count > 0)
            {
                var built = TexturedMeshBuilder.Build(new VoxelScene(_report, terrain), _assets, _outside, Occludes, _materials);
                foreach (var mesh in built.AdditionalMeshes?.Prepend(built.Mesh) ?? [built.Mesh])
                    node.AddChild(new MeshInstance3D { Mesh = mesh });
            }
            var builders = new Dictionary<string, EntityMeshBuilder>();
            foreach (var block in blocks.Where(v => SavedWorldContents.DrawnByEntityRenderer(v.Id)))
                BlockEntityModels.Add(block, new Vector3(block.X - _origin.X, block.Y, block.Z - _origin.Z), (texture, w, h) =>
                    builders.TryGetValue(texture, out var b) ? b : builders[texture] = new EntityMeshBuilder(w, h));
            foreach (var (texture, builder) in builders)
            {
                if (builder.IsEmpty) continue;
                if (!_materials.TryGetValue("entity|" + texture, out var material))
                    _materials["entity|" + texture] = material = texture[0] == '#'
                        ? EntityMeshBuilder.Skin(null, new Color(texture)) : EntityMeshBuilder.Skin(TryPixels(texture) is { } image ? ImageTexture.CreateFromImage(image) : null);
                node.AddChild(new MeshInstance3D { Mesh = builder.Commit(material) });
            }
            _sections[section] = node;
            _machine.AddChild(node);
        }
        Rebuilds++;
        RebuildMilliseconds += watch.Elapsed.TotalMilliseconds;
    }

    private Image? TryPixels(string id)
    {
        try { return _assets.Texture(id).Pixels; }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>The client's model of one block state as a stand-alone mesh, its corner (or its base centre) at the origin.</summary>
    private Mesh BlockMesh(string state, bool centred = false)
    {
        try
        {
            var voxel = Parse(_origin, state);
            var built = TexturedMeshBuilder.Build(new VoxelScene(_report, [voxel]), _assets, null, (_, _, _) => false, _materials);
            if (!centred) return built.Mesh;
            // Entities are placed by the middle of their base.
            var shifted = new ArrayMesh();
            for (int s = 0; s < built.Mesh.GetSurfaceCount(); s++)
            {
                var arrays = built.Mesh.SurfaceGetArrays(s);
                var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                for (int i = 0; i < vertices.Length; i++) vertices[i] -= new Vector3(.5f, 0, .5f);
                arrays[(int)Mesh.ArrayType.Vertex] = vertices;
                shifted.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                shifted.SurfaceSetMaterial(s, built.Mesh.SurfaceGetMaterial(s));
            }
            return shifted;
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            return new BoxMesh { Size = Vector3.One, Material = EntityMeshBuilder.Skin(null, new Color("888888")) };
        }
    }

    private Mesh StateMesh(string state) =>
        _stateMeshes.TryGetValue(state, out var mesh) ? mesh : _stateMeshes[state] = BlockMesh(state);

    private static string HeadOf(string piston, bool shortArm) =>
        $"minecraft:piston_head[facing={MachineRecording.Property(piston, "facing")},short={(shortArm ? "true" : "false")}," +
        $"type={(MachineRecording.Name(piston) == "minecraft:sticky_piston" ? "sticky" : "normal")}]";

    private MeshInstance3D Pooled(List<MeshInstance3D> pool, int index)
    {
        while (pool.Count <= index)
        {
            var instance = new MeshInstance3D();
            _actors.AddChild(instance);
            pool.Add(instance);
        }
        pool[index].Visible = true;
        return pool[index];
    }

    private static void HideFrom(List<MeshInstance3D> pool, int used)
    {
        for (int i = used; i < pool.Count; i++) pool[i].Visible = false;
    }

    private void DrawActors(float t)
    {
        int tnt = 0, flashes = 0, items = 0, moving = 0;
        foreach (var e in _now.Values)
        {
            var position = _before.TryGetValue(e.Uuid, out var earlier) ? Scene(earlier).Lerp(Scene(e), t) : Scene(e);
            if (e.Id == "minecraft:tnt")
            {
                // TntRenderer: swell during the last 10 ticks, flash white every 5 ticks.
                float fuse = e.Fuse + 1 - t, scale = 1;
                if (fuse < 10) { float f = Mathf.Clamp(1 - fuse / 10, 0, 1); scale = 1 + f * f * f * f * .3f; }
                var basis = Basis.FromScale(Vector3.One * scale);
                var block = Pooled(_tntPool, tnt++);
                block.Mesh = _tntMesh;
                block.Transform = new Transform3D(basis, position);
                if (e.Fuse / 5 % 2 == 0)
                {
                    var flash = Pooled(_flashPool, flashes++);
                    flash.Mesh ??= new BoxMesh { Size = Vector3.One * 1.02f, Material = _flashMaterial };
                    flash.Transform = new Transform3D(basis, position + new Vector3(0, .5f * scale, 0));
                }
            }
            else if (e.Id == "minecraft:item")
            {
                // ItemEntityRenderer: a quarter-size block that bobs and turns.
                float spin = (float)(Time.GetTicksMsec() / 1000.0) + Math.Abs(e.Uuid.GetHashCode() % 628) / 100f;
                var item = Pooled(_itemPool, items++);
                var kind = e.Item ?? "minecraft:stone";
                if (!_itemMeshes.TryGetValue(kind, out var mesh)) _itemMeshes[kind] = mesh = BlockMesh(kind, centred: true);
                item.Mesh = mesh;
                item.Transform = new Transform3D(new Basis(Vector3.Up, spin).Scaled(Vector3.One * .25f),
                    position + new Vector3(0, Mathf.Sin(spin * 2) * .1f + .1f + .0625f, 0));
            }
        }
        foreach (var m in _moving)
        {
            // PistonHeadRenderer: the load starts one block back (or forward, when pulled) and slides into its cell.
            float progress = Mathf.Clamp(m.Progress - .5f * (1 - t), 0, 1);
            var step = MachineRecording.Step(m.Facing);
            var cell = new Vector3(m.X - _origin.X, m.Y, m.Z - _origin.Z);
            var offset = new Vector3(step.X, step.Y, step.Z) * (m.Extending ? progress - 1 : 1 - progress);
            string name = MachineRecording.Name(m.State), state = m.State;
            if (m.Source && !m.Extending && name is "minecraft:piston" or "minecraft:sticky_piston")
            {
                // A base pulling back: the base stays put, its head slides home.
                var body = Pooled(_movingPool, moving++);
                body.Mesh = StateMesh(m.State.Replace("extended=false", "extended=true"));
                body.Position = cell;
                state = HeadOf(m.State, progress >= .5f);
            }
            else if (name == "minecraft:piston_head")
                state = state.Replace("short=false", progress <= .5f ? "short=true" : "short=false");
            var load = Pooled(_movingPool, moving++);
            load.Mesh = StateMesh(state);
            load.Position = cell + offset;
        }
        HideFrom(_tntPool, tnt); HideFrom(_flashPool, flashes); HideFrom(_itemPool, items); HideFrom(_movingPool, moving);
    }
}
