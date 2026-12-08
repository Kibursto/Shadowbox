using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Shadowbox.Core;

/// <summary>
/// The mobs of a selection walking about, recorded once and then only played back: the viewer holds no simulation,
/// no path-finding and no liquid model while it runs, just each moving mob's position four times a second.
/// A recording is made by running <see cref="LocalSimulation"/> over the whole selection as fast as it will go
/// (<see cref="Bake"/>) and can equally be filled from positions logged by the real game. It plays forward and
/// then backward, with the mobs turned round, so it never jumps and never ends.
/// </summary>
public sealed class LifeRecording
{
    public const double StepSeconds = .25;
    private const string Magic = "SBXLIFE1";

    private readonly ObservedEntity[] _actors;
    private readonly int[] _movers;        // indices into _actors
    private readonly float[][] _tracks;    // per mover: x, y, z, yaw for every step

    public int Steps { get; }
    public int ActorCount => _actors.Length;
    public int MoverCount => _movers.Length;
    public double Seconds => Steps * StepSeconds;
    /// <summary>Bytes held in memory for the tracks.</summary>
    public long TrackBytes => _tracks.Sum(t => (long)t.Length * sizeof(float));

    private LifeRecording(ObservedEntity[] actors, int[] movers, float[][] tracks, int steps) =>
        (_actors, _movers, _tracks, Steps) = (actors, movers, tracks, steps);

    /// <summary>Runs the walking rules once over every mob of the selection and keeps where each one went.</summary>
    public static LifeRecording Bake(SavedWorldContents world, int seconds, int seed = 1)
    {
        int steps = Math.Max(2, (int)(seconds / StepSeconds));
        var simulation = new LocalSimulation(world, seed);
        var selection = world.Scene.Report.Selection;
        double x = (selection.MinX + selection.MaxX) / 2d, z = (selection.MinZ + selection.MaxZ) / 2d;
        var first = LocalSimulation.SavedActors(world.Scene.Entities ?? []);
        var all = new float[first.Length][];
        for (int i = 0; i < first.Length; i++) all[i] = new float[steps * 4];
        var moved = new bool[first.Length];
        for (int step = 0; step < steps; step++)
        {
            var now = step == 0 ? first : simulation.Advance(x, z, int.MaxValue / 2).Entities;
            for (int i = 0; i < first.Length; i++)
            {
                var e = now[i];
                all[i][step * 4] = (float)e.X;
                all[i][step * 4 + 1] = (float)e.Y;
                all[i][step * 4 + 2] = (float)e.Z;
                all[i][step * 4 + 3] = e.Yaw;
                if (!moved[i] && (e.X != first[i].X || e.Y != first[i].Y || e.Z != first[i].Z)) moved[i] = true;
            }
        }
        var movers = Enumerable.Range(0, first.Length).Where(i => moved[i]).ToArray();
        return new(first, movers, movers.Select(i => all[i]).ToArray(), steps);
    }

    /// <summary>Every mob at a moment of playback; mobs that never move are the saved ones, untouched.</summary>
    public ObservedEntity[] Sample(long step)
    {
        // 0, 1, … n-1, n-2, … 1, 0, 1, …
        int period = 2 * (Steps - 1), k = (int)(step % period);
        bool back = k >= Steps;
        int index = back ? period - k : k;
        var result = (ObservedEntity[])_actors.Clone();
        for (int m = 0; m < _movers.Length; m++)
        {
            var track = _tracks[m];
            int at = index * 4;
            // Walking the path backward, a mob faces where it came from: the heading of the next step, turned round.
            float yaw = back ? track[Math.Min(index + 1, Steps - 1) * 4 + 3] + 180 : track[at + 3];
            result[_movers[m]] = _actors[_movers[m]] with { X = track[at], Y = track[at + 1], Z = track[at + 2], Yaw = yaw };
        }
        return result;
    }

    /// <summary>Game tick of a playback step, always increasing, for interpolating between samples.</summary>
    public static long Tick(long step) => step * 5;

    /// <summary>Identifies the mobs a recording belongs to: the same saved entities give the same key.</summary>
    public static string Key(SavedWorldContents world)
    {
        var text = new StringBuilder();
        var s = world.Scene.Report.Selection;
        text.Append(s.Dimension).Append(s.MinX).Append(',').Append(s.MinZ).Append(',').Append(s.MaxX).Append(',').Append(s.MaxZ)
            .Append(',').Append(s.Height.Min).Append(',').Append(s.Height.Max);
        foreach (var e in LocalSimulation.SavedActors(world.Scene.Entities ?? []))
            text.Append('|').Append(e.Uuid).Append(e.X.ToString("0.###")).Append(e.Z.ToString("0.###"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..24].ToLowerInvariant();
    }

    public void Write(string path)
    {
        var temporary = path + ".tmp";
        using (var file = File.Create(temporary))
        using (var zip = new GZipStream(file, CompressionLevel.Optimal))
        using (var writer = new BinaryWriter(zip, Encoding.UTF8))
        {
            writer.Write(Magic);
            writer.Write(Steps);
            writer.Write(_actors.Length);
            foreach (var a in _actors)
            {
                writer.Write(a.Id); writer.Write(a.Uuid);
                writer.Write(a.X); writer.Write(a.Y); writer.Write(a.Z);
                writer.Write(a.Yaw); writer.Write(a.Pitch); writer.Write(a.Width); writer.Write(a.Height);
            }
            writer.Write(_movers.Length);
            for (int m = 0; m < _movers.Length; m++)
            {
                writer.Write(_movers[m]);
                foreach (float value in _tracks[m]) writer.Write(value);
            }
        }
        File.Move(temporary, path, true);
    }

    public static LifeRecording Read(string path)
    {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new BinaryReader(zip, Encoding.UTF8);
        try
        {
            if (reader.ReadString() != Magic) throw new InvalidDataException("這不是 Shadowbox 生物錄製檔。");
            int steps = reader.ReadInt32(), count = reader.ReadInt32();
            if (steps < 2 || steps > 200_000 || count < 0 || count > 100_000) throw new InvalidDataException("生物錄製檔的大小不合理。");
            var actors = new ObservedEntity[count];
            for (int i = 0; i < count; i++)
                actors[i] = new(reader.ReadString(), reader.ReadString(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(),
                    reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            int moving = reader.ReadInt32();
            if (moving < 0 || moving > count) throw new InvalidDataException("生物錄製檔的移動生物數量不合理。");
            var movers = new int[moving];
            var tracks = new float[moving][];
            for (int m = 0; m < moving; m++)
            {
                movers[m] = reader.ReadInt32();
                if ((uint)movers[m] >= count) throw new InvalidDataException("生物錄製檔指向不存在的生物。");
                var track = tracks[m] = new float[steps * 4];
                for (int i = 0; i < track.Length; i++) track[i] = reader.ReadSingle();
            }
            return new(actors, movers, tracks, steps);
        }
        catch (EndOfStreamException ex) { throw new InvalidDataException("生物錄製檔不完整。", ex); }
    }
}
