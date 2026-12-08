using System.IO.Compression;
using System.Text.Json;

namespace Shadowbox.Core;

public sealed record MachineEntity(string Id, string Uuid, double X, double Y, double Z, string? Item, int Fuse);

/// <summary>A block carried by a piston (the game's <c>moving_piston</c> block entity) at the end of a tick.</summary>
/// <param name="State">The block being moved, or the piston head / base when <paramref name="Source"/> is set.</param>
/// <param name="Facing">Direction the piston faces; blocks move along it when extending, against it when retracting.</param>
/// <param name="Progress">0, 0.5 or 1: how far the move had got when the tick ended.</param>
public sealed record MovingBlock(int X, int Y, int Z, string State, string Facing, float Progress, bool Extending, bool Source);

public sealed record MachineChange(int X, int Y, int Z, string State);

public sealed record MachineFrame(long Tick, IReadOnlyList<MachineChange> Changes, IReadOnlyList<MachineEntity> Entities,
    IReadOnlyList<MovingBlock> Moving, string? Note);

/// <summary>
/// A machine recorded tick by tick from the real game (tools/Shadowbox.MachineRecorder): frame 0 holds every block of
/// the box, later frames only what changed. The recording is one take — idle, switched on, running, switched off,
/// coming to rest — and is cut here into the parts an on/off switch needs: a start, a loop and a stop.
/// </summary>
public sealed class MachineRecording
{
    public const string Air = "minecraft:air";

    public IReadOnlyList<MachineFrame> Frames { get; }
    public (int X, int Y, int Z) Min { get; }
    public (int X, int Y, int Z) Max { get; }
    /// <summary>Frame on which the machine was switched on / off, or -1 when the recording does not say.</summary>
    public int OnFrame { get; }
    public int OffFrame { get; }
    /// <summary>Ticks after which the running machine repeats itself.</summary>
    public int Period { get; }
    /// <summary>First frame of the part repeated while the machine runs; the loop ends just before <see cref="OffFrame"/>.</summary>
    public int LoopStart { get; }
    /// <summary>How closely the machine repeats after one period: 1 = every block change recurs, 0 = none.</summary>
    public double Regularity { get; }
    /// <summary>True when the recording has an on and an off mark, so it can be switched rather than only played through.</summary>
    public bool Switchable => OnFrame > 0 && OffFrame > OnFrame;

    private readonly Dictionary<(int, int, int), string> _initial = new();
    private readonly Dictionary<int, Dictionary<(int, int, int), string>> _snapshots = new();

    public MachineRecording(IReadOnlyList<MachineFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0 || frames[0].Changes.Count == 0) throw new InvalidDataException("機器錄製檔是空的。");
        if (frames.All(f => f.Moving.Count == 0)) frames = InferMoving(frames);
        Frames = frames;
        var first = frames[0].Changes;
        Min = (first.Min(c => c.X), first.Min(c => c.Y), first.Min(c => c.Z));
        Max = (first.Max(c => c.X), first.Max(c => c.Y), first.Max(c => c.Z));
        OnFrame = OffFrame = -1;
        for (int i = 1; i < frames.Count; i++)
        {
            if (frames[i].Note is not { } note) continue;
            if (OnFrame < 0 && (note.StartsWith("on", StringComparison.OrdinalIgnoreCase) || note.StartsWith("開機"))) OnFrame = i;
            else if (OnFrame > 0 && OffFrame < 0 && (note.StartsWith("off", StringComparison.OrdinalIgnoreCase) || note.StartsWith("關機"))) OffFrame = i;
        }

        // Only cells that change after the first frame matter for jumping between parts of the recording.
        var dynamic = new HashSet<(int, int, int)>();
        for (int i = 1; i < frames.Count; i++)
            foreach (var c in frames[i].Changes) dynamic.Add((c.X, c.Y, c.Z));
        foreach (var c in first)
            if (dynamic.Contains((c.X, c.Y, c.Z))) _initial[(c.X, c.Y, c.Z)] = c.State;
        foreach (var cell in dynamic) _initial.TryAdd(cell, Air);

        Period = 1;
        LoopStart = OnFrame;
        if (!Switchable) return;
        (Period, Regularity) = FindPeriod();
        LoopStart = FindLoopStart();
    }

    private static readonly Dictionary<string, (int X, int Y, int Z)> Steps = new()
    {
        ["down"] = (0, -1, 0), ["up"] = (0, 1, 0), ["north"] = (0, 0, -1), ["south"] = (0, 0, 1),
        ["west"] = (-1, 0, 0), ["east"] = (1, 0, 0)
    };

    public static (int X, int Y, int Z) Step(string facing) => Steps.GetValueOrDefault(facing);

    /// <summary>
    /// Works out what each piston was carrying, for recordings made before the recorder wrote it down. A cell that
    /// turns into <c>moving_piston</c> says only which way the piston faces; the rest follows from the blocks
    /// around it one tick earlier: a base that has just extended pushes its head and the row in front of it, a
    /// base that turns into <c>moving_piston</c> itself is pulling back.
    /// </summary>
    private static List<MachineFrame> InferMoving(IReadOnlyList<MachineFrame> frames)
    {
        var state = frames[0].Changes.ToDictionary(c => (c.X, c.Y, c.Z), c => c.State);
        var result = new List<MachineFrame>(frames.Count) { frames[0] };
        var carried = new Dictionary<(int, int, int), MovingBlock>();
        for (int f = 1; f < frames.Count; f++)
        {
            var frame = frames[f];
            var before = new Dictionary<(int, int, int), string>();
            foreach (var c in frame.Changes)
            {
                before[(c.X, c.Y, c.Z)] = state.GetValueOrDefault((c.X, c.Y, c.Z), Air);
                state[(c.X, c.Y, c.Z)] = c.State;
            }
            string Before((int, int, int) cell) => before.TryGetValue(cell, out var old) ? old : state.GetValueOrDefault(cell, Air);

            // Blocks picked up last tick are half way; they land on the next change of their cell.
            foreach (var cell in carried.Keys.ToArray())
                if (before.ContainsKey(cell)) carried.Remove(cell);
                else carried[cell] = carried[cell] with { Progress = 1 };

            var started = frame.Changes.Where(c => Name(c.State) == "minecraft:moving_piston").ToList();
            var pending = new List<(MachineChange Cell, string Facing)>();
            foreach (var c in started)
            {
                var cell = (c.X, c.Y, c.Z);
                string facing = Property(c.State, "facing") ?? "north", old = Before(cell);
                var step = Step(facing);
                if (IsPiston(old) && Property(old, "facing") == facing && Property(old, "extended") == "true")
                {
                    carried[cell] = new(c.X, c.Y, c.Z, old.Replace("extended=true", "extended=false"), facing, .5f, false, true);
                    continue;
                }
                // Walk back along the row of moving cells to the base that pushes it.
                var back = cell;
                int distance = 0;
                string? pusher = null;
                while (distance++ < 13)
                {
                    back = (back.Item1 - step.X, back.Item2 - step.Y, back.Item3 - step.Z);
                    var behind = state.GetValueOrDefault(back, Air);
                    if (IsPiston(behind) && Property(behind, "facing") == facing && Property(behind, "extended") == "true") { pusher = behind; break; }
                    if (Name(behind) != "minecraft:moving_piston" || !before.ContainsKey(back)) break;
                }
                if (pusher is null) { pending.Add((c, facing)); continue; }
                string type = Name(pusher) == "minecraft:sticky_piston" ? "sticky" : "normal";
                carried[cell] = distance == 1
                    ? new(c.X, c.Y, c.Z, $"minecraft:piston_head[facing={facing},short=false,type={type}]", facing, .5f, true, true)
                    : new(c.X, c.Y, c.Z, Before((c.X - step.X, c.Y - step.Y, c.Z - step.Z)), facing, .5f, true, false);
            }
            // Whatever is left moves with a piston found above: pulled by a sticky piston, or stuck to slime.
            foreach (var (c, facing) in pending)
            {
                var step = Step(facing);
                bool extending = carried.Values.FirstOrDefault(m => m.Facing == facing && m.Progress < 1 && !m.Source) is { } peer
                    ? peer.Extending
                    : !carried.Values.Any(m => m.Facing == facing && m.Progress < 1 && m.Source && !m.Extending);
                var from = extending ? (c.X - step.X, c.Y - step.Y, c.Z - step.Z) : (c.X + step.X, c.Y + step.Y, c.Z + step.Z);
                carried[(c.X, c.Y, c.Z)] = new(c.X, c.Y, c.Z, Before(from), facing, .5f, extending, false);
            }
            result.Add(carried.Count == 0 ? frame : frame with { Moving = carried.Values.Where(m => Name(m.State) != Air).ToList() });
        }
        return result;

        static bool IsPiston(string state) => Name(state) is "minecraft:piston" or "minecraft:sticky_piston";
    }

    public static string Name(string state)
    {
        int open = state.IndexOf('[');
        return open < 0 ? state : state[..open];
    }

    public static string? Property(string state, string key)
    {
        int open = state.IndexOf('[');
        if (open < 0) return null;
        foreach (var pair in state[(open + 1)..^1].Split(','))
            if (pair.StartsWith(key + "=", StringComparison.Ordinal)) return pair[(key.Length + 1)..];
        return null;
    }

    public static MachineRecording Read(string path)
    {
        using var file = File.OpenRead(path);
        using Stream stream = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new GZipStream(file, CompressionMode.Decompress) : file;
        using var reader = new StreamReader(stream);
        var frames = new List<MachineFrame>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("changes", out var changed) || !root.TryGetProperty("entities", out var listed))
                throw new InvalidDataException("這不是 Shadowbox 機器錄製檔（缺少 changes／entities）。");
            var changes = changed.EnumerateArray().Select(c =>
                new MachineChange(c[0].GetInt32(), c[1].GetInt32(), c[2].GetInt32(), c[3].GetString()!)).ToList();
            var entities = listed.EnumerateArray().Select(e => new MachineEntity(
                e.GetProperty("id").GetString()!, e.GetProperty("uuid").GetString() ?? "",
                e.GetProperty("x").GetDouble(), e.GetProperty("y").GetDouble(), e.GetProperty("z").GetDouble(),
                e.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null,
                e.TryGetProperty("fuse", out var fuse) && fuse.ValueKind == JsonValueKind.Number ? fuse.GetInt32() : 80)).ToList();
            var moving = root.TryGetProperty("moving", out var moved)
                ? moved.EnumerateArray().Select(m => new MovingBlock(m[0].GetInt32(), m[1].GetInt32(), m[2].GetInt32(),
                    m[3].GetString()!, m[4].GetString()!, m[5].GetSingle(), m[6].GetBoolean(), m[7].GetBoolean())).ToList()
                : [];
            frames.Add(new(root.GetProperty("tick").GetInt64(), changes, entities, moving,
                root.TryGetProperty("note", out var note) ? note.GetString() : null));
        }
        return new MachineRecording(frames);
    }

    /// <summary>States, after <paramref name="frame"/>, of every cell that changes at some point in the recording.</summary>
    public IReadOnlyDictionary<(int X, int Y, int Z), string> StateAt(int frame)
    {
        if (_snapshots.TryGetValue(frame, out var cached)) return cached;
        var state = new Dictionary<(int, int, int), string>(_initial);
        for (int i = 1; i <= frame; i++)
            foreach (var c in Frames[i].Changes) state[(c.X, c.Y, c.Z)] = c.State;
        return _snapshots[frame] = state;
    }

    /// <summary>
    /// The shortest number of ticks after which the running machine's block changes recur. A machine with random
    /// parts (TNT that lands a little differently each time) still has a regular core: its clock and pistons.
    /// </summary>
    private (int Period, double Score) FindPeriod()
    {
        int from = OnFrame + (OffFrame - OnFrame) / 3, length = OffFrame - from;
        var events = new HashSet<(int, int, int, int, string)>();
        int total = 0;
        for (int f = from; f < OffFrame; f++)
            foreach (var c in Frames[f].Changes) { events.Add((f, c.X, c.Y, c.Z, c.State)); total++; }
        if (total == 0) return (1, 0);
        var scores = new double[length / 2 + 1];
        double best = 0;
        for (int p = 1; p < scores.Length; p++)
        {
            int compared = 0, matched = 0;
            foreach (var (f, x, y, z, state) in events)
            {
                if (f + p >= OffFrame) continue;
                compared++;
                if (events.Contains((f + p, x, y, z, state))) matched++;
            }
            scores[p] = compared == 0 ? 0 : (double)matched / compared;
            best = Math.Max(best, scores[p]);
        }
        if (best < .2) return (1, best);
        for (int p = 1; p < scores.Length; p++)
            if (scores[p] >= best * .95) return (p, scores[p]);
        return (1, best);
    }

    /// <summary>
    /// The earliest frame, a whole number of periods before the off switch, at which the machine already looks the
    /// way it does when it is switched off. Everything before it is the start-up, played once.
    /// </summary>
    private int FindLoopStart()
    {
        var end = StateAt(OffFrame - 1);
        var endCounts = Counts(Frames[OffFrame - 1]);
        var candidates = new List<(int Frame, int Cost)>();
        for (int f = OffFrame - Period; f > OnFrame; f -= Period)
        {
            var state = StateAt(f - 1);
            int cost = state.Count(p => end[p.Key] != p.Value);
            var counts = Counts(Frames[f - 1]);
            foreach (var id in counts.Keys.Union(endCounts.Keys))
                cost += 3 * Math.Abs(counts.GetValueOrDefault(id) - endCounts.GetValueOrDefault(id));
            candidates.Add((f, cost));
        }
        foreach (var f in candidates.Select(c => c.Frame)) _snapshots.Remove(f - 1);
        if (candidates.Count == 0) return OffFrame - Math.Min(Period, OffFrame - OnFrame - 1);
        // Costs settle once the machine is in its stride; the later half of the run sets what "settled" means.
        var settled = candidates.Take(Math.Max(1, candidates.Count / 2)).Select(c => c.Cost).Order().ToArray();
        int limit = settled[settled.Length / 2] * 3 / 2 + 2, start = candidates[0].Frame;
        foreach (var (frame, cost) in candidates)
        {
            if (cost > limit) break;
            start = frame;
        }
        return start;

        static Dictionary<string, int> Counts(MachineFrame frame) =>
            frame.Entities.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.Count());
    }
}

public enum MachinePhase { Off, Starting, Running, Stopping }

/// <summary>One tick of playback: the frame now showing and the block changes that lead to it.</summary>
/// <param name="Jumped">True when playback moved to another part of the recording rather than to the next frame.</param>
public sealed record MachineStep(int Frame, IReadOnlyList<MachineChange> Changes, bool Jumped);

/// <summary>
/// Turns a recording into a machine with a switch. Off rests on the first frame; switching on plays the start-up and
/// then repeats the loop; switching off waits until the machine is at the point of its cycle where the recorded
/// switch-off happened (at most one period), then plays the recorded run-down. Nothing here simulates the machine.
/// </summary>
public sealed class MachinePlayback
{
    private readonly MachineRecording _recording;
    private readonly Dictionary<(int, int, int), string> _current;

    public MachinePlayback(MachineRecording recording)
    {
        if (!recording.Switchable) throw new InvalidDataException("錄製檔沒有開機和關機標記，無法切換開關。");
        _recording = recording;
        _current = new(recording.StateAt(0));
    }

    public int Frame { get; private set; }
    public MachinePhase Phase { get; private set; }
    /// <summary>What the switch is set to; the machine follows as soon as its cycle allows.</summary>
    public bool On { get; private set; }
    public void Switch(bool on) => On = on;

    /// <summary>Ticks until a requested switch-off (or a switch-on during the run-down) takes effect; 0 when nothing is pending.</summary>
    public int PendingTicks => Phase switch
    {
        MachinePhase.Starting when !On => _recording.LoopStart - Frame + OffDelay(_recording.LoopStart),
        MachinePhase.Running when !On => OffDelay(Frame),
        MachinePhase.Stopping when On => _recording.Frames.Count - Frame,
        _ => 0
    };

    private int OffDelay(int frame) =>
        ((_recording.OffFrame - 1 - frame) % _recording.Period + _recording.Period) % _recording.Period + 1;

    public MachineStep? Advance()
    {
        switch (Phase)
        {
            case MachinePhase.Off:
                if (!On) return null;
                Phase = MachinePhase.Starting;
                return Jump(_recording.OnFrame);
            case MachinePhase.Starting:
            case MachinePhase.Running:
                if (Frame >= _recording.LoopStart - 1) Phase = MachinePhase.Running;
                if (Phase == MachinePhase.Running && !On && OffDelay(Frame) == 1)
                {
                    Phase = MachinePhase.Stopping;
                    return Frame + 1 == _recording.OffFrame ? Next() : Jump(_recording.OffFrame);
                }
                return Frame + 1 == _recording.OffFrame ? Jump(_recording.LoopStart) : Next();
            default:
                if (Frame + 1 < _recording.Frames.Count) return Next();
                Phase = MachinePhase.Off;
                return Jump(0);
        }
    }

    private MachineStep Next()
    {
        Frame++;
        var changes = _recording.Frames[Frame].Changes;
        foreach (var c in changes) _current[(c.X, c.Y, c.Z)] = c.State;
        return new(Frame, changes, false);
    }

    /// <summary>Moves to another frame, turning whatever differs between the shown blocks and that frame into changes.</summary>
    private MachineStep Jump(int frame)
    {
        var changes = new List<MachineChange>();
        foreach (var (cell, state) in _recording.StateAt(frame))
            if (_current[cell] != state)
            {
                _current[cell] = state;
                changes.Add(new(cell.X, cell.Y, cell.Z, state));
            }
        Frame = frame;
        return new(frame, changes, true);
    }
}
