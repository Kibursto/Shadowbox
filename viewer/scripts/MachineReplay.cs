using System.Text.Json;
using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

/// <summary>
/// Plays back a machine recording (tools/Shadowbox.MachineRecorder: per-tick block changes and entities from a vanilla
/// server running a copy of the world) inside the read-only scene. Blocks in the recorded box are rebuilt with the
/// client's block models when they change; primed TNT, dropped items and explosions are drawn as actors.
/// </summary>
internal partial class MachineReplay : Node3D
{
    private sealed record Entity(string Id, string Uuid, Vector3 Position, string? Item, int Fuse);
    private sealed record Frame(long Tick, List<(Vector3I Cell, string State)> Changes, List<Entity> Entities, string? Note);

    private readonly List<Frame> _frames = [];
    private readonly Dictionary<Vector3I, Voxel> _blocks = new();
    private MinecraftAssets _assets = null!;
    private SavedTerrain? _outside;
    private AreaReport _report = null!;
    private Vector3I _origin;
    private readonly Node3D _machine = new() { Name = "Machine" };
    private const int SectionSize = 8;
    private readonly Dictionary<Vector3I, Node3D> _sections = new();
    private readonly HashSet<Vector3I> _dirtySections = new();
    private readonly Dictionary<string, Material> _materials = new();
    private readonly Dictionary<string, bool> _occluding = new();
    private Func<Voxel, bool> _occlusionTest = _ => true;
    private Vector3I _min, _max;
    private readonly List<MeshInstance3D> _tntPool = [], _flashPool = [], _itemPool = [], _blastPool = [];
    private Material _flashMaterial = null!;
    private readonly Dictionary<string, Mesh> _itemMeshes = new();
    private readonly Node3D _actors = new() { Name = "ReplayActors" };
    private readonly Dictionary<string, Material> _itemMaterials = new();
    private Mesh _tntMesh = null!;
    private readonly List<(Vector3 Position, float Age)> _blasts = [];
    private Dictionary<string, Entity> _lastTnt = new();
    private int _frame = -1;
    private double _clock;

    /// <summary>Blocks with world z greater than this are hidden, opening a cross-section toward the camera.</summary>
    public int? CutZ { get => _cutZ; set { if (_cutZ != value) { _cutZ = value; MarkAll(); } } }
    private int? _cutZ;
    public bool Playing { get; set; }
    public int FrameIndex => _frame;
    public int FrameCount => _frames.Count;
    public string? LastNote { get; private set; }
    public int LastNoteFrame { get; private set; } = -1000;
    public int TntCount { get; private set; }
    public int ItemCount { get; private set; }
    public int Explosions { get; private set; }
    public int Broken { get; private set; }
    public int Regrown { get; private set; }
    /// <summary>Mesh rebuilds and their total time, for measuring playback cost.</summary>
    public int Rebuilds { get; private set; }
    public double RebuildMilliseconds { get; private set; }

    public static (Vector3I Min, Vector3I Max) Box(string recording)
    {
        using var reader = new StreamReader(recording);
        using var first = JsonDocument.Parse(reader.ReadLine() ?? throw new InvalidDataException("Empty recording."));
        var cells = first.RootElement.GetProperty("changes").EnumerateArray()
            .Select(c => new Vector3I(c[0].GetInt32(), c[1].GetInt32(), c[2].GetInt32())).ToArray();
        return (new(cells.Min(c => c.X), cells.Min(c => c.Y), cells.Min(c => c.Z)),
            new(cells.Max(c => c.X), cells.Max(c => c.Y), cells.Max(c => c.Z)));
    }

    /// <summary>Cells below this Y are left to the static scene (for example a river under the machine).</summary>
    public int FloorY { get; private set; } = int.MinValue;

    public void Load(string recording, MinecraftAssets assets, AreaReport report, SavedTerrain? outside, int floorY = int.MinValue)
    {
        FloorY = floorY;
        _assets = assets;
        _report = report;
        _outside = outside;
        _origin = new Vector3I(report.Selection.MinX, 0, report.Selection.MinZ);
        foreach (var line in File.ReadLines(recording))
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var changes = root.GetProperty("changes").EnumerateArray().Select(c =>
                (new Vector3I(c[0].GetInt32(), c[1].GetInt32(), c[2].GetInt32()), c[3].GetString()!))
                .Where(c => c.Item1.Y >= floorY).ToList();
            var entities = root.GetProperty("entities").EnumerateArray().Select(e => new Entity(
                e.GetProperty("id").GetString()!, e.GetProperty("uuid").GetString() ?? "",
                new Vector3((float)e.GetProperty("x").GetDouble() - _origin.X, (float)e.GetProperty("y").GetDouble(),
                    (float)e.GetProperty("z").GetDouble() - _origin.Z),
                e.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null,
                e.TryGetProperty("fuse", out var fuse) && fuse.ValueKind == JsonValueKind.Number ? fuse.GetInt32() : 80)).ToList();
            _frames.Add(new(root.GetProperty("tick").GetInt64(), changes, entities,
                root.TryGetProperty("note", out var note) ? note.GetString() : null));
        }
        var cells = _frames.SelectMany(f => f.Changes).Select(c => c.Cell).ToArray();
        _min = new(cells.Min(c => c.X), cells.Min(c => c.Y), cells.Min(c => c.Z));
        _max = new(cells.Max(c => c.X), cells.Max(c => c.Y), cells.Max(c => c.Z));
        _occlusionTest = TexturedMeshBuilder.OcclusionTest(assets);
        _flashMaterial = new StandardMaterial3D
        {
            AlbedoColor = new Color(1, 1, 1, .55f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha
        };
        AddChild(_machine);
        AddChild(_actors);
        _tntMesh = TntMesh();
        Step();
    }

    public override void _Process(double delta)
    {
        if (Playing && _frame + 1 < _frames.Count)
        {
            _clock += delta;
            while (_clock >= .05 && _frame + 1 < _frames.Count) { _clock -= .05; Step(); }
        }
        if (_dirtySections.Count > 0) Rebuild();
        for (int i = _blasts.Count - 1; i >= 0; i--)
        {
            var (position, age) = _blasts[i];
            _blasts[i] = (position, age + (float)delta);
            if (age > .6f) _blasts.RemoveAt(i);
        }
        DrawActors((float)Math.Clamp(_clock / .05, 0, 1));
    }

    private void Step()
    {
        _frame++;
        var frame = _frames[_frame];
        foreach (var (cell, state) in frame.Changes)
        {
            MarkDirty(cell);
            bool tower = _frame > 0 && cell.Y <= 80;
            if (state == "minecraft:air")
            {
                if (_blocks.Remove(cell) && tower) Broken++;
            }
            else
            {
                if (tower && state == "minecraft:cobblestone" && !_blocks.ContainsKey(cell)) Regrown++;
                _blocks[cell] = Parse(cell, state);
            }
        }
        if (frame.Note is not null) { LastNote = frame.Note; LastNoteFrame = _frame; }
        var tnt = frame.Entities.Where(e => e.Id == "minecraft:tnt").ToDictionary(e => e.Uuid);
        foreach (var (uuid, gone) in _lastTnt)
            if (!tnt.ContainsKey(uuid))
            {
                Explosions++;
                _blasts.Add((gone.Position + new Vector3(0, .5f, 0), 0));
            }
        _lastTnt = tnt;
        TntCount = tnt.Count;
        ItemCount = frame.Entities.Count(e => e.Id == "minecraft:item");
    }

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
        for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
            if (Math.Abs(dx) + Math.Abs(dy) + Math.Abs(dz) <= 1) _dirtySections.Add(SectionOf(cell + new Vector3I(dx, dy, dz)));
    }

    private void MarkAll()
    {
        foreach (var cell in _blocks.Keys) _dirtySections.Add(SectionOf(cell));
        foreach (var section in _sections.Keys) _dirtySections.Add(section);
    }

    private bool Inside(int x, int y, int z) =>
        x >= _min.X && x <= _max.X && y >= _min.Y && y <= _max.Y && z >= _min.Z && z <= _max.Z;

    private bool Visible(Voxel v) => _cutZ is not int cut || v.Z <= cut;

    private bool Occludes(int x, int y, int z)
    {
        if (!Inside(x, y, z)) return _outside?.Occludes(x, y, z) == true;
        if (!_blocks.TryGetValue(new(x, y, z), out var block) || !Visible(block)) return false;
        var key = block.Id + (block.Properties is { Count: > 0 } p ? string.Join(",", p.Select(kv => kv.Key + "=" + kv.Value)) : "");
        if (!_occluding.TryGetValue(key, out var result)) _occluding[key] = result = _occlusionTest(block);
        return result;
    }

    private void Rebuild()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var dirty = _dirtySections.ToArray();
        _dirtySections.Clear();
        var bySection = _blocks.Values.Where(Visible).GroupBy(v => SectionOf(new(v.X, v.Y, v.Z)))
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
                        ? EntityMeshBuilder.Skin(null, new Color(texture)) : EntityMeshBuilder.Skin(TryTexture(texture));
                node.AddChild(new MeshInstance3D { Mesh = builder.Commit(material) });
            }
            _sections[section] = node;
            _machine.AddChild(node);
        }
        Rebuilds++;
        RebuildMilliseconds += watch.Elapsed.TotalMilliseconds;
    }

    private Texture2D? TryTexture(string id)
    {
        try { return _assets.Texture(id).Texture; }
        catch (InvalidDataException) { return null; }
    }

    private Mesh TntMesh()
    {
        var mesh = new ArrayMesh();
        void Face(string texture, Vector3[] corners)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = new[] { corners[0], corners[1], corners[2], corners[0], corners[2], corners[3] };
            arrays[(int)Mesh.ArrayType.TexUV] = new[] { new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 0), new Vector2(0, 0) };
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, EntityMeshBuilder.Skin(TryTexture(texture), new Color("db3a2e")));
        }
        Vector3 P(float x, float y, float z) => new(x - .5f, y, z - .5f);
        Face("minecraft:block/tnt_side", [P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1)]);
        Face("minecraft:block/tnt_side", [P(1, 0, 0), P(0, 0, 0), P(0, 1, 0), P(1, 1, 0)]);
        Face("minecraft:block/tnt_side", [P(0, 0, 0), P(0, 0, 1), P(0, 1, 1), P(0, 1, 0)]);
        Face("minecraft:block/tnt_side", [P(1, 0, 1), P(1, 0, 0), P(1, 1, 0), P(1, 1, 1)]);
        Face("minecraft:block/tnt_top", [P(0, 1, 1), P(1, 1, 1), P(1, 1, 0), P(0, 1, 0)]);
        Face("minecraft:block/tnt_bottom", [P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1)]);
        return mesh;
    }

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
        if (_frame < 0) return;
        var now = _frames[_frame];
        var next = _frame + 1 < _frames.Count ? _frames[_frame + 1] : now;
        var ahead = next.Entities.ToDictionary(e => e.Uuid);
        int tnt = 0, flashes = 0, items = 0, blasts = 0;
        foreach (var e in now.Entities)
        {
            var position = ahead.TryGetValue(e.Uuid, out var later) ? e.Position.Lerp(later.Position, t) : e.Position;
            if (e.Id == "minecraft:tnt")
            {
                // TntRenderer: swell during the last 10 ticks, flash white every 5 ticks.
                float fuse = e.Fuse - t, scale = 1;
                if (fuse < 10) { float f = Mathf.Clamp(1 - fuse / 10, 0, 1); scale = 1 + f * f * f * f * .3f; }
                var basis = Basis.FromScale(Vector3.One * scale);
                var block = Pooled(_tntPool, tnt++);
                block.Mesh = _tntMesh;
                block.Transform = new Transform3D(basis, position);
                if ((int)(e.Fuse / 5f) % 2 == 0)
                {
                    var flash = Pooled(_flashPool, flashes++);
                    flash.Mesh ??= new BoxMesh { Size = Vector3.One * 1.02f, Material = _flashMaterial };
                    flash.Transform = new Transform3D(basis, position + new Vector3(0, .5f * scale, 0));
                }
            }
            else if (e.Id == "minecraft:item")
            {
                float spin = (float)(Time.GetTicksMsec() / 600.0) + e.Uuid.GetHashCode() % 7;
                var item = Pooled(_itemPool, items++);
                var kind = e.Item ?? "minecraft:stone";
                if (!_itemMeshes.TryGetValue(kind, out var box))
                    _itemMeshes[kind] = box = new BoxMesh { Size = Vector3.One * .25f, Material = ItemMaterial(kind) };
                item.Mesh = box;
                item.Transform = new Transform3D(new Basis(Vector3.Up, spin), position + new Vector3(0, Mathf.Sin(spin * 1.3f) * .05f + .15f, 0));
            }
        }
        foreach (var (position, age) in _blasts)
        {
            float k = age / .6f, radius = .8f + 3.2f * Mathf.Sqrt(k);
            var blast = Pooled(_blastPool, blasts++);
            if (blast.Mesh is not SphereMesh sphere)
                blast.Mesh = sphere = new SphereMesh { Radius = 1, Height = 2, Material = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha
                } };
            ((StandardMaterial3D)sphere.Material).AlbedoColor = new Color(1, .9f - .5f * k, .55f - .45f * k, .75f * (1 - k));
            blast.Transform = new Transform3D(Basis.FromScale(Vector3.One * radius), position);
        }
        HideFrom(_tntPool, tnt); HideFrom(_flashPool, flashes); HideFrom(_itemPool, items); HideFrom(_blastPool, blasts);
    }

    private Material ItemMaterial(string? item)
    {
        item ??= "minecraft:stone";
        if (_itemMaterials.TryGetValue(item, out var material)) return material;
        var name = item.Replace("minecraft:", "");
        var texture = TryTexture("minecraft:block/" + name) ?? TryTexture("minecraft:item/" + name);
        return _itemMaterials[item] = EntityMeshBuilder.Skin(texture, new Color("888888"));
    }
}
