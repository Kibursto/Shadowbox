using System.Buffers.Binary;
using fNbt;
using Shadowbox.Core;

// Pure lighting logic: time of day, the lightmap, face light choice and the stored-light lookup.
int passed = 0;
void Check(bool ok, string message) { if (!ok) throw new Exception("FAIL: " + message); passed++; }
bool Near(double a, double b, double e = 1e-3) => Math.Abs(a - b) <= e;

// Time of day (the game's own curves).
Check(Near(DayCycle.CelestialAngle(DayCycle.Noon), 0) && Near(DayCycle.CelestialAngle(DayCycle.Midnight), .5), "noon/midnight sun angle");
Check(Near(DayCycle.SkyDarken(DayCycle.Noon), 1) && Near(DayCycle.SkyDarken(DayCycle.Midnight), .2), "sky darkening day 1, night 0.2");
Check(Near(DayCycle.SkyDarken(DayCycle.Noon, rain: 1), 1 - 5 / 16.0 * .8, 1e-6), "rain takes 5/16 of the daylight");
Check(DayCycle.SkyDarken(DayCycle.Noon, 1, 1) < DayCycle.SkyDarken(DayCycle.Noon, 1, 0), "thunder darkens more");
Check(DayCycle.SkyDarken(DayCycle.Sunset) is > .2 and < 1, "sunset is in between");
for (long t = DayCycle.Noon; t < DayCycle.Midnight; t += 500)
    Check(DayCycle.SkyDarken(t + 500) <= DayCycle.SkyDarken(t) + 1e-9, $"afternoon gets darker at {t}");
Check(Near(DayCycle.SkyFactor(.2, flash: 1), 1) && Near(DayCycle.SkyFactor(1), 1), "lightning flash lights the sky fully");
Check(DayCycle.StarBrightness(DayCycle.Noon) == 0 && DayCycle.StarBrightness(DayCycle.Midnight) > .4, "stars only at night");
Check(DayCycle.StarBrightness(DayCycle.Midnight, rain: 1) == 0, "rain hides the stars");
Check(DayCycle.VisibleStars(12500) < .03 && DayCycle.VisibleStars(23500) < .03, "stars are next to invisible at dusk and dawn");
Check(DayCycle.VisibleStars(DayCycle.Midnight) > .99 && DayCycle.VisibleStars(DayCycle.Noon) == 0, "stars full at midnight, none at noon");
Check(DayCycle.VisibleStars(13000) < DayCycle.VisibleStars(13500), "stars come out as the sky darkens");
Check(DayCycle.SunsetGlow(DayCycle.Noon) is null && DayCycle.SunsetGlow(DayCycle.Sunset) is { A: > .3 }, "sunset glow");
Check(DayCycle.SunDirection(DayCycle.Sunrise + 300).X > .9 && DayCycle.SunDirection(DayCycle.Sunset - 300).X < -.9, "sun rises east, sets west");
Check(DayCycle.MoonPhase(0) == 0 && DayCycle.MoonPhase(24000 * 9 + 5) == 1 && DayCycle.MoonPhase(24000 * 8 + 100) == 0, "moon phase per day");
Check(DayCycle.Clock(DayCycle.Noon) == "12:00" && DayCycle.Clock(0) == "06:00" && DayCycle.Clock(DayCycle.Midnight) == "00:00", "clock");
Check(DayCycle.Wrap(24000L * 1000 + 13000) == 13000 && DayCycle.Wrap(-1) == 23999, "level.dat DayTime wraps");

// Lightmap.
var vanilla = LightStyle.Vanilla;
(double R, double G, double B) Map(double sky, double block, long time, LightStyle style, double rain = 0)
{
    double darken = DayCycle.SkyDarken(time, rain);
    return Lightmap.Color(sky, block, DayCycle.SkyFactor(darken), Lightmap.SkyLightColor(darken, style), style);
}
var noon = Map(15, 0, DayCycle.Noon, vanilla);
Check(noon.R > .97 && noon.G > .97 && noon.B > .97, $"noon in the open looks as before lighting ({noon})");
var night = Map(15, 0, DayCycle.Midnight, vanilla);
Check(night.R < .6 && night.B > night.R, $"midnight in the open is dark and bluish ({night})");
var torch = Map(0, 14, DayCycle.Midnight, vanilla);
Check(torch.R > .9 && torch.R >= torch.B, $"torch light is bright and warm ({torch})");
var cave = Map(0, 0, DayCycle.Noon, vanilla);
Check(cave.R < .1, $"a dark cave stays dark at noon ({cave})");
Check(Map(15, 0, DayCycle.Noon, vanilla, rain: 1).R < noon.R, "rain darkens the light");
for (int level = 0; level < 15; level++)
{
    Check(Map(level + 1, 0, DayCycle.Noon, vanilla).R >= Map(level, 0, DayCycle.Noon, vanilla).R, $"sky light grows with level {level}");
    Check(Map(0, level + 1, DayCycle.Midnight, vanilla).R >= Map(0, level, DayCycle.Midnight, vanilla).R, $"block light grows with level {level}");
}
Check(Map(8, 0, DayCycle.Noon, LightStyle.Soft).R > Map(8, 0, DayCycle.Noon, vanilla).R, "soft style lifts the shadows");
var warm = Map(0, 12, DayCycle.Midnight, LightStyle.WarmNight);
Check(warm.R - warm.B > torch.R - torch.B, "warm night style makes torches warmer");
Check(Map(0, 0, DayCycle.Midnight, LightStyle.Off) == (1, 1, 1), "no-lighting style is the old look");
Check(Lightmap.Brightness(0) == 0 && Lightmap.Brightness(1) == 1 && Near(Lightmap.Brightness(.5), .2), "brightness curve");

// Face light choice.
Check(BlockLighting.Pack(15, 3) == 0xF3 && BlockLighting.Sky(0xF3) == 15 && BlockLighting.Block(0xF3) == 3, "packing");
var open = BlockLighting.Corner(0xF0, 0xF0, 0xF0, 0xF0, true, true);
Check(open == (15f, 0f), "open ground corner");
var wall = BlockLighting.Corner(0xF0, 0x00, 0xF0, 0xC0, false, true);
Check(wall == (14.25f, 0f), $"solid side counts as the centre ({wall})");
var hidden = BlockLighting.Corner(0x80, 0x00, 0x00, 0xF0, false, false);
Check(hidden == (8f, 0f), $"diagonal hidden behind two solid sides ({hidden})");
Check(BlockLighting.Inner(0x00, 0xF0, true) == 0xF0 && BlockLighting.Inner(0x5A, 0xF0, false) == 0x5A, "inner face light");
Check(BlockLighting.Flat(0x00, 0x7E) == 0x7E && BlockLighting.Flat(0xF0, 0x7E) == 0xF0, "flat face light");
Check(BlockLighting.Emission("minecraft:glowstone", null) == 15 && BlockLighting.Emission("minecraft:stone", null) == 0, "emission");
Check(BlockLighting.Emission("minecraft:furnace", new Dictionary<string, string> { ["lit"] = "true" }) == 13 &&
      BlockLighting.Emission("minecraft:furnace", new Dictionary<string, string> { ["lit"] = "false" }) == 0, "lit furnace");
Check(BlockLighting.Emission("minecraft:respawn_anchor", new Dictionary<string, string> { ["charges"] = "4" }) == 15, "anchor");

// Stored light read from a save, including sections that leave their sky light out.
var world = Path.Combine(Path.GetTempPath(), "shadowbox-light-" + Guid.NewGuid());
Directory.CreateDirectory(Path.Combine(world, "region"));
File.WriteAllBytes(Path.Combine(world, "level.dat"), [0]);
try
{
    WriteChunk();
    var contents = SavedWorldContents.Read(world, new AreaSelection("overworld", [new(0, 0), new(15, 0), new(15, 15), new(0, 15)], false, 0, 47));
    var terrain = contents.Terrain;
    Check(terrain.Light(5, 1, 5) == BlockLighting.Pack(11, 14), $"stored sky and block light ({terrain.Light(5, 1, 5):X2})");
    Check(terrain.Light(6, 1, 5) == BlockLighting.Pack(11, 0), "neighbour cell");
    Check(terrain.Light(3, 20, 3) == BlockLighting.Pack(9, 0) && terrain.Light(4, 20, 3) == BlockLighting.Pack(15, 0),
        "missing sky light comes from the section above");
    Check(terrain.Light(3, 40, 3) == BlockLighting.Pack(9, 0), "section above keeps its own array");
    Check(terrain.Light(3, 100, 3) == BlockLighting.Daylight, "above the selection is daylight");
    Check(terrain.Light(3, -1, 3) == BlockLighting.Daylight && terrain.Light(16, 1, 3) == BlockLighting.Daylight,
        "cut sides of the selection look into daylight");
    Check(terrain.LightSections.Full == 3, $"uniform sections are not stored in full ({terrain.LightSections})");
    Check(contents.Fluids.Count == 0, "fixture has no fluids");
}
finally { Directory.Delete(world, true); }

// Where to centre a selection: the single-player position, else the world spawn.
var levelFolder = Directory.CreateTempSubdirectory("shadowbox-level-").FullName;
try
{
    string level = Path.Combine(levelFolder, "level.dat");
    void Level(params NbtTag[] tags) => new NbtFile(new NbtCompound("") { new NbtCompound("Data", tags) }).SaveToFile(level, NbtCompression.GZip);
    Level(new NbtLong("DayTime", 30000), new NbtInt("SpawnX", -12), new NbtInt("SpawnZ", 40),
        new NbtCompound("Player") { new NbtList("Pos", new NbtTag[] { new NbtDouble(100.5), new NbtDouble(64), new NbtDouble(-200.25) }),
            new NbtString("Dimension", "minecraft:overworld") });
    var meta = WorldMetadata.Read(level);
    Check(meta.PlayerPosition == (100.5, 64, -200.25) && meta.PlayerDimension == "minecraft:overworld", "single-player position is read");
    Check(meta.Spawn == (-12, 40) && meta.DayTime == 30000, "world spawn is read");
    Level(new NbtInt("SpawnX", 7), new NbtInt("SpawnZ", 8));
    meta = WorldMetadata.Read(level);
    Check(meta.PlayerPosition is null && meta.Spawn == (7, 8), "a server world has no player position");
    var square = new AreaSelection("overworld", AreaSelection.Square(100, -200, 64), true, 0, 0);
    square.Validate();
    Check(square.MinX == 36 && square.MaxX == 164 && square.MinZ == -264 && square.MaxZ == -136, "square around a point");
    Check(new AreaSelection("overworld", AreaSelection.Square(655, -574, 144), true, 0, 0).ChunkCount ==
        (long)(AreaSelection.Chunk(799) - AreaSelection.Chunk(511) + 1) * (AreaSelection.Chunk(-430) - AreaSelection.Chunk(-718) + 1), "chunk count of the bounding box");
    Check(new AreaSelection("overworld", [new(511, -688), new(800, -688), new(800, -461), new(511, -461)], true, 0, 0).ChunkCount == 300,
        "the 300-chunk test area counts 300");
    Check(AreaSelection.EstimatedMegabytes(300) is > 840 and < 900, "estimate matches the 300-chunk area while playing (≈ 860 MB)");
    Check(AreaSelection.EstimatedMegabytes(300, .25) < AreaSelection.EstimatedMegabytes(300), "a lower height range estimates less");
    Check(new AreaSelection("overworld", AreaSelection.Square(0, 0, 8), false, 0, 95).HeightFraction == .25, "height share of the range");
}
finally { Directory.Delete(levelFolder, true); }
Console.WriteLine($"PASS: {passed} checks — day cycle, lightmap, styles, face light, emission, stored light lookup, area helpers");

void WriteChunk()
{
    var root = new NbtCompound("") { new NbtInt("DataVersion", 4440), new NbtInt("xPos", 0), new NbtInt("zPos", 0), new NbtString("Status", "minecraft:full") };
    var sections = new NbtList("sections", NbtTagType.Compound);
    byte[] Nibbles(Func<int, int, int, int> value)
    {
        var data = new byte[2048];
        for (int i = 0; i < 4096; i++) data[i >> 1] |= (byte)(value(i & 15, i >> 8, (i >> 4) & 15) << ((i & 1) * 4));
        return data;
    }
    NbtCompound Air() => new("block_states") { new NbtList("palette", new NbtTag[] { new NbtCompound { new NbtString("Name", "minecraft:air") } }) };
    // Section 0: stone floor at y = 0, sky light 11 above it, a torch's 14 at (5, 1, 5).
    var palette = new NbtList("palette", new NbtTag[] { new NbtCompound { new NbtString("Name", "minecraft:air") }, new NbtCompound { new NbtString("Name", "minecraft:stone") } });
    var packed = new long[256];
    for (int i = 0; i < 256; i++) packed[i / 16] |= 1L << ((i % 16) * 4);
    sections.Add(new NbtCompound { new NbtByte("Y", 0), new NbtCompound("block_states") { palette, new NbtLongArray("data", packed) },
        new NbtByteArray("SkyLight", Nibbles((x, y, z) => y == 0 ? 0 : 11)), new NbtByteArray("BlockLight", Nibbles((x, y, z) => x == 5 && y == 1 && z == 5 ? 14 : 0)) });
    // Section 1: no light arrays at all; section 2: full daylight except column (3, 3).
    sections.Add(new NbtCompound { new NbtByte("Y", 1), Air() });
    sections.Add(new NbtCompound { new NbtByte("Y", 2), Air(), new NbtByteArray("SkyLight", Nibbles((x, y, z) => x == 3 && z == 3 ? 9 : 15)) });
    root.Add(sections);
    using var compressed = new MemoryStream();
    new NbtFile(root).SaveToStream(compressed, NbtCompression.ZLib);
    var payload = compressed.ToArray(); int count = (payload.Length + 5 + 4095) / 4096;
    var bytes = new byte[8192 + count * 4096];
    bytes[2] = 2; bytes[3] = (byte)count;
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8192), payload.Length + 1); bytes[8196] = 2; payload.CopyTo(bytes, 8197);
    File.WriteAllBytes(Path.Combine(world, "region", "r.0.0.mca"), bytes);
}
