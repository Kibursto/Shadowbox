// Server recordings (shadowbox-recording.jsonl.gz) read back and played: entities, appearing and leaving, liquids
// changing and going back on the way back. No world files needed.
// Optional argument: a real recording and its selection "minX,minZ,maxX,maxZ,minY,maxY" to run the same checks on.
using System.IO.Compression;
using Shadowbox.Core;

int failed = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
    if (!ok) failed++;
}

Check(SavedActors.FromText("00000001-0000-0002-ffff-fffe00000004") == "[1,2,-2,4]", "text UUIDs become the save's four ints");
Check(SavedActors.FromText("not-a-uuid") is null, "a bad UUID is refused");

var selection = new AreaSelection("overworld", [new(0, 0), new(20, 0), new(20, 20), new(0, 20)], false, 60, 80);
const string cow = "00000000-0000-0001-0000-000000000001", stone = "00000000-0000-0001-0000-000000000002",
    item = "00000000-0000-0001-0000-000000000003", wanderer = "00000000-0000-0001-0000-000000000004";
var lines = new List<string>
{
    """{"format":"shadowbox-server-recording","version":1,"dimension":"minecraft:overworld","corners":[{"x":-5,"z":-5},{"x":30,"z":-5},{"x":30,"z":30},{"x":-5,"z":30}],"minY":-64,"maxY":319,"sampleTicks":5,"startTick":1000,"observers":4}""",
    // Sample 0: everything. A cow, a stone statue (armor stand), one entity outside the selection, two water cells.
    $$"""{"t":1000,"e":[["{{cow}}","minecraft:cow",5.5,64,5.5,0,0,0.9,1.4],["{{stone}}","minecraft:armor_stand",8.5,64,8.5,90,0,0.5,1.975],["{{wanderer}}","minecraft:pig",25.5,64,5.5,0,0,0.9,0.9]],"f":[[3,64,3,"minecraft:water",0.8888889,8,true,0,0,0],[4,64,3,"minecraft:flowing_water",0.7777778,7,false,1,0,0]]}""",
    // Sample 1: the cow walks, an item drops, the flowing cell spreads further.
    $$"""{"t":1005,"e":[["{{cow}}","minecraft:cow",6.0,64,5.5,-90,0,0.9,1.4],["{{item}}","minecraft:item",9.5,64.2,9.5,0,0,0.25,0.25,0,"minecraft:bone"]],"f":[[5,64,3,"minecraft:flowing_water",0.6666667,6,false,1,0,0]]}""",
    // Sample 2: the item is picked up, the pig walks into the selection, the far cell dries.
    $$"""{"t":1010,"g":["{{item}}"],"e":[["{{cow}}","minecraft:cow",6.5,64,5.5,-90,0,0.9,1.4],["{{wanderer}}","minecraft:pig",19.5,64,5.5,90,0,0.9,0.9]],"fg":[[5,64,3]]}""",
    // Sample 3: nothing changes. Then a cut-off line, as when the recorder is stopped mid-write.
    """{"t":1015}""",
    """{"t":1020,"e":[["""
};
var path = Path.Combine(Path.GetTempPath(), $"shadowbox-recording-test-{Environment.ProcessId}.jsonl.gz");
using (var file = File.Create(path))
using (var zip = new GZipStream(file, CompressionLevel.Fastest))
using (var writer = new StreamWriter(zip))
    foreach (var line in lines) writer.WriteLine(line);

var r = LifeRecording.Read(path, selection);
Check(r.Kinds().SequenceEqual([("minecraft:item", "minecraft:bone")]) && r.Sample(1).Single(e => e.Id == "minecraft:item").Kind == "minecraft:bone",
    "what an item entity carries is read");
Check(r.Steps == 4 && r.SampleTicks == 5 && r.StartTick == 1000 && r.Observers == 4, $"header and samples read ({r.Steps} samples)");
Check(r.ActorCount == 4 && r.MoverCount == 3, $"armor stand is fixed; cow, item and pig move or come and go ({r.ActorCount} actors, {r.MoverCount} movers)");
Check(r.Fluids.Count == 2 && r.Fluids.Any(f => f.Block.X == 4 && f.Kind == "minecraft:water" && f.Level == 1 && Math.Abs(f.Height - .7777778) < 1e-6),
    "first liquids keep the server's heights and flowing water counts as water");
Check(r.FluidChangeCount == 2, $"one liquid change per cell and sample ({r.FluidChangeCount} changes)");

string Id(string text) => SavedActors.FromText(text)!;
ObservedEntity? Find(long step, string text) => r.Sample(step).FirstOrDefault(e => e.Uuid == Id(text));
Check(Find(0, wanderer) is null && Find(2, wanderer) is { X: 19.5 }, "an entity outside the selection is left out until it walks in");
Check(Find(0, item) is null && Find(1, item) is not null && Find(2, item) is null, "items appear and disappear with the server");
Check(Find(2, cow) is { X: 6.5, Yaw: -90 } && Find(3, cow) is { X: 6.5 }, "the cow follows the server's positions");
// Steps 0 1 2 3 2 1 0 1 …: on the way back the cow walks backward, facing where it came from.
Check(r.Index(4) == 2 && r.Index(6) == 0 && r.Index(7) == 1, "playback goes there and back");
Check(Find(5, cow) is { X: 6.0, Yaw: 90 }, "walking back, the cow is turned round");
Check(Find(5, stone) is { X: 8.5, Yaw: 90 }, "a fixed entity stays as recorded");

// Liquids: replay the changes forward and back over two cycles; every step must match a fresh replay to that index.
var cells = r.Fluids.ToDictionary(f => (f.Block.X, f.Block.Y, f.Block.Z));
var byIndex = new Dictionary<int, string>();
bool consistent = true;
for (long step = 0; step < 14; step++)
{
    foreach (var (cell, now) in r.FluidsAt(step))
        if (now is null) cells.Remove(cell); else cells[cell] = now;
    string key = string.Join(";", cells.Keys.Order());
    int index = r.Index(step);
    if (byIndex.TryGetValue(index, out var seen) && seen != key) consistent = false;
    byIndex[index] = key;
}
Check(consistent && byIndex[0] == "(3, 64, 3);(4, 64, 3)" && byIndex[2] == "(3, 64, 3);(4, 64, 3)", "liquids replay the same at every index, both ways");
Check(LifeRecording.Mismatch(path, new AreaSelection("overworld", [new(0, 0), new(40, 0), new(40, 40), new(0, 40)], false, 60, 80)) is not null,
    "a recording that does not cover the selection is refused");
Check(LifeRecording.Mismatch(path, selection with { Dimension = "nether" }) is not null, "a recording of another dimension is refused");
bool refused = false;
try
{
    File.WriteAllText(path, "{\"format\":\"something-else\"}\n");
    LifeRecording.Read(path, selection);
}
catch (InvalidDataException) { refused = true; }
Check(refused, "a file of another kind is refused");
File.Delete(path);

if (args.Length > 1)
{
    var b = args[1].Split(',').Select(int.Parse).ToArray();
    var area = new AreaSelection("overworld", [new(b[0], b[1]), new(b[2], b[1]), new(b[2], b[3]), new(b[0], b[3])], false, b[4], b[5]);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var real = LifeRecording.Read(args[0], area);
    Console.WriteLine($"{Path.GetFileName(args[0])}: {real.Steps} samples ({real.Seconds:0} s), {real.ActorCount} entities, {real.MoverCount} moving, " +
        $"{real.Fluids.Count} liquid cells, {real.FluidChangeCount} liquid changes, {real.Observers} observers, " +
        $"tracks {real.TrackBytes / 1024} KiB, read in {watch.Elapsed.TotalSeconds:0.0} s");
    Check(real.Steps > 1, "real recording has samples");
}
Console.WriteLine(failed == 0 ? "All recording tests passed." : $"{failed} recording test(s) failed.");
return failed == 0 ? 0 : 1;
