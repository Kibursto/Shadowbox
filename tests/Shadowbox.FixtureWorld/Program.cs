// Writes small Java 1.21.8 worlds for the Godot smoke tests and demo recordings.
//   default    selection X/Z 0..12, Y 70..78: a villager on a dirt path among carpets and flowers.
//   --village  selection X/Z 0..31, Y 56..76: houses with carpet, paths, farmland, a slab plaza,
//              a fenced pen, a 1×1 trading cell and a spreading water source.
// Both cover the partial blocks that used to freeze the local simulation.
using System.Buffers.Binary;
using fNbt;

bool village = args.Contains("--village");
var folders = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
if (folders.Length != 1) { Console.Error.WriteLine("usage: Shadowbox.FixtureWorld [--village] <new world folder>"); return 2; }
var world = Path.GetFullPath(folders[0]);
if (Directory.Exists(world) && Directory.EnumerateFileSystemEntries(world).Any())
{ Console.Error.WriteLine("Destination must be new or empty."); return 1; }
Directory.CreateDirectory(Path.Combine(world, "region"));
Directory.CreateDirectory(Path.Combine(world, "entities"));
const int DataVersion = 4440;

var level = new NbtCompound("") { new NbtCompound("Data") {
    new NbtString("LevelName", village ? "Shadowbox village fixture" : "Shadowbox fixture"), new NbtInt("DataVersion", DataVersion),
    new NbtCompound("Version") { new NbtString("Name", "1.21.8"), new NbtInt("Id", DataVersion) },
    new NbtLong("Time", 24000), new NbtLong("DayTime", 6000), new NbtLong("LastPlayed", 0),
    new NbtByte("raining", 0), new NbtByte("thundering", 0), new NbtInt("SpawnX", 8), new NbtInt("SpawnY", 64), new NbtInt("SpawnZ", 8),
    // A single-player world keeps its player here (main screen: 「以玩家最後位置為中心」).
    new NbtCompound("Player") { new NbtList("Pos", new NbtTag[] { new NbtDouble(5.5), new NbtDouble(65), new NbtDouble(9.5) }),
        new NbtString("Dimension", "minecraft:overworld") } } };
new NbtFile(level).SaveToFile(Path.Combine(world, "level.dat"), NbtCompression.GZip);

var blockEntities = new List<NbtCompound>();
var mobs = new List<NbtCompound>();
Func<int, int, int, (string Id, (string, string)[] State)> block;
int chunks, minSection, maxSection;
int uuid = 0;

if (!village)
{
    chunks = 1; minSection = maxSection = 4;
    block = (x, y, z) =>
    {
        if (y < 70) return ("minecraft:stone", []);
        if (y == 70) return x is >= 1 and <= 11 && z is >= 1 and <= 11 ? ("minecraft:dirt_path", []) : ("minecraft:grass_block", [("snowy", "false")]);
        if (y == 71)
        {
            if (x == 11 && z == 11) return ("minecraft:chest", [("facing", "north"), ("type", "single"), ("waterlogged", "false")]);
            if (x == 9 && z == 3) return ("minecraft:water", [("level", "0")]);
            if (x == 11 && z == 1) return ("minecraft:lava", [("level", "0")]);
            if (x is 4 or 8 && z is >= 4 and <= 8) return ("minecraft:white_carpet", []);
            if (x == 6 && z is 2 or 10) return ("minecraft:poppy", []);
            if (x == 2 && z == 6) return ("minecraft:torch", []);
        }
        return ("minecraft:air", []);
    };
    Chest(11, 71, 11);
    mobs.Add(Mob("minecraft:villager", 6.5, 70.9375, 6.5));      // on dirt path
    mobs.Add(Mob("minecraft:cow", 4.5, 71.0625, 6.5));           // on carpet
}
else
{
    chunks = 2; minSection = 3; maxSection = 4;
    block = Village;
    Chest(3, 64, 3);
    Chest(9, 64, 9);
    Chest(3, 64, 6);
    Chest(4, 64, 6);
    foreach (var (id, x, y, z) in new[] { ("bed", 7, 64, 3), ("bed", 7, 64, 4), ("sign", 13, 64, 10), ("sign", 5, 65, 11),
                 ("banner", 12, 64, 11), ("skull", 12, 64, 13) })
        blockEntities.Add(new NbtCompound { new NbtString("id", "minecraft:" + id), new NbtInt("x", x), new NbtInt("y", y), new NbtInt("z", z) });
    foreach (var (x, z) in new[] { (15.5, 4.5), (4.5, 15.5), (26.5, 15.5), (15.5, 27.5) })
        mobs.Add(Villager(x, 63.9375, z, "mason"));               // dirt path
    mobs.Add(Villager(5.5, 64.0625, 5.5, "librarian"));           // carpet inside the house
    mobs.Add(Villager(7.5, 64.0625, 7.5, "cleric"));
    mobs.Add(Villager(22.5, 63.9375, 4.5, "farmer"));             // farmland
    mobs.Add(Villager(24.5, 64.5, 21.5, "fisherman"));            // bottom slabs
    mobs.Add(Villager(25.5, 64, 27.5, "toolsmith"));              // 1x1 trading cell: must stay put
    foreach (var (x, z) in new[] { (4.5, 23.5), (7.5, 25.5), (5.5, 26.5) }) mobs.Add(Mob("minecraft:cow", x, 64, z));
    foreach (var (x, z) in new[] { (8.5, 22.5), (4.5, 27.5) }) mobs.Add(Mob("minecraft:sheep", x, 64, z));
    foreach (var (x, z) in new[] { (6.5, 22.5), (8.5, 27.5) }) mobs.Add(Mob("minecraft:chicken", x, 64, z));
}

(string, (string, string)[]) Village(int x, int y, int z)
{
    bool house = x is >= 2 and <= 10 && z is >= 2 and <= 10, houseWall = house && (x is 2 or 10 || z is 2 or 10);
    bool path = x is >= 14 and <= 16 || z is >= 14 and <= 16;
    bool farm = x is >= 20 and <= 28 && z is >= 2 and <= 10;
    bool pen = x is >= 2 and <= 10 && z is >= 20 and <= 28, penEdge = pen && (x is 2 or 10 || z is 20 or 28);
    bool plaza = x is >= 19 and <= 29 && z is >= 19 and <= 23;
    bool cell = x is >= 24 and <= 26 && z is >= 26 and <= 28, cellWall = cell && !(x == 25 && z == 27);
    if (y < 60) return ("minecraft:stone", []);
    if (y < 63) return ("minecraft:dirt", []);
    if (y == 63)
    {
        if (house) return ("minecraft:oak_planks", []);
        if (farm) return x == 24 ? ("minecraft:water", [("level", "0")]) : ("minecraft:farmland", [("moisture", "7")]);
        if (path) return ("minecraft:dirt_path", []);
        return ("minecraft:grass_block", [("snowy", "false")]);
    }
    if (y is >= 64 and <= 66 && houseWall)
    {
        if (x == 6 && z == 10 && y <= 65)
            return ("minecraft:oak_door", [("facing", "south"), ("half", y == 64 ? "lower" : "upper"), ("hinge", "left"), ("open", "true"), ("powered", "false")]);
        if (y == 65 && (x is 2 or 10) && z == 6) return ("minecraft:glass_pane", []);
        return ("minecraft:oak_planks", []);
    }
    if (y == 67 && house) return ("minecraft:oak_slab", [("type", "bottom"), ("waterlogged", "false")]);
    if (y is 64 or 65 && cellWall) return ("minecraft:glass", []);
    if ((x, y, z) == (5, 65, 11)) return ("minecraft:spruce_wall_sign", [("facing", "south"), ("waterlogged", "false")]);
    if (y != 64) return ("minecraft:air", []);
    if (house)
    {
        if ((x, z) is (3, 3) or (9, 9)) return ("minecraft:chest", [("facing", "south"), ("type", "single"), ("waterlogged", "false")]);
        if ((x, z) is (3, 6) or (4, 6))   // double chest facing south: west half "right", east half "left"
            return ("minecraft:chest", [("facing", "south"), ("type", x == 3 ? "right" : "left"), ("waterlogged", "false")]);
        if ((x, z) is (7, 3) or (7, 4))   // bed with its head to the north
            return ("minecraft:red_bed", [("facing", "north"), ("occupied", "false"), ("part", z == 3 ? "head" : "foot")]);
        if ((x, z) == (9, 3)) return ("minecraft:crafting_table", []);
        if ((x, z) == (3, 9)) return ("minecraft:lectern", [("facing", "east"), ("has_book", "false"), ("powered", "false")]);
        return ((x + z) % 2 == 0 ? "minecraft:red_carpet" : "minecraft:white_carpet", []);
    }
    if (farm) return x == 24 ? ("minecraft:air", []) : ("minecraft:wheat", [("age", ((x + z) % 8).ToString())]);
    if (penEdge) return (x, z) == (6, 20)
        ? ("minecraft:oak_fence_gate", [("facing", "north"), ("in_wall", "false"), ("open", "false"), ("powered", "false")])
        : ("minecraft:oak_fence", []);
    if (plaza) return ("minecraft:smooth_stone_slab", [("type", "bottom"), ("waterlogged", "false")]);
    if ((x, z) is (13, 13) or (17, 13) or (13, 17) or (17, 17)) return ("minecraft:torch", []);
    if ((x, z) == (30, 30)) return ("minecraft:water", [("level", "0")]);
    if ((x, z) == (13, 10)) return ("minecraft:oak_sign", [("rotation", "0"), ("waterlogged", "false")]);
    if ((x, z) == (12, 11)) return ("minecraft:red_banner", [("rotation", "0")]);
    if ((x, z) == (12, 13)) return ("minecraft:skeleton_skull", [("powered", "false"), ("rotation", "0")]);
    if (!path && !pen && !cell && (x * 31 + z * 17) % 7 == 0)
        return (new[] { "minecraft:poppy", "minecraft:dandelion", "minecraft:cornflower", "minecraft:short_grass", "minecraft:oxeye_daisy" }[(x + z) % 5], []);
    return ("minecraft:air", []);
}

for (int cz = 0; cz < chunks; cz++)
for (int cx = 0; cx < chunks; cx++)
{
    var sections = new NbtList("sections", NbtTagType.Compound);
    for (int sy = minSection; sy <= maxSection; sy++)
        sections.Add(Section(cx, cz, sy));
    var chunk = new NbtCompound("") { new NbtInt("DataVersion", DataVersion), new NbtInt("xPos", cx), new NbtInt("zPos", cz),
        new NbtInt("yPos", -4), new NbtString("Status", "minecraft:full"), sections,
        new NbtList("block_entities", blockEntities.Where(e => e["x"]!.IntValue >> 4 == cx && e["z"]!.IntValue >> 4 == cz)
            .Select(e => (NbtTag)e.Clone()), NbtTagType.Compound) };
    var entities = new NbtCompound("") { new NbtInt("DataVersion", DataVersion), new NbtIntArray("Position", [cx, cz]),
        new NbtList("Entities", mobs.Where(m => (int)Math.Floor(((NbtList)m["Pos"]!)[0].DoubleValue) >> 4 == cx &&
            (int)Math.Floor(((NbtList)m["Pos"]!)[2].DoubleValue) >> 4 == cz).Select(m => (NbtTag)m.Clone()), NbtTagType.Compound) };
    WriteChunk(Path.Combine(world, "region", "r.0.0.mca"), cx, cz, chunk);
    WriteChunk(Path.Combine(world, "entities", "r.0.0.mca"), cx, cz, entities);
}
Console.WriteLine(world);
return 0;

NbtCompound Section(int cx, int cz, int sy)
{
    var palette = new List<(string, (string, string)[])>();
    var keys = new Dictionary<string, int>();
    var ids = new int[4096];
    for (int y = 0; y < 16; y++) for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++)
    {
        var b = block(cx * 16 + x, sy * 16 + y, cz * 16 + z);
        var key = b.Id + string.Concat(b.State.Select(p => "," + p.Item1 + "=" + p.Item2));
        if (!keys.TryGetValue(key, out var i)) { keys[key] = i = palette.Count; palette.Add(b); }
        ids[(y * 16 + z) * 16 + x] = i;
    }
    int bits = Math.Max(4, (int)Math.Ceiling(Math.Log2(palette.Count))), per = 64 / bits;
    var data = new long[(4096 + per - 1) / per];
    for (int i = 0; i < 4096; i++) data[i / per] |= (long)ids[i] << (i % per * bits);
    var states = new NbtCompound("block_states") { new NbtList("palette", palette.Select(p =>
    {
        var tag = new NbtCompound { new NbtString("Name", p.Item1) };
        if (p.Item2.Length > 0) tag.Add(new NbtCompound("Properties", p.Item2.Select(s => (NbtTag)new NbtString(s.Item1, s.Item2))));
        return (NbtTag)tag;
    })) };
    if (palette.Count > 1) states.Add(new NbtLongArray("data", data));
    return new NbtCompound { new NbtByte("Y", (byte)sy), states,
        new NbtCompound("biomes") { new NbtList("palette", new NbtTag[] { new NbtString("minecraft:plains") }) } };
}

void Chest(int x, int y, int z) => blockEntities.Add(new NbtCompound { new NbtString("id", "minecraft:chest"),
    new NbtInt("x", x), new NbtInt("y", y), new NbtInt("z", z), new NbtList("Items", NbtTagType.Compound) });

NbtCompound Mob(string id, double x, double y, double z) => new()
{
    new NbtString("id", id),
    new NbtList("Pos", new NbtTag[] { new NbtDouble(x), new NbtDouble(y), new NbtDouble(z) }),
    new NbtList("Rotation", new NbtTag[] { new NbtFloat(uuid * 47 % 360), new NbtFloat(0) }),
    new NbtIntArray("UUID", [0x6775, 0x6a75, 0, ++uuid]),
};

NbtCompound Villager(double x, double y, double z, string profession)
{
    var mob = Mob("minecraft:villager", x, y, z);
    mob.Add(new NbtCompound("VillagerData") { new NbtString("profession", "minecraft:" + profession),
        new NbtString("type", "minecraft:plains"), new NbtInt("level", 1) });
    return mob;
}

static void WriteChunk(string path, int cx, int cz, NbtCompound root)
{
    using var memory = new MemoryStream();
    new NbtFile(root).SaveToStream(memory, NbtCompression.ZLib);
    var payload = memory.ToArray();
    int sectors = (payload.Length + 5 + 4095) / 4096;
    var bytes = File.Exists(path) ? File.ReadAllBytes(path) : new byte[8192];
    int offset = bytes.Length / 4096, index = 4 * ((cx & 31) + (cz & 31) * 32);
    Array.Resize(ref bytes, bytes.Length + sectors * 4096);
    bytes[index] = (byte)(offset >> 16); bytes[index + 1] = (byte)(offset >> 8); bytes[index + 2] = (byte)offset;
    bytes[index + 3] = (byte)sectors;
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(offset * 4096), payload.Length + 1);
    bytes[offset * 4096 + 4] = 2;                            // zlib
    payload.CopyTo(bytes, offset * 4096 + 5);
    File.WriteAllBytes(path, bytes);
}
