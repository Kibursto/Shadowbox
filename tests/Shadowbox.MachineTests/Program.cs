// Machine recordings cut into start / loop / stop, and the on/off switch that plays them. No world files needed.
// Optional argument: a real recording (.jsonl or .jsonl.gz) to run the same checks on.
using Shadowbox.Core;

int failed = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
    if (!ok) failed++;
}

// A made-up machine: a clock cell flips every 5 ticks (period 10), and from tick 12 after switching on a "product"
// cell is filled and emptied once per period. Switching off stops the clock; the product cell empties 4 ticks later.
const int idle = 6, run = 80, tail = 9;
var frames = new List<MachineFrame>
{
    new(0, [new(0, 0, 0, "lever[powered=false]"), new(1, 0, 0, "lamp[lit=false]"), new(2, 0, 0, MachineRecording.Air),
        new(3, 0, 0, "minecraft:stone")], [], [], null)
};
for (int f = 1; f < idle + run + tail; f++)
{
    var changes = new List<MachineChange>();
    var entities = new List<MachineEntity>();
    string? note = null;
    int t = f - idle;   // ticks since switching on
    if (t == 0) { changes.Add(new(0, 0, 0, "lever[powered=true]")); note = "開機（測試）"; }
    if (t >= 0 && t < run && t % 5 == 0) changes.Add(new(1, 0, 0, t % 10 == 0 ? "lamp[lit=true]" : "lamp[lit=false]"));
    if (t >= 12 && t < run && t % 10 == 2) changes.Add(new(2, 0, 0, "minecraft:cobblestone"));
    if (t >= 12 && t < run + 4 && t % 10 == 6) changes.Add(new(2, 0, 0, MachineRecording.Air));
    if (t >= 12 && t < run + 4) entities.Add(new("minecraft:item", "a", 2.5, 0, 0.5, "minecraft:cobblestone", 80));
    if (t == run) { changes.Add(new(0, 0, 0, "lever[powered=false]")); note = "關機（測試）"; }
    if (t == run && changes.All(c => c.X != 1)) changes.Add(new(1, 0, 0, "lamp[lit=false]"));
    frames.Add(new(f, changes, entities, [], note));
}
var recording = new MachineRecording(frames);
Check(recording.Switchable && recording.OnFrame == idle && recording.OffFrame == idle + run, "on and off frames come from the notes");
Check(recording.Period == 10, $"period is 10 ticks (found {recording.Period})");
Check((recording.OffFrame - recording.LoopStart) % recording.Period == 0, "loop is a whole number of periods");
Check(recording.LoopStart >= idle + 12 && recording.LoopStart <= idle + 30, $"loop starts once the machine is in its stride (frame {recording.LoopStart})");
Check(recording.Min == (0, 0, 0) && recording.Max == (3, 0, 0), "box covers the first frame");
Exercise(recording, "synthetic");

// Pistons: what each moving cell carries is worked out from the blocks around it. A piston facing south at z=0
// pushes a stone and is pulled back the very tick it arrives (as a one-tick pulse does), so its head never lands.
{
    string Base(bool extended) => $"minecraft:piston[extended={(extended ? "true" : "false")},facing=south]";
    const string moving = "minecraft:moving_piston[facing=south,type=normal]";
    var push = new MachineRecording(new List<MachineFrame>
    {
        new(0, [new(0, 0, 0, Base(false)), new(0, 0, 1, "minecraft:stone"), new(0, 0, 2, MachineRecording.Air)], [], [], null),
        new(1, [new(0, 0, 0, Base(true)), new(0, 0, 1, moving), new(0, 0, 2, moving)], [], [], null),
        new(2, [], [], [], null),
        new(3, [new(0, 0, 0, moving), new(0, 0, 1, MachineRecording.Air), new(0, 0, 2, "minecraft:stone")], [], [], null),
        new(4, [], [], [], null),
        new(5, [new(0, 0, 0, Base(false))], [], [], null),
    });
    var one = push.Frames[1].Moving.OrderBy(m => m.Z).ToArray();
    Check(one.Length == 2 && one[0] is { Z: 1, Source: true, Extending: true } && one[0].State.StartsWith("minecraft:piston_head[facing=south") &&
        one[1] is { Z: 2, State: "minecraft:stone", Source: false, Extending: true, Progress: .5f }, "pushed row: head next to the base, then the stone");
    Check(push.Frames[2].Moving.Count == 2 && push.Frames[2].Moving.All(m => m.Progress == 1), "second tick of a push is the far half");
    Check(push.Frames[3].Moving is [{ Z: 0, Source: true, Extending: false } pull] && pull.State == Base(false), "base that turns into a moving block is pulling back");
    Check(push.Frames[5].Moving.Count == 0, "nothing moves once the base is back");
}

if (args.Length > 0)
{
    var real = MachineRecording.Read(args[0]);
    Console.WriteLine($"{Path.GetFileName(args[0])}: {real.Frames.Count} frames, on {real.OnFrame}, off {real.OffFrame}, " +
        $"period {real.Period} (regularity {real.Regularity:0.00}), loop {real.LoopStart}..{real.OffFrame - 1}, " +
        $"moving-block frames {real.Frames.Count(f => f.Moving.Count > 0)}");
    Check(real.Switchable, "real recording can be switched");
    Check(real.Period > 1, "real recording has a period");
    var movers = real.Frames.SelectMany(f => f.Moving).ToList();
    Console.WriteLine("moving blocks: " + string.Join(", ", movers.GroupBy(m => MachineRecording.Name(m.State) + (m.Extending ? " →" : " ←"))
        .Select(g => $"{g.Key} ×{g.Count()}")));
    int cells = real.Frames.Skip(1).Sum(f => f.Changes.Count(c => MachineRecording.Name(c.State) == "minecraft:moving_piston"));
    Check(movers.Count == cells * 2, $"every moving_piston cell is explained for both of its ticks ({movers.Count} of {cells * 2})");
    Exercise(real, "real");
}
Console.WriteLine(failed == 0 ? "All machine tests passed." : $"{failed} machine test(s) failed.");
return failed == 0 ? 0 : 1;

// Drives the switch through every transition and checks that the blocks shown always equal what the recording
// holds for the frame being shown: jumps between parts of the recording must not leave stray blocks behind.
void Exercise(MachineRecording recording, string name)
{
    var playback = new MachinePlayback(recording);
    var shown = new Dictionary<(int, int, int), string>(recording.StateAt(0));
    bool consistent = true;
    MachineStep? Tick()
    {
        var step = playback.Advance();
        if (step is null) return null;
        foreach (var c in step.Changes) shown[(c.X, c.Y, c.Z)] = c.State;
        var expected = recording.StateAt(step.Frame);
        if (expected.Any(p => shown[p.Key] != p.Value)) consistent = false;
        return step;
    }

    Check(Tick() is null && playback.Phase == MachinePhase.Off, $"{name}: stays off until switched on");
    playback.Switch(true);
    var first = Tick();
    Check(first?.Frame == recording.OnFrame && playback.Phase == MachinePhase.Starting, $"{name}: switching on starts at the on frame");

    // Run through three loops; the frame must stay inside the loop and wrap back to its start.
    int loop = recording.OffFrame - recording.LoopStart, wraps = 0, highest = 0;
    for (int i = 0; i < recording.LoopStart - recording.OnFrame + loop * 3; i++)
    {
        var step = Tick()!;
        highest = Math.Max(highest, step.Frame);
        if (step.Jumped) { wraps++; if (step.Frame != recording.LoopStart) consistent = false; }
    }
    Check(wraps == 3 && highest == recording.OffFrame - 1 && playback.Phase == MachinePhase.Running, $"{name}: running repeats the loop ({wraps} wraps)");

    // Switch off mid-cycle: the off frame must follow within one period, at the right point of the cycle.
    for (int i = 0; i < recording.Period / 2 + 1; i++) Tick();
    playback.Switch(false);
    int pending = playback.PendingTicks, waited = 0;
    MachineStep? stop = null;
    while (waited <= recording.Period && playback.Phase == MachinePhase.Running) { stop = Tick(); waited++; }
    Check(playback.Phase == MachinePhase.Stopping && stop!.Frame == recording.OffFrame && waited <= recording.Period && waited == pending,
        $"{name}: switching off reaches the off frame within one period (waited {waited}, announced {pending})");

    // Switch back on during the run-down: it finishes first, then starts again.
    playback.Switch(true);
    int ticks = 0;
    while (playback.Phase == MachinePhase.Stopping && ticks++ < recording.Frames.Count) Tick();
    Check(playback.Phase == MachinePhase.Off && playback.Frame == 0, $"{name}: run-down ends on the first frame");
    Check(Tick()?.Frame == recording.OnFrame, $"{name}: a switch-on asked for during the run-down starts afterwards");

    // Switch off during start-up: waits for the loop, then stops.
    playback.Switch(false);
    ticks = 0;
    while (playback.Phase != MachinePhase.Off && ticks++ < recording.Frames.Count * 2) Tick();
    Check(playback.Phase == MachinePhase.Off && ticks <= recording.LoopStart - recording.OnFrame + recording.Period + recording.Frames.Count - recording.OffFrame + 2,
        $"{name}: switching off during start-up stops after the start-up ({ticks} ticks)");
    Check(consistent, $"{name}: blocks shown always match the frame shown");
    Check(shown.All(p => recording.StateAt(0)[p.Key] == p.Value), $"{name}: machine ends exactly as it began");
}
