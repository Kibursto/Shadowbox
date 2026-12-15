using Godot;
using Shadowbox.Core;
namespace Shadowbox.Viewer;

/// <summary>
/// Opens 選區原況 and prints where the memory is at each stage: process RSS, the .NET heap (live and committed),
/// Godot's own allocations and the renderer's buffers and textures.
/// Args: world, client JAR ("-" for the simplified look), selection "minX,minZ,maxX,maxZ[,minY,maxY]",
/// idle seconds, then optional "sim" (play the server recording of the selection while idling, if there is one), "shot" (save stills),
/// "time=ticks" (hold the time of day still there), "style=index" (「光影」 0–5), "fx=spec" (「光影效果」, see
/// ShaderEffects.With) and a machine recording.
/// </summary>
public partial class MemoryProbe : Node
{
    public static string Report(string stage)
    {
        long rss = 0, anon = 0;
        try
        {
            foreach (var line in File.ReadLines("/proc/self/status"))
            {
                if (line.StartsWith("VmRSS:")) rss = long.Parse(line[6..^2].Trim()) / 1024;
                if (line.StartsWith("RssAnon:")) anon = long.Parse(line[8..^2].Trim()) / 1024;
            }
        }
        catch (IOException) { rss = (long)(OS.GetStaticMemoryUsage() >> 20); }
        var info = GC.GetGCMemoryInfo();
        const double mb = 1048576;
        return $"MEM {stage,-22} rss={rss,5} anon={anon,5} | net live={GC.GetTotalMemory(false) / mb,6:0} committed={info.TotalCommittedBytes / mb,6:0} " +
            $"| godot={OS.GetStaticMemoryUsage() / mb,5:0} | buffers={RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.BufferMemUsed) / mb,5:0} " +
            $"textures={RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TextureMemUsed) / mb,4:0} " +
            $"gc0/1/2={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}";
    }

    public override async void _Ready()
    {
        VoxelPreview.LightPreferencesPath = null;   // the 「光影」 choice of a real run is neither read nor changed
        try
        {
            var args = OS.GetCmdlineUserArgs();
            GD.Print(Report("start"));
            var b = args[2].Split(',').Select(int.Parse).ToArray();
            var selection = new AreaSelection("overworld", [new(b[0], b[1]), new(b[2], b[1]), new(b[2], b[3]), new(b[0], b[3])],
                b.Length == 4, b.Length == 4 ? 0 : b[4], b.Length == 4 ? 0 : b[5]);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var contents = await Task.Run(() => SavedWorldContents.Read(args[0], selection));
            GD.Print(Report("world read") + $" seconds={watch.Elapsed.TotalSeconds:0.0} fluids={contents.Fluids.Count} entities={contents.Scene.Entities?.Count}");
            watch.Restart();
            VoxelPreview.AutoPlayLife = args.Contains("sim");   // "sim": load and play the server recording, if there is one
            var preview = new VoxelPreview();
            AddChild(preview);
            string? machine = args.Skip(4).FirstOrDefault(a => a is not ("sim" or "shot" or "away") && !a.StartsWith("look=") &&
                !a.StartsWith("time=") && !a.StartsWith("style=") && !a.StartsWith("fx=") && !a.StartsWith("speed="));
            preview.OpenSavedContents(contents, args[1] == "-" ? null : args[1], null, machine is null ? null : [machine]);
            contents = null!;
            preview.Position = Vector2I.Zero;
            preview.Size = new Vector2I(1280, 800);
            foreach (var a in args.Where(a => a.StartsWith("time="))) preview.SetTime(double.Parse(a[5..]), false);
            foreach (var a in args.Where(a => a.StartsWith("style="))) preview.SetLightStyle(int.Parse(a[6..]));
            foreach (var a in args.Where(a => a.StartsWith("fx="))) preview.SetEffects(preview.DayNight.Effects.With(a[3..]));
            // "speed=60": let time flow at that speed while idling (a day cycle), reported every 10 s with the time of day.
            double speed = args.Where(a => a.StartsWith("speed=")).Select(a => double.Parse(a[6..], System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
            if (speed > 0) preview.SetTime(preview.DayNight.Time, true, speed);
            GD.Print($"STYLE {preview.DayNight.Style.Name} effects={preview.DayNight.ActiveEffects} shadows={preview.DayNight.CastsShadows}");
            GD.Print(Report("scene built") + $" seconds={watch.Elapsed.TotalSeconds:0.0} faces={preview.FaceCount}");
            for (int i = 0; i < 30; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GD.Print(Report("30 frames"));
            if (machine is not null) preview.SwitchMachine(0, true);
            double seconds = double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture), step = speed > 0 ? 10 : Math.Max(5, seconds / 6);
            double start = preview.DayNight.DayTime;
            // Wall-clock time: under software rendering frames are slow and scene timers fall behind.
            watch.Restart();
            int frames = 0;
            for (double t = step; t <= seconds + .01; t += step)
            {
                while (watch.Elapsed.TotalSeconds < t) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); frames++; }
                GD.Print($"frames={frames} " + Report($"idle {t:0}s") + $" rebuilds={preview.VisualRebuilds} ms={preview.VisualRebuildMilliseconds:0} state={preview.LifeState}" +
                    (speed > 0 ? $" day={(preview.DayNight.DayTime - start) / DayCycle.DayLength:0.00} clock={DayCycle.Clock(preview.DayNight.Time)} shadows={preview.DayNight.CastsShadows}" : ""));
            }
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            for (int i = 0; i < 3; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GD.Print(Report("after forced GC"));
            if (args.Contains("sim")) GD.Print($"LIFE movers={preview.LifeMovers} movingVillagers={preview.MovingVillagers}");
            if (args.Contains("away"))
            {
                // Look far outside the selection: playback should pause at once and the recording go after 10 s.
                preview.View(new Vector3(-2000, 400, -2000), 0, .3f, 4);
                var away = System.Diagnostics.Stopwatch.StartNew();
                string first = "";
                GD.Print($"AWAY from state={preview.LifeState}");
                while (away.Elapsed.TotalSeconds < 16)
                {
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    if (first == "" && preview.LifeState == "paused") { first = "paused"; GD.Print($"AWAY paused after {away.Elapsed.TotalSeconds:0.0}s"); }
                }
                VoxelPreview.TrimMemory();
                GD.Print(Report("looked away 16s") + $" state={preview.LifeState}");
                preview.View(new Vector3(244, 70, 70), .7f, .5f, 40);
                away.Restart();
                while (away.Elapsed.TotalSeconds < 12 && preview.LifeState != "playing") await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                GD.Print(Report("looked back") + $" state={preview.LifeState} after {away.Elapsed.TotalSeconds:0.0}s");
                for (int i = 0; i < 10; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                GD.Print(Report("playing again") + $" state={preview.LifeState}");
            }
            preview.Memory.Refresh();
            GD.Print("METER " + preview.Memory.Text + "\n" + preview.Memory.TooltipText);
            if (args.Contains("shot"))
            {
                preview.GetTexture().GetImage().SavePng(Path.Combine(Path.GetTempPath(), "shadowbox-probe.png"));
                preview.View(new Vector3(150, 75, 110), .7f, .5f, 60);
                for (int i = 0; i < 4; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                preview.GetTexture().GetImage().SavePng(Path.Combine(Path.GetTempPath(), "shadowbox-probe-near.png"));
            }
            // "look=x,y,z,yaw,pitch,distance,name": a still of that spot (selection-relative x/z) as /tmp/shadowbox-<name>.png.
            foreach (var look in args.Where(a => a.StartsWith("look=")))
            {
                var v = look[5..].Split(',');
                float F(int i) => float.Parse(v[i], System.Globalization.CultureInfo.InvariantCulture);
                preview.View(new Vector3(F(0), F(1), F(2)), F(3), F(4), F(5));
                for (int i = 0; i < 6; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                preview.GetTexture().GetImage().SavePng(Path.Combine(Path.GetTempPath(), $"shadowbox-{v[6]}.png"));
            }
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }
}
