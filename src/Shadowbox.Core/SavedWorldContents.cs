namespace Shadowbox.Core;

public sealed record SavedFluid(Voxel Block, string Kind, int Level, double FlowX, double FlowY, double FlowZ,
    double? ObservedHeight = null)
{
    public double Height => ObservedHeight ?? (Level >= 8 ? 1 : (8 - Level) / 9d);
}

/// <summary>Original contents of a selection. Dense terrain occupies two bytes per position.</summary>
public sealed record SavedWorldContents(VoxelScene Scene, IReadOnlyList<SavedFluid> Fluids, SavedTerrain Terrain)
{
    private static readonly (int X, int Z)[] Neighbors = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    public static SavedWorldContents Read(string path, AreaSelection selection)
    {
        selection.Validate();
        var terrain = new SavedTerrain(selection);
        var fluids = new Dictionary<(int X, int Y, int Z), SavedFluid>();
        var blockEntities = new List<SceneEntity>();
        var chestBlocks = new List<Voxel>();
        var report = AreaInventory.Scan(path, selection, null, blockEntities, (cx, cz, sections, blocks) =>
        {
            terrain.AddChunk(cx, cz, sections, blocks);
            foreach (var block in blocks)
            {
                if (block.Id is "minecraft:chest" or "minecraft:trapped_chest" or "minecraft:ender_chest")
                    chestBlocks.Add(block);
                var kind = FluidKind(block);
                if (kind is null) continue;
                int level = int.TryParse(block.Properties?.GetValueOrDefault("level"), out int value)
                    ? Math.Clamp(value, 0, 15) : 0;
                fluids.Add((block.X, block.Y, block.Z), new(block, kind, level, 0, 0, 0));
            }
        }, terrain.AddLight);
        // Only blocks drawn by a block-entity renderer (chests, beds, signs…) leave the terrain mesh;
        // hoppers, furnaces, barrels and the like keep their ordinary block models.
        foreach (var entity in blockEntities)
            if (terrain.Block((int)entity.X, (int)entity.Y, (int)entity.Z) is { } block && DrawnByEntityRenderer(block.Id))
                terrain.Remove((int)entity.X, (int)entity.Y, (int)entity.Z);

        var result = new List<SavedFluid>(fluids.Count);
        foreach (var fluid in fluids.Values)
        {
            var block = fluid.Block;
            double x = 0, z = 0;
            foreach (var (dx, dz) in Neighbors)
            {
                if (!fluids.TryGetValue((block.X + dx, block.Y, block.Z + dz), out var neighbor) ||
                    neighbor.Kind != fluid.Kind) continue;
                double difference = fluid.Height - neighbor.Height;
                x += dx * difference;
                z += dz * difference;
            }
            var y = fluid.Level >= 8 ? -1d : 0d;
            double length = Math.Sqrt(x * x + y * y + z * z);
            result.Add(length == 0 ? fluid : fluid with { FlowX = x / length, FlowY = y / length, FlowZ = z / length });
        }
        var (entities, warnings) = SceneEntities.Read(path, selection);
        return new(new VoxelScene(report, chestBlocks, entities, blockEntities, warnings), result, terrain);
    }

    /// <summary>Blocks whose vanilla block model has no geometry; the game draws them with a block-entity renderer.</summary>
    public static bool DrawnByEntityRenderer(string blockId)
    {
        var name = blockId.StartsWith("minecraft:", StringComparison.Ordinal) ? blockId[10..] : blockId;
        return name is "chest" or "trapped_chest" or "ender_chest" or "decorated_pot" or "conduit" or
                   "end_portal" or "end_gateway" or "moving_piston" ||
               name.EndsWith("_bed", StringComparison.Ordinal) || name.EndsWith("_sign", StringComparison.Ordinal) ||
               name.EndsWith("_banner", StringComparison.Ordinal) || name.EndsWith("_skull", StringComparison.Ordinal) ||
               name.EndsWith("_head", StringComparison.Ordinal) && name != "piston_head" ||
               name.EndsWith("shulker_box", StringComparison.Ordinal);
    }

    private static string? FluidKind(Voxel block) => block.Id switch
    {
        "minecraft:water" or "minecraft:lava" => block.Id,
        "minecraft:bubble_column" or "minecraft:kelp" or "minecraft:kelp_plant" or
        "minecraft:seagrass" or "minecraft:tall_seagrass" => "minecraft:water",
        _ => block.Properties?.GetValueOrDefault("waterlogged") == "true" ? "minecraft:water" : null
    };
}

public sealed class SavedTerrain
{
    private readonly ushort[] _cells;
    private readonly int _width, _height, _depth, _plane, _x, _y, _z;
    private readonly Dictionary<string, ushort> _indices = new();
    private readonly AreaSelection _selection;
    private readonly System.Collections.BitArray _columns;
    private readonly HashSet<(int X, int Y, int Z)> _knownSections = new();
    private readonly List<Voxel> _palette = [new(0, 0, 0, "minecraft:air")];

    internal SavedTerrain(AreaSelection selection)
    {
        _selection = selection;
        (_x, _y, _z) = (selection.MinX, selection.Height.Min, selection.MinZ);
        (_width, _height, _depth) = (selection.MaxX - _x + 1, selection.Height.Max - _y + 1, selection.MaxZ - _z + 1);
        long volume = (long)_width * _height * _depth;
        if (volume > 80_000_000)
            throw new ArgumentException("選區原況最多載入 8,000 萬個方塊位置。請縮小選區或限制高度。");
        _plane = _width * _depth;
        _columns = new System.Collections.BitArray(_plane);
        _cells = new ushort[(int)volume];
    }

    private int Index(int x, int y, int z) => (y - _y) * _plane + (z - _z) * _width + x - _x;

    // Stored light per chunk section, one byte per cell (sky × 16 + block). A section whose cells all hold the same
    // value (open sky, solid rock) shares a one-byte array from Uniform instead of keeping 4,096 bytes.
    private readonly Dictionary<(int X, int Y, int Z), byte[]> _light = new();
    private static readonly byte[][] Uniform = Enumerable.Range(0, 256).Select(i => new[] { (byte)i }).ToArray();

    /// <summary>Sections holding a full light array, and sections stored as one value; for memory reports.</summary>
    public (int Full, int Uniform) LightSections => (_light.Values.Count(a => a.Length > 1), _light.Values.Count(a => a.Length == 1));

    /// <summary>
    /// Keeps a chunk's stored light. Where a section leaves out its sky light, the game takes it from the lowest layer
    /// of the nearest section above that has one (full daylight if there is none); missing block light is 0.
    /// </summary>
    internal void AddLight(int cx, int cz, IReadOnlyList<SectionLight> sections)
    {
        byte[]? above = null;   // lowest layer (256 sky values) of the nearest section above with sky light
        foreach (var section in sections.OrderByDescending(s => s.Y))
        {
            var cells = new byte[4096];
            bool uniform = true;
            for (int i = 0; i < 4096; i++)
            {
                int sky = section.Sky is { Length: >= 2048 } s ? s[i >> 1] >> ((i & 1) * 4) & 15 : above?[i & 255] ?? 15;
                int block = section.Block is { Length: >= 2048 } b ? b[i >> 1] >> ((i & 1) * 4) & 15 : 0;
                cells[i] = (byte)(sky << 4 | block);
                uniform &= cells[i] == cells[0];
            }
            if (section.Sky is { Length: >= 2048 })
            {
                above ??= new byte[256];
                for (int i = 0; i < 256; i++) above[i] = (byte)(cells[i] >> 4);
            }
            _light[(cx, section.Y, cz)] = uniform ? Uniform[cells[0]] : cells;
        }
    }

    /// <summary>
    /// Stored light of a cell (air included) as sky × 16 + block, straight from the save; full daylight where the save
    /// has none (above the highest section) and outside the selection, so the cut sides of a selection stay readable
    /// instead of taking the darkness of the rock beyond them.
    /// </summary>
    public byte Light(int x, int y, int z)
    {
        if ((uint)(x - _x) >= _width || (uint)(y - _y) >= _height || (uint)(z - _z) >= _depth ||
            !_columns[(z - _z) * _width + x - _x]) return BlockLighting.Daylight;
        if (!_light.TryGetValue((x >> 4, y >> 4, z >> 4), out var cells)) return BlockLighting.Daylight;
        return cells.Length == 1 ? cells[0] : cells[((y & 15) << 8) | ((z & 15) << 4) | (x & 15)];
    }

    internal void AddChunk(int cx, int cz, IReadOnlyList<int> sections, IReadOnlyList<Voxel> blocks)
    {
        foreach (int y in sections) _knownSections.Add((cx, y, cz));
        int startX = Math.Max(_x, cx * 16), startZ = Math.Max(_z, cz * 16);
        for (int z = startZ; z < Math.Min(_z + _depth, cz * 16 + 16); z++)
        for (int x = startX; x < Math.Min(_x + _width, cx * 16 + 16); x++)
            if (_selection.Contains(x, z)) _columns[(z - _z) * _width + x - _x] = true;
        var current = new Dictionary<(string, IReadOnlyDictionary<string, string>?, string), ushort>();
        foreach (var block in blocks)
        {
            if (block.Id is "minecraft:water" or "minecraft:lava") continue;
            var local = (block.Id, block.Properties, block.Biome);
            if (!current.TryGetValue(local, out var id))
            {
                var key = block.Id + "|" + block.Biome + "|" + (block.Properties is { Count: > 0 } state
                    ? string.Join(",", state.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)) : "");
                if (!_indices.TryGetValue(key, out id))
                {
                    id = checked((ushort)_palette.Count);
                    _indices.Add(key, id);
                    _palette.Add(block);
                }
                current.Add(local, id);
            }
            _cells[Index(block.X, block.Y, block.Z)] = id;
        }
    }

    private readonly Dictionary<(int X, int Y, int Z), Voxel> _removed = new();

    /// <summary>Clears a cell drawn by a block entity, keeping its block state for collision.</summary>
    internal void Remove(int x, int y, int z)
    {
        if (!IsSolid(x, y, z)) return;
        _removed[(x, y, z)] = _palette[_cells[Index(x, y, z)]];
        _cells[Index(x, y, z)] = 0;
    }

    private bool[]? _occluders;

    /// <summary>
    /// Records which block states hide the faces of their neighbours. Without it every stored block counts as
    /// opaque, which hides the ground under flowers, torches, carpets and similar blocks.
    /// </summary>
    public void SetOccluders(Func<Voxel, bool> occludes) =>
        _occluders = _palette.Select((block, index) => index != 0 && occludes(block)).ToArray();

    /// <summary>Name-based fallback for previews without the client's block models.</summary>
    public static bool LikelyOccludes(Voxel block)
    {
        var id = block.Id;
        return BlockCollision.Top(id, block.Properties) == BlockCollision.Full && !id.Contains("glass") &&
            !id.EndsWith("leaves") && !id.EndsWith("_door") && !id.EndsWith("_trapdoor") && !id.EndsWith("_stairs") &&
            !id.EndsWith("_slab") && id is not ("minecraft:ice" or "minecraft:iron_bars" or "minecraft:spawner" or
                "minecraft:scaffolding" or "minecraft:hopper" or "minecraft:lectern" or "minecraft:chain" or "minecraft:lantern");
    }

    /// <summary>True when the cell holds a block that hides adjacent faces.</summary>
    public bool Occludes(int x, int y, int z) =>
        IsSolid(x, y, z) && (_occluders is not { } mask || mask[_cells[Index(x, y, z)]]);

    private bool Open(int index) => _cells[index] == 0 || _occluders is { } mask && !mask[_cells[index]];

    /// <summary>Empties a box (inclusive) so another layer, such as a machine replay, can draw it instead.</summary>
    public void ClearBox(int minX, int minY, int minZ, int maxX, int maxY, int maxZ)
    {
        for (int y = Math.Max(minY, _y); y <= Math.Min(maxY, _y + _height - 1); y++)
        for (int z = Math.Max(minZ, _z); z <= Math.Min(maxZ, _z + _depth - 1); z++)
        for (int x = Math.Max(minX, _x); x <= Math.Min(maxX, _x + _width - 1); x++)
        {
            _cells[Index(x, y, z)] = 0;
            _removed.Remove((x, y, z));
        }
    }

    /// <summary>Block state of a terrain cell, or of a block entity removed from the terrain.</summary>
    public Voxel? Block(int x, int y, int z) =>
        IsSolid(x, y, z) ? _palette[_cells[Index(x, y, z)]] : _removed.GetValueOrDefault((x, y, z));

    public bool IsSolid(int x, int y, int z) =>
        (uint)(x - _x) < _width && (uint)(y - _y) < _height && (uint)(z - _z) < _depth &&
        _cells[Index(x, y, z)] != 0;

    internal bool IsKnown(int x, int y, int z) =>
        (uint)(x - _x) < _width && (uint)(y - _y) < _height && (uint)(z - _z) < _depth &&
        _columns[(z - _z) * _width + x - _x] && _knownSections.Contains((x >> 4, y >> 4, z >> 4));

    internal string? BlockId(int x, int y, int z) =>
        IsSolid(x, y, z) ? _palette[_cells[Index(x, y, z)]].Id : null;

    /// <summary>
    /// The highest block of a column that rain would land on (plants and other walk-through blocks do not count)
    /// and its biome; null where the column is empty or outside the selection.
    /// </summary>
    public (int Y, string Biome)? Surface(int x, int z)
    {
        if ((uint)(x - _x) >= _width || (uint)(z - _z) >= _depth) return null;
        for (int y = _y + _height - 1; y >= _y; y--)
        {
            ushort id = _cells[Index(x, y, z)];
            if (id == 0) continue;
            var block = _palette[id];
            if (BlockCollision.Top(block.Id, block.Properties) > 0) return (y, block.Biome);
        }
        return null;
    }

    public IEnumerable<Voxel> SurfaceBlocks()
    {
        int i = 0;
        for (int y = 0; y < _height; y++)
        for (int z = 0; z < _depth; z++)
        for (int x = 0; x < _width; x++, i++)
        {
            ushort id = _cells[i];
            if (id != 0 && (x == 0 || x + 1 == _width || y == 0 || y + 1 == _height || z == 0 ||
                z + 1 == _depth || _occluders is { } mask && !mask[id] || Open(i - 1) || Open(i + 1) ||
                Open(i - _width) || Open(i + _width) || Open(i - _plane) || Open(i + _plane)))
                yield return _palette[id] with { X = x + _x, Y = y + _y, Z = z + _z };
        }
    }
}
