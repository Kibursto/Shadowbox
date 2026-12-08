// Records a machine tick by tick from a vanilla server running a COPY of the world.
// The server must be frozen (/tick freeze) with RCON enabled; each step advances one tick, saves, and diffs the box.
// Usage: Shadowbox.MachineRecorder <world copy> <minX,minY,minZ,maxX,maxY,maxZ> <output.jsonl> <script>
//   script: semicolon-separated actions, e.g. "wait:40;note:開機;cmd:setblock 1 2 3 lever[powered=true];wait:600"
//   ("note:" labels the next recorded frame. Label the frame the machine is switched on "開機…" and the one it is
//    switched off "關機…": Shadowbox cuts the recording into start, loop and stop at those two frames, so let the
//    machine run for a few minutes in between and wait after switching off until nothing moves any more.)
// Environment: SHADOWBOX_RCON_PORT (25598), SHADOWBOX_RCON_PASSWORD.
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shadowbox.Core;

string[] Facings = ["down", "up", "north", "south", "west", "east"];
var world = args[0];
var b = args[1].Split(',').Select(int.Parse).ToArray();
var selection = new AreaSelection("overworld", [new(b[0], b[2]), new(b[3], b[2]), new(b[3], b[5]), new(b[0], b[5])], false, b[1], b[4]);
using var rcon = new Rcon(int.Parse(Environment.GetEnvironmentVariable("SHADOWBOX_RCON_PORT") ?? "25598"),
    Environment.GetEnvironmentVariable("SHADOWBOX_RCON_PASSWORD") ?? throw new ArgumentException("Set SHADOWBOX_RCON_PASSWORD."));
if (!rcon.Command("tick query").Contains("frozen")) throw new InvalidOperationException("Freeze the server first (/tick freeze).");
using var output = new StreamWriter(args[2]);
var previous = new Dictionary<(int, int, int), string>();
long Time() => long.Parse(rcon.Command("time query gametime").Split(' ')[^1]);
long tick = Time();
int frame = 0;
string? pendingNote = null;
var clock = Stopwatch.StartNew();
Snapshot(true);
foreach (var action in args[3].Split(';'))
{
    var (kind, value) = (action[..action.IndexOf(':')], action[(action.IndexOf(':') + 1)..]);
    if (kind == "cmd") { Console.WriteLine($"[{frame}] {value} → {rcon.Command(value)}"); continue; }
    if (kind == "note") { pendingNote = value; continue; }
    for (int i = 0; i < int.Parse(value); i++)
    {
        rcon.Command("tick step 1");
        var deadline = Stopwatch.StartNew();
        while (Time() <= tick)
        {
            if (deadline.ElapsedMilliseconds > 10000) throw new TimeoutException("Server did not advance.");
            Thread.Sleep(2);
        }
        tick = Time();
        Snapshot(false);
    }
}
Console.WriteLine($"recorded {frame} frames in {clock.Elapsed.TotalSeconds:0.0}s");

void Snapshot(bool full)
{
    rcon.Command("save-all flush");
    var scene = VoxelScene.Read(world, selection);
    var now = scene.Blocks.ToDictionary(v => (v.X, v.Y, v.Z), State);
    var changes = new JsonArray();
    foreach (var (p, s) in now)
        if (full || previous.GetValueOrDefault(p) != s) changes.Add(new JsonArray(p.Item1, p.Item2, p.Item3, s));
    foreach (var p in previous.Keys.Where(p => !now.ContainsKey(p)))
        changes.Add(new JsonArray(p.Item1, p.Item2, p.Item3, "minecraft:air"));
    previous = now;
    var entities = new JsonArray();
    foreach (var e in scene.Entities ?? [])
    {
        var item = e.Data["Item"]?["id"]?.GetValue<string>();
        var state = e.Data["BlockState"]?["Name"]?.GetValue<string>();
        entities.Add(new JsonObject
        {
            ["id"] = e.Id, ["uuid"] = e.Data["UUID"]?.ToJsonString(), ["x"] = Math.Round(e.X, 3), ["y"] = Math.Round(e.Y, 3),
            ["z"] = Math.Round(e.Z, 3), ["item"] = item ?? state, ["fuse"] = e.Data["fuse"]?.GetValue<short>(),
        });
    }
    // Blocks in a piston's grip are block entities, not block states: without them a push shows as two blank ticks.
    var moving = new JsonArray();
    foreach (var e in scene.BlockEntities ?? [])
    {
        if (e.Id != "minecraft:piston" || e.Data["blockState"] is not JsonObject moved) continue;
        var name = moved["Name"]?.GetValue<string>() ?? "minecraft:air";
        if (moved["Properties"] is JsonObject properties && properties.Count > 0)
            name += "[" + string.Join(",", properties.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)) + "]";
        moving.Add(new JsonArray((int)e.X, (int)e.Y, (int)e.Z, name,
            Facings[Math.Clamp(e.Data["facing"]?.GetValue<int>() ?? 0, 0, 5)], e.Data["progress"]?.GetValue<float>() ?? 0,
            (e.Data["extending"]?.GetValue<sbyte>() ?? 0) != 0, (e.Data["source"]?.GetValue<sbyte>() ?? 0) != 0));
    }
    var line = new JsonObject { ["frame"] = frame++, ["tick"] = tick, ["changes"] = changes, ["entities"] = entities };
    if (moving.Count > 0) line["moving"] = moving;
    if (pendingNote is not null) { line["note"] = pendingNote; pendingNote = null; }
    output.WriteLine(line.ToJsonString());
    if (!full) Console.WriteLine($"tick {tick}: {changes.Count} block changes, {entities.Count} entities" +
        (entities.Count > 0 ? " (" + string.Join(", ", entities.GroupBy(e => e!["id"]!.GetValue<string>()).Select(g => $"{g.Key.Replace("minecraft:", "")} {g.Count()}")) + ")" : ""));
}

static string State(Voxel v) => v.Properties is { Count: > 0 } p
    ? v.Id + "[" + string.Join(",", p.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value)) + "]" : v.Id;

sealed class Rcon : IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private int _id;
    public Rcon(int port, string password)
    {
        _client = new TcpClient("127.0.0.1", port);
        _stream = _client.GetStream();
        if (Send(3, password).Id == -1) throw new UnauthorizedAccessException("RCON password rejected.");
    }
    public string Command(string text) => Send(2, text).Body;
    private (int Id, string Body) Send(int kind, string body)
    {
        var payload = Encoding.UTF8.GetBytes(body);
        var packet = new byte[14 + payload.Length];
        BitConverter.GetBytes(10 + payload.Length).CopyTo(packet, 0);
        BitConverter.GetBytes(++_id).CopyTo(packet, 4);
        BitConverter.GetBytes(kind).CopyTo(packet, 8);
        payload.CopyTo(packet, 12);
        _stream.Write(packet);
        var header = Read(4);
        var data = Read(BitConverter.ToInt32(header));
        return (BitConverter.ToInt32(data, 0), Encoding.UTF8.GetString(data, 8, data.Length - 10));
    }
    private byte[] Read(int count)
    {
        var buffer = new byte[count];
        _stream.ReadExactly(buffer);
        return buffer;
    }
    public void Dispose() => _client.Dispose();
}
