using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shadowbox.Core;

/// <summary>One liquid cell changing between two samples of a recording: what it was and what it became (null = no liquid).</summary>
public readonly record struct FluidChange((int X, int Y, int Z) Cell, SavedFluid? Before, SavedFluid? After);

/// <summary>
/// The mobs and liquids of a selection as a real Minecraft server ran them, recorded by the Shadowbox observer mod
/// (<c>shadowbox-recording.jsonl.gz</c>) and only played back here: Shadowbox itself computes no walking, no
/// path-finding and no flowing. A recording plays forward and then backward, with the mobs turned round, so it
/// never jumps and never ends.
/// </summary>
/// <remarks>
/// File: gzip'd JSON lines. Line 1 is the header
/// <c>{"format":"shadowbox-server-recording","version":1,"dimension","corners","minY","maxY","sampleTicks","startTick",…}</c>;
/// every further line is one sample <c>{"t":tick,"e":[[uuid,id,x,y,z,yaw,pitch,width,height(,headYaw)],…],"g":[uuid,…],
/// "f":[[x,y,z,id,height,amount,source,fx,fy,fz],…],"fg":[[x,y,z],…]}</c> holding what appeared or changed since
/// the previous sample ("e", "f") and what went away ("g", "fg"). The first sample holds everything.
/// </remarks>
public sealed class LifeRecording
{
    public const string FileName = "shadowbox-recording.jsonl.gz";
    public const string Format = "shadowbox-server-recording";

    private readonly ObservedEntity[] _actors;  // every entity seen, as first seen
    private readonly int[] _fixed;              // present in every sample and never moved
    private readonly int[] _movers;             // the rest, with a track each
    private readonly float[][] _tracks;         // per mover: x, y, z, yaw, head yaw per sample; x = NaN while absent
    private const int Stride = 5;
    private readonly FluidChange[][] _fluidSteps; // [i] = changes from sample i-1 to sample i ([0] empty)

    public int SampleTicks { get; }
    public double StepSeconds => SampleTicks / 20d;
    public long StartTick { get; }
    public int Steps { get; }
    public double Seconds => (Steps - 1) * StepSeconds;
    public int ActorCount => _actors.Length;
    public int MoverCount => _movers.Length;
    /// <summary>Liquid cells at the first sample, with the heights and flows the server computed.</summary>
    public IReadOnlyList<SavedFluid> Fluids { get; }
    public int FluidChangeCount => _fluidSteps.Sum(s => s.Length);
    /// <summary>Observer players the recorder placed so that the area ran as if someone were there (0 = none).</summary>
    public int Observers { get; }
    /// <summary>
    /// Boxes (min x, y, z, max x, y, z) round everything that moves: each moving entity's whole path, plus one box
    /// round all changing liquid cells. Small enough to keep when the recording itself is let go.
    /// </summary>
    public float[][] MovingBounds()
    {
        var boxes = new List<float[]>();
        foreach (var t in _tracks)
        {
            float[] b = [float.MaxValue, float.MaxValue, float.MaxValue, float.MinValue, float.MinValue, float.MinValue];
            for (int at = 0; at < t.Length; at += Stride)
            {
                if (float.IsNaN(t[at])) continue;
                for (int k = 0; k < 3; k++) { b[k] = Math.Min(b[k], t[at + k]); b[k + 3] = Math.Max(b[k + 3], t[at + k] + (k == 1 ? 2 : 0)); }
            }
            if (b[0] <= b[3]) boxes.Add(b);
        }
        var cells = _fluidSteps.SelectMany(step => step).Select(c => c.Cell).ToList();
        if (cells.Count > 0)
            boxes.Add([cells.Min(c => c.X), cells.Min(c => c.Y), cells.Min(c => c.Z), cells.Max(c => c.X) + 1, cells.Max(c => c.Y) + 1, cells.Max(c => c.Z) + 1]);
        return boxes.ToArray();
    }

    /// <summary>Bytes held in memory for the tracks.</summary>
    public long TrackBytes => _tracks.Sum(t => (long)t.Length * sizeof(float));

    private LifeRecording(ObservedEntity[] actors, int[] @fixed, int[] movers, float[][] tracks, FluidChange[][] fluidSteps,
        IReadOnlyList<SavedFluid> fluids, int sampleTicks, long startTick, int observers)
    {
        (_actors, _fixed, _movers, _tracks, _fluidSteps, Fluids) = (actors, @fixed, movers, tracks, fluidSteps, fluids);
        (SampleTicks, StartTick, Observers, Steps) = (sampleTicks, startTick, observers, fluidSteps.Length);
    }

    /// <summary>Which sample a playback step shows: 0, 1, … n-1, n-2, … 1, 0, 1, …</summary>
    public int Index(long step)
    {
        int period = 2 * (Steps - 1), k = (int)(step % period);
        return k >= Steps ? period - k : k;
    }

    private bool Backward(long step) => step % (2 * (Steps - 1)) >= Steps;

    /// <summary>Each (entity type, kind) pair in the recording: the items, blocks and orb values its entities carry.</summary>
    public IEnumerable<(string Id, string Kind)> Kinds() =>
        _actors.Where(a => a.Kind is not null).Select(a => (a.Id, a.Kind!)).Distinct();

    /// <summary>Every entity present at a playback step.</summary>
    public ObservedEntity[] Sample(long step)
    {
        int index = Index(step);
        bool back = Backward(step);
        var result = new List<ObservedEntity>(_fixed.Length + _movers.Length);
        foreach (int i in _fixed) result.Add(_actors[i]);
        for (int m = 0; m < _movers.Length; m++)
        {
            var track = _tracks[m];
            int at = index * Stride;
            if (float.IsNaN(track[at])) continue;
            // Walking the path backward, a mob faces where it came from: the heading of the next sample, turned round.
            int next = Math.Min(index + 1, Steps - 1) * Stride;
            bool turn = back && !float.IsNaN(track[next]);
            float yaw = turn ? track[next + 3] + 180 : track[at + 3];
            float head = turn ? track[next + 4] + 180 : track[at + 4];
            result.Add(_actors[_movers[m]] with { X = track[at], Y = track[at + 1], Z = track[at + 2], Yaw = yaw, HeadYaw = head });
        }
        return result.ToArray();
    }

    /// <summary>Liquid changes on the way from playback step <paramref name="step"/> - 1 to <paramref name="step"/>,
    /// as (cell, liquid now or null).</summary>
    public IEnumerable<((int X, int Y, int Z) Cell, SavedFluid? Now)> FluidsAt(long step)
    {
        if (step <= 0) yield break;
        int from = Index(step - 1), to = Index(step);
        if (to == from + 1)
            foreach (var c in _fluidSteps[to]) yield return (c.Cell, c.After);
        else if (to == from - 1)
            foreach (var c in _fluidSteps[from]) yield return (c.Cell, c.Before);
    }

    /// <summary>Game tick of a playback step, always increasing, for interpolating between samples.</summary>
    public long Tick(long step) => step * SampleTicks;

    /// <summary>Identifies the saved mobs a selection holds: the same saved entities give the same key.</summary>
    public static string Key(SavedWorldContents world)
    {
        var text = new StringBuilder();
        var s = world.Scene.Report.Selection;
        text.Append(s.Dimension).Append(s.MinX).Append(',').Append(s.MinZ).Append(',').Append(s.MaxX).Append(',').Append(s.MaxZ)
            .Append(',').Append(s.Height.Min).Append(',').Append(s.Height.Max);
        foreach (var e in SavedActors.Of(world.Scene.Entities ?? []))
            text.Append('|').Append(e.Uuid).Append(e.X.ToString("0.###")).Append(e.Z.ToString("0.###"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..24].ToLowerInvariant();
    }

    private static Stream Open(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[2];
        int n = file.Read(head);
        file.Position = 0;
        return n == 2 && head[0] == 0x1f && head[1] == 0x8b ? new GZipStream(file, CompressionMode.Decompress) : file;
    }

    private static string DimensionName(AreaSelection s) => s.Dimension switch
    {
        "overworld" => "minecraft:overworld", "nether" => "minecraft:the_nether", _ => "minecraft:the_end"
    };

    /// <summary>Why a recording does not fit a selection, or null when it does. Reads the first line only.</summary>
    public static string? Mismatch(string path, AreaSelection selection)
    {
        using var reader = new StreamReader(Open(path), Encoding.UTF8);
        return Mismatch(Header(reader.ReadLine()), selection);
    }

    private static JsonObject Header(string? line)
    {
        JsonObject? header = null;
        try { header = line is null ? null : JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { }
        if (header?["format"]?.GetValue<string>() != Format || header["version"]?.GetValue<int>() != 1)
            throw new InvalidDataException("這不是 Shadowbox 伺服器錄製檔（shadowbox-recording.jsonl.gz）。");
        return header;
    }

    private static string? Mismatch(JsonObject header, AreaSelection selection)
    {
        if (header["dimension"]?.GetValue<string>() != DimensionName(selection)) return "錄製檔的維度和選區不同。";
        var corners = header["corners"]?.AsArray().Select(c => (X: c!["x"]!.GetValue<int>(), Z: c["z"]!.GetValue<int>())).ToArray() ?? [];
        if (corners.Length == 0) return "錄製檔沒有範圍。";
        if (corners.Min(c => c.X) > selection.MinX || corners.Max(c => c.X) < selection.MaxX ||
            corners.Min(c => c.Z) > selection.MinZ || corners.Max(c => c.Z) < selection.MaxZ ||
            header["minY"]!.GetValue<int>() > selection.Height.Min || header["maxY"]!.GetValue<int>() < selection.Height.Max)
            return "錄製檔的範圍沒有涵蓋整個選區。";
        return null;
    }

    /// <summary>Reads a server recording, keeping only what lies inside <paramref name="selection"/>.</summary>
    public static LifeRecording Read(string path, AreaSelection selection)
    {
        using var reader = new StreamReader(Open(path), Encoding.UTF8);
        var header = Header(reader.ReadLine());
        if (Mismatch(header, selection) is { } why) throw new InvalidDataException(why);
        int sampleTicks = header["sampleTicks"]?.GetValue<int>() ?? 0;
        if (sampleTicks is < 1 or > 1200) throw new InvalidDataException("錄製檔的取樣間隔不合理。");
        long startTick = header["startTick"]?.GetValue<long>() ?? 0;
        int observers = header["observers"]?.GetValue<int>() ?? 0;
        int minY = selection.Height.Min, maxY = selection.Height.Max;
        bool Inside(double x, double y, double z) =>
            y >= minY && y < maxY + 1 && selection.Contains((int)Math.Floor(x), (int)Math.Floor(z));

        var index = new Dictionary<string, int>();       // actor id → index in actors
        var actors = new List<ObservedEntity>();
        var tracks = new List<List<float>>();             // per actor, x/y/z/yaw per sample
        var current = new Dictionary<string, ObservedEntity>();  // as of the latest sample, by actor id
        var fluids = new Dictionary<(int, int, int), SavedFluid>();
        var firstFluids = new List<SavedFluid>();
        var fluidSteps = new List<FluidChange[]>();
        int samples = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0) continue;
            JsonObject sample;
            try { sample = JsonNode.Parse(line) as JsonObject ?? throw new InvalidDataException("錄製檔有一行不是物件。"); }
            catch (JsonException) when (reader.Peek() < 0) { break; }   // the recorder was stopped mid-line
            catch (JsonException ex) { throw new InvalidDataException("錄製檔第 " + (samples + 2) + " 行無法讀取。", ex); }
            if (samples >= 100_000) throw new InvalidDataException("錄製檔的取樣數超過 100,000。");

            foreach (var gone in sample["g"]?.AsArray() ?? [])
                if (SavedActors.FromText(gone!.GetValue<string>()) is { } id) current.Remove(id);
            foreach (var node in sample["e"]?.AsArray() ?? [])
            {
                var e = node!.AsArray();
                string text = e[0]!.GetValue<string>();
                string id = SavedActors.FromText(text) ?? text;
                current[id] = new ObservedEntity(e[1]!.GetValue<string>(), id, e[2]!.GetValue<double>(), e[3]!.GetValue<double>(),
                    e[4]!.GetValue<double>(), e[5]!.GetValue<float>(), e[6]!.GetValue<float>(), e[7]!.GetValue<float>(), e[8]!.GetValue<float>(),
                    e.Count > 9 ? e[9]!.GetValue<float>() : float.NaN, e.Count > 10 ? e[10]!.GetValue<string>() : null);
            }
            foreach (var (id, e) in current)
            {
                if (!Inside(e.X, e.Y, e.Z)) continue;
                if (!index.TryGetValue(id, out int i))
                {
                    index[id] = i = actors.Count;
                    actors.Add(e);
                    var track = new List<float>((samples + 1) * Stride);
                    for (int s = 0; s < samples; s++) track.AddRange([float.NaN, 0, 0, 0, 0]);
                    tracks.Add(track);
                }
                var t = tracks[i];
                t.AddRange([(float)e.X, (float)e.Y, (float)e.Z, e.Yaw, float.IsNaN(e.HeadYaw) ? e.Yaw : e.HeadYaw]);
            }
            foreach (var t in tracks)
                if (t.Count < (samples + 1) * Stride) t.AddRange([float.NaN, 0, 0, 0, 0]);

            var changes = new List<FluidChange>();
            foreach (var node in sample["fg"]?.AsArray() ?? [])
            {
                var c = node!.AsArray();
                var cell = (c[0]!.GetValue<int>(), c[1]!.GetValue<int>(), c[2]!.GetValue<int>());
                if (fluids.Remove(cell, out var before)) changes.Add(new(cell, before, null));
            }
            foreach (var node in sample["f"]?.AsArray() ?? [])
            {
                var f = node!.AsArray();
                int x = f[0]!.GetValue<int>(), y = f[1]!.GetValue<int>(), z = f[2]!.GetValue<int>();
                if (y < minY || y > maxY || !selection.Contains(x, z)) continue;
                string kind = f[3]!.GetValue<string>() switch
                {
                    "minecraft:flowing_water" => "minecraft:water", "minecraft:flowing_lava" => "minecraft:lava", var k => k
                };
                int amount = f[5]!.GetValue<int>();
                bool source = f[6]!.GetValue<bool>();
                var fluid = new SavedFluid(new Voxel(x, y, z, kind), kind, source ? 0 : Math.Clamp(8 - amount, 0, 8),
                    f[7]!.GetValue<double>(), f[8]!.GetValue<double>(), f[9]!.GetValue<double>(), f[4]!.GetValue<double>());
                fluids.TryGetValue((x, y, z), out var old);
                fluids[(x, y, z)] = fluid;
                if (samples > 0) changes.Add(new((x, y, z), old, fluid));
            }
            if (samples == 0) firstFluids.AddRange(fluids.Values);
            fluidSteps.Add(samples == 0 ? [] : Merge(changes));
            samples++;
        }
        if (samples < 2) throw new InvalidDataException("錄製檔少於兩次取樣，可能錄製還沒開始就停止了。");

        // Entities that are there all along and never move need no track.
        var fixedOnes = new List<int>();
        var movers = new List<int>();
        var moverTracks = new List<float[]>();
        for (int i = 0; i < actors.Count; i++)
        {
            var t = tracks[i];
            bool still = true;
            for (int s = 0; s < samples && still; s++)
                for (int k = 0; k < Stride && still; k++) still = !float.IsNaN(t[s * Stride]) && t[s * Stride + k] == t[k];
            if (still) fixedOnes.Add(i);
            else { movers.Add(i); moverTracks.Add(t.ToArray()); }
        }
        return new(actors.ToArray(), fixedOnes.ToArray(), movers.ToArray(), moverTracks.ToArray(), fluidSteps.ToArray(),
            firstFluids, sampleTicks, startTick, observers);
    }

    // A cell that left and came back within one sample is one change from what it was to what it is.
    private static FluidChange[] Merge(List<FluidChange> changes) => changes.GroupBy(c => c.Cell)
        .Select(g => new FluidChange(g.Key, g.First().Before, g.Last().After))
        .Where(c => c.Before != c.After).ToArray();

    /// <summary>Recordings next to the program (a <c>recordings</c> folder) or in the world folder that fit a selection.</summary>
    public static IEnumerable<string> Candidates(string? worldFolder, string programFolder)
    {
        if (worldFolder is not null)
        {
            var beside = Path.Combine(worldFolder, FileName);
            if (File.Exists(beside)) yield return beside;
        }
        var folder = Path.Combine(programFolder, "recordings");
        if (Directory.Exists(folder))
            foreach (var file in Directory.EnumerateFiles(folder, "*.jsonl*").Order(StringComparer.Ordinal)) yield return file;
    }
}
