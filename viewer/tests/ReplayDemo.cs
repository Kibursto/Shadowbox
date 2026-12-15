using Godot;
using Shadowbox.Core;
namespace Shadowbox.Viewer;

/// <summary>
/// Opens 選區原況 with a machine recording and runs a fixed script of switch and weather changes, for screen
/// recordings and stills. Args: world, client JAR, recording (.jsonl / .jsonl.gz),
/// selection "minX,minZ,maxX,maxZ,minY,maxY", output folder for stills ("-" for none),
/// then steps "seconds=action[,action…]" run in order. Actions: on, off, clear, rain, thunder, snow, strike,
/// far, near, top, east (camera), shot:name (save a still), and "-" for nothing.
/// </summary>
public partial class ReplayDemo : Node
{
    public override async void _Ready()
    {
        VoxelPreview.LightPreferencesPath = null;   // the 「光影」 choice of a real run is neither read nor changed
        try
        {
            var args = OS.GetCmdlineUserArgs();
            var d = args[3].Split(',').Select(int.Parse).ToArray();
            var selection = new AreaSelection("overworld", [new(d[0], d[1]), new(d[2], d[1]), new(d[2], d[3]), new(d[0], d[3])], false, d[4], d[5]);
            var contents = SavedWorldContents.Read(args[0], selection);
            var preview = new VoxelPreview();
            AddChild(preview);
            preview.OpenSavedContents(contents, args[1], null, [args[2]]);
            preview.Position = Vector2I.Zero;
            preview.Size = new Vector2I(1280, 800);
            var machine = preview.Machines[0];
            var recording = machine.Recording;
            GD.Print($"MACHINE frames={recording.Frames.Count} on={recording.OnFrame} off={recording.OffFrame} period={recording.Period} " +
                $"loop={recording.LoopStart}..{recording.OffFrame - 1} box={MachineReplay.Box(recording)}");
            float yaw = -.5f, turn = .0025f;
            (float Pitch, float Distance, float Lift) camera = (.3f, machine.Radius * 2.4f, 0);
            foreach (var step in args.Skip(5))
            {
                var parts = step.Split('=', 2);
                foreach (var action in parts[1].Split(','))
                    switch (action)
                    {
                        case "on": preview.SwitchMachine(0, true); break;
                        case "off": preview.SwitchMachine(0, false); break;
                        case "clear": preview.SetWeather(WeatherKind.Clear); break;
                        case "rain": preview.SetWeather(WeatherKind.Rain); break;
                        case "thunder": preview.SetWeather(WeatherKind.Thunder); break;
                        case "snow": preview.SetWeather(WeatherKind.Snow); break;
                        case "strike": preview.Weather.Strike(); break;
                        case "far": camera = (.3f, machine.Radius * 2.4f, 0); break;
                        case "near": camera = (.25f, 9, 7); break;
                        case "top": camera = (.9f, 12, 7); break;
                        case "east": yaw = Mathf.Pi / 2; turn = 0; camera = (.12f, 7, 7.5f); break;
                        case "-": break;
                        default:
                            if (action.StartsWith("shot:") && args[4] != "-")
                            {
                                Directory.CreateDirectory(args[4]);
                                var path = Path.Combine(args[4], action[5..] + ".png");
                                preview.GetTexture().GetImage().SavePng(path);
                                GD.Print("SHOT " + path);
                            }
                            break;
                    }
                double until = Time.GetTicksMsec() / 1000.0 + float.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
                int frames = (int)(float.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture) * 30);
                // Count frames, not seconds: under --write-movie the engine runs at a fixed 30 frames per second of video.
                for (int i = 0; i < frames; i++)
                {
                    preview.View(machine.Centre + Vector3.Up * camera.Lift, yaw += turn, camera.Pitch, camera.Distance);
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                }
                GD.Print($"STEP {step}: phase={machine.Phase} frame={machine.Frame} tnt={machine.TntCount} items={machine.ItemCount} " +
                    $"moving={machine.Moving} explosions={machine.Explosions} weather={preview.Weather.Kind} level={preview.Weather.Level:0.00} " +
                    $"lightning={preview.Weather.Lightning} rebuilds={machine.Rebuilds} avgRebuildMs={machine.RebuildMilliseconds / Math.Max(1, machine.Rebuilds):0.0}");
            }
            GD.Print($"DONE memoryMB={OS.GetStaticMemoryUsage() / 1048576}");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }
}
