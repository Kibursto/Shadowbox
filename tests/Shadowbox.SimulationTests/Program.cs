// Local simulation walking rules on in-memory terrain; no world files needed.
using System.Text.Json.Nodes;
using Shadowbox.Core;

int uuid = 0;
var floor = new Dictionary<string, (string Id, Dictionary<string, string>? State, double Feet)>
{
    ["dirt path"] = ("minecraft:dirt_path", null, 63 + 15 / 16d),
    ["farmland"] = ("minecraft:farmland", null, 63 + 15 / 16d),
    ["bottom slab"] = ("minecraft:oak_slab", new() { ["type"] = "bottom" }, 63.5),
};
foreach (var (name, (id, state, feet)) in floor)
{
    // The partial block replaces the top layer, so the mob stands inside cell 63.
    var sim = World((x, y, z) => y < 63 ? Stone : y == 63 ? new(x, y, z, id, state) : null, [Mob("minecraft:villager", 8.5, feet, 8.5)]);
    var path = Run(sim, 200);
    Check(Moved(path) > 1, $"villager walks on {name}");
    Check(path.All(p => Near(p.Y, feet)), $"villager stays on top of {name}");
}
{
    var sim = World((x, y, z) => y < 64 ? Stone : y == 64 ? new(x, y, z, "minecraft:white_carpet") : null,
        [Mob("minecraft:villager", 8.5, 64.0625, 8.5)]);
    var path = Run(sim, 200);
    Check(Moved(path) > 1 && path.All(p => Near(p.Y, 64.0625)), "villager walks on carpet");
}
{
    string[] decorations = ["minecraft:poppy", "minecraft:torch", "minecraft:rail", "minecraft:oak_sign", "minecraft:wheat"];
    var sim = World((x, y, z) => y < 64 ? Stone : y == 64 && (x + z) % 2 == 0 ? new(x, y, z, decorations[(x * 7 + z) % 5]) : null,
        [Mob("minecraft:villager", 8.5, 64, 8.5)]);
    var path = Run(sim, 200);
    Check(Moved(path) > 1 && path.All(p => Near(p.Y, 64)), "flowers, torches, rails, signs and crops are walk-through");
}
{
    // Grass and dirt-path strips alternate; the villager crosses the 1/16 step both ways.
    var sim = World((x, y, z) => y < 63 ? Stone : y == 63 ? new(x, y, z, x % 2 == 0 ? "minecraft:grass_block" : "minecraft:dirt_path") : null,
        [Mob("minecraft:villager", 8.5, 64, 8.5)]);
    var path = Run(sim, 300);
    Check(path.Any(p => Near(p.Y, 63.9375)) && path.Any(p => Near(p.Y, 64)), "villager steps between grass and path");
    Check(path.All(p => p.Y > 63.9 && p.Y < 64.01), "no sinking or floating across the path edge");
}
{
    // 1x1 cell two blocks high, like a trading hall.
    var sim = World((x, y, z) => y < 64 || (y < 66 && (Math.Abs(x - 8) == 1 && Math.Abs(z - 8) <= 1 || Math.Abs(z - 8) == 1 && Math.Abs(x - 8) <= 1)) ? Stone : null,
        [Mob("minecraft:villager", 8.5, 64, 8.5)]);
    LocalSimulationFrame last = null!;
    for (int i = 0; i < 40; i++) last = sim.Advance(8.5, 8.5);
    Check(last.Enclosed == 1 && last.StartBlocked == 0, "enclosed villager is reported");
    Check(Near(last.Entities[0].X, 8.5) && Near(last.Entities[0].Z, 8.5), "enclosed villager stays put");
    Check(sim.DescribeStuck(5).Single().Contains("四周沒有"), "enclosed diagnostic text");
}
{
    // Cows inside a fence ring never jump the 1.5-high fence.
    var sim = World((x, y, z) => y < 64 ? Stone : y == 64 && (x is 4 or 12 && z is >= 4 and <= 12 || z is 4 or 12 && x is >= 4 and <= 12)
        ? new(x, y, z, "minecraft:oak_fence") : null, [Mob("minecraft:cow", 8.5, 64, 8.5)]);
    var path = Run(sim, 400);
    Check(Moved(path) > 1 && path.All(p => p.X > 5 && p.X < 12 && p.Z > 5 && p.Z < 12 && Near(p.Y, 64)), "fences keep animals in");
}
{
    // One-block step: villager can jump up and step down, never ends inside the step.
    var sim = World((x, y, z) => y < 64 || y == 64 && x >= 9 ? Stone : null, [Mob("minecraft:villager", 7.5, 64, 8.5)]);
    var path = Run(sim, 600);
    Check(path.Any(p => Near(p.Y, 65)), "villager jumps onto a one-block step");
    Check(path.All(p => p.Y < 65 + 1e-6 && (p.X < 9 + .3 || p.Y > 64.99 || p.X < 9)), "never stands inside the step");
}
{
    // Chests are block entities removed from drawn terrain; their 14/16 collision still applies.
    var sim = World((x, y, z) => y < 64 ? Stone : y == 64 && x == 8 && z == 8 ? new(x, y, z, "minecraft:chest") : null,
        [Mob("minecraft:villager", 8.5, 64.875, 8.5)], removeAt: (8, 64, 8));
    var path = Run(sim, 200);
    Check(Moved(path) > 1, "villager steps off a chest");
}
{
    // Villager pen of one-deep water (as in the user's world): wades around, never enters the two-deep strip.
    var water = new List<SavedFluid>();
    for (int x = 4; x <= 14; x++) for (int z = 4; z <= 12; z++)
    {
        water.Add(new(new(x, 64, z, "minecraft:water"), "minecraft:water", x == 8 && z == 8 ? 0 : 1, 0, 0, 0));
        if (x >= 13) water.Add(new(new(x, 63, z, "minecraft:water"), "minecraft:water", 0, 0, 0, 0));
    }
    var sim = World((x, y, z) => y < 63 || y == 63 && !(x is >= 13 and <= 14 && z is >= 4 and <= 12) ? Stone : null,
        [Mob("minecraft:villager", 8.5, 64, 8.5)], fluids: water);
    var path = Run(sim, 300);
    Check(Moved(path) > 1 && path.All(p => Near(p.Y, 64) && p.X < 13), "villager wades in shallow water, avoids deep water");
}
{
    // Saved position on unknown terrain: reported, not crashed.
    var sim = World((x, y, z) => y < 64 ? Stone : null, [Mob("minecraft:villager", 8.5, 69.5, 8.5)]);
    var frame = sim.Advance(8.5, 8.5);
    for (int i = 0; i < 10; i++) frame = sim.Advance(8.5, 8.5);
    Check(frame.StartBlocked == 1 && sim.DescribeStuck(5).Single().Contains("無法起步"), "unstandable start is reported");
}
{
    // Surface: grass under a flower is visible once flowers are known not to occlude.
    var selection = new AreaSelection("overworld", [new(0, 0), new(2, 0), new(2, 2), new(0, 2)], false, 0, 2);
    var terrain = new SavedTerrain(selection);
    var cells = new List<Voxel>();
    for (int x = 0; x <= 2; x++) for (int y = 0; y <= 2; y++) for (int z = 0; z <= 2; z++)
        cells.Add(new(x, y, z, x == 1 && y == 2 && z == 1 ? "minecraft:poppy" : "minecraft:grass_block"));
    terrain.AddChunk(0, 0, [0], cells);
    bool Center(SavedTerrain t) => t.SurfaceBlocks().Any(v => (v.X, v.Y, v.Z) == (1, 1, 1));
    Check(!Center(terrain), "fully enclosed block is hidden without occlusion data");
    terrain.SetOccluders(SavedTerrain.LikelyOccludes);
    Check(Center(terrain) && !terrain.Occludes(1, 2, 1) && terrain.Occludes(0, 0, 0), "flower leaves the grass below visible");
}
Check(SavedWorldContents.DrawnByEntityRenderer("minecraft:chest") && SavedWorldContents.DrawnByEntityRenderer("minecraft:red_bed") &&
      SavedWorldContents.DrawnByEntityRenderer("minecraft:oak_wall_hanging_sign") && SavedWorldContents.DrawnByEntityRenderer("minecraft:player_head") &&
      !SavedWorldContents.DrawnByEntityRenderer("minecraft:hopper") && !SavedWorldContents.DrawnByEntityRenderer("minecraft:furnace") &&
      !SavedWorldContents.DrawnByEntityRenderer("minecraft:piston_head") && !SavedWorldContents.DrawnByEntityRenderer("minecraft:bell"),
      "only entity-rendered blocks leave the terrain");
Check(BlockCollision.Top("minecraft:oak_wall_sign") == 0 && BlockCollision.Top("minecraft:cobblestone_wall") == 1.5, "wall sign vs wall");
Check(BlockCollision.Top("minecraft:stone_slab", new Dictionary<string, string> { ["type"] = "top" }) == 1, "top slab is full");
Check(BlockCollision.Top("minecraft:snow", new Dictionary<string, string> { ["layers"] = "1" }) == 0 &&
      BlockCollision.Top("minecraft:snow", new Dictionary<string, string> { ["layers"] = "5" }) == .5, "snow layers");
Check(BlockCollision.Top("minecraft:oak_door", new Dictionary<string, string> { ["open"] = "true" }) == 0 &&
      BlockCollision.Top("minecraft:oak_door", new Dictionary<string, string> { ["open"] = "false" }) == 1, "doors");
Check(BlockCollision.Top("minecraft:crimson_stem") == 1 && BlockCollision.Top("minecraft:melon_stem") == 0 &&
      BlockCollision.Top("minecraft:mangrove_roots") == 1 && BlockCollision.Top("minecraft:warped_roots") == 0, "stem and root names");
Console.WriteLine("PASS: path, farmland, slab, carpet, decorations, path edges, enclosure, fences, jumps, chest fixtures, shallow water, unknown start, collision table, surface occlusion, entity-rendered blocks, life recording");

{
    // A recording of the same rules: one villager on open ground, one that cannot move (walled in), one dropped item.
    World((x, y, z) => y < 64 || (y < 66 && (Math.Abs(x - 3) == 1 && Math.Abs(z - 3) <= 1 || Math.Abs(z - 3) == 1 && Math.Abs(x - 3) <= 1)) ? Stone : null,
        [Mob("minecraft:villager", 10.5, 64, 10.5), Mob("minecraft:villager", 3.5, 64, 3.5), Mob("minecraft:item", 12.5, 64, 4.5)]);
    var life = LifeRecording.Bake(lastWorld!, 60, seed: 7);
    Check(life.Steps == 240 && life.ActorCount == 3 && life.MoverCount == 1, $"recording keeps a track only for the mob that moves ({life.MoverCount})");
    var start = life.Sample(0);
    Check(Near(start[0].X, 10.5) && Near(start[0].Z, 10.5) && Near(start[1].X, 3.5), "recording starts where the save left the mobs");
    int period = 2 * (life.Steps - 1);
    double longest = 0, travelled = 0;
    bool mirrored = true, still = true;
    var before = start;
    for (int step = 1; step <= period * 3; step++)
    {
        var now = life.Sample(step);
        double hop = Math.Sqrt(Math.Pow(now[0].X - before[0].X, 2) + Math.Pow(now[0].Y - before[0].Y, 2) + Math.Pow(now[0].Z - before[0].Z, 2));
        longest = Math.Max(longest, hop);
        travelled += hop;
        var twin = life.Sample(period - step % period);
        if (!Near(now[0].X, twin[0].X) || !Near(now[0].Z, twin[0].Z)) mirrored = false;
        if (now[1] != start[1] || now[2] != start[2]) still = false;
        before = now;
    }
    Check(travelled > 20, $"recorded villager keeps walking ({travelled:0} blocks over three loops)");
    Check(longest < .45, $"playback never jumps, also where it turns round or starts over (longest hop {longest:0.00})");
    Check(mirrored, "the way back retraces the way out");
    Check(still, "mobs that never moved are the saved ones, untouched");
    // On the way back the mob faces the way it walks.
    bool facing = true;
    for (int step = life.Steps + 1; step < period - 1; step++)
    {
        var a = life.Sample(step)[0];
        var b = life.Sample(step + 1)[0];
        double dx = b.X - a.X, dz = b.Z - a.Z;
        if (dx * dx + dz * dz < .01) continue;
        double heading = Math.Atan2(-dx, dz) * 180 / Math.PI, off = Math.Abs(((b.Yaw - heading) % 360 + 540) % 360 - 180);
        if (off > 1) facing = false;
    }
    Check(facing, "walking the path backward, the mob faces where it is going");
    var file = Path.Combine(Path.GetTempPath(), $"shadowbox-life-test-{Environment.ProcessId}.life.gz");
    try
    {
        life.Write(file);
        var read = LifeRecording.Read(file);
        Check(read.Steps == life.Steps && read.MoverCount == 1 && Enumerable.Range(0, period).All(i => read.Sample(i).SequenceEqual(life.Sample(i))),
            "recording reads back exactly as written");
        File.WriteAllBytes(file, File.ReadAllBytes(file)[..40]);
        bool rejected = false;
        try { LifeRecording.Read(file); } catch (InvalidDataException) { rejected = true; }
        Check(rejected, "a cut-off recording is refused");
    }
    finally { File.Delete(file); }
    Check(LifeRecording.Key(lastWorld!) == LifeRecording.Key(lastWorld!) && LifeRecording.Key(lastWorld!).Length == 24, "recording key is stable");
}

static Voxel? StoneAt(int x, int y, int z) => new(x, y, z, "minecraft:stone");

LocalSimulation World(Func<int, int, int, Voxel?> block, SceneEntity[] entities, (int X, int Y, int Z)? removeAt = null,
    IReadOnlyList<SavedFluid>? fluids = null)
{
    var selection = new AreaSelection("overworld", [new(0, 0), new(15, 0), new(15, 15), new(0, 15)], false, 48, 79);
    var terrain = new SavedTerrain(selection);
    var blocks = new List<Voxel>();
    for (int y = 48; y <= 79; y++) for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++)
        if ((block(x, y, z) is var b && ReferenceEquals(b, Stone) ? StoneAt(x, y, z) : b) is { } v) blocks.Add(v);
    // Sections 3 and 4 cover Y 48..79; leave Y 68+ unknown in the "unknown start" case by omitting nothing here.
    terrain.AddChunk(0, 0, entities.Any(e => e.Y > 68) ? [3] : [3, 4], blocks);
    var blockEntities = new List<SceneEntity>();
    if (removeAt is var (rx, ry, rz))
    {
        terrain.Remove(rx, ry, rz);
        blockEntities.Add(new("minecraft:chest", rx, ry, rz, 0, 0, new JsonObject()));
    }
    var report = new AreaReport(1, "", DateTimeOffset.UnixEpoch, selection, 256, 256 * 32, blocks.Count, 1, 1, 0, 0,
        new Dictionary<string, long>(), new Dictionary<string, long>(), []);
    lastWorld = new SavedWorldContents(new VoxelScene(report, [], entities, blockEntities), fluids ?? [], terrain);
    return new LocalSimulation(lastWorld, seed: 7);
}

SceneEntity Mob(string id, double x, double y, double z) =>
    new(id, x, y, z, 0, 0, new JsonObject { ["UUID"] = new JsonArray(1, 2, 3, ++uuid) });

static List<ObservedEntity> Run(LocalSimulation sim, int steps)
{
    var path = new List<ObservedEntity>();
    for (int i = 0; i < steps; i++) path.Add(sim.Advance(8.5, 8.5).Entities[0]);
    return path;
}
static double Moved(List<ObservedEntity> path) => path.Max(p => Math.Abs(p.X - path[0].X) + Math.Abs(p.Z - path[0].Z));
static bool Near(double a, double b) => Math.Abs(a - b) < 1e-3;
static void Check(bool ok, string message) { if (!ok) throw new Exception("FAIL: " + message); }
partial class Program { static SavedWorldContents? lastWorld; static readonly Voxel Stone = new(0, 0, 0, "minecraft:stone"); }
