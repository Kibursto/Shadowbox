using System.Reflection;
using Godot;
using Shadowbox.Core;
namespace Shadowbox.Viewer;

/// <summary>
/// Renders 選區原況 from fixed cameras into PNGs, for before/after comparisons of rendering changes.
/// Args: world, client JAR, selection "minX,minZ,maxX,maxZ[,minY,maxY]", output folder,
/// then shots "name=x,y,z,yawDeg,pitchDeg,distance" (target in world coordinates). "time:ticks" (6000 = noon),
/// "style:index" (0 原版, 1 柔和, 2 暖色夜晚, 3 不套用光照, 4 高品質, 5 高品質・電影感), "fx:spec" (「光影效果」, see
/// ShaderEffects.With, e.g. fx:none,shadows,high) and "weather:index" (0 clear, 1 rain, 2 thunder, 3 snow)
/// apply to the shots after them; "wait:seconds" lets real time pass; "toolbar:0" folds the toolbar, "toolbar:1" opens it, "size:WxH" resizes the window; time stands still unless "flow" is given.
/// </summary>
public partial class Snapshot : Node
{
    public override async void _Ready()
    {
        VoxelPreview.LightPreferencesPath = null;   // the 「光影」 choice of a real run is neither read nor changed
        try
        {
            var args = OS.GetCmdlineUserArgs();
            var b = args[2].Split(',').Select(int.Parse).ToArray();
            var selection = new AreaSelection("overworld", [new(b[0], b[1]), new(b[2], b[1]), new(b[2], b[3]), new(b[0], b[3])],
                b.Length == 4, b.Length == 4 ? 0 : b[4], b.Length == 4 ? 0 : b[5]);
            var contents = SavedWorldContents.Read(args[0], selection);
            VoxelPreview.AutoPlayLife = false;   // stills and checks need the mobs where the save left them
            // "prefs:<file>": open with a remembered 「光影」 choice read from that file (it may be rewritten), as a real run.
            if (args.FirstOrDefault(x => x.StartsWith("prefs:")) is { } prefs) VoxelPreview.LightPreferencesPath = prefs[6..];
            var preview = new VoxelPreview();
            AddChild(preview);
            preview.OpenSavedContents(contents, args[1]);
            preview.Position = Vector2I.Zero;
            preview.Size = new Vector2I(1280, 800);
            preview.SetTime(preview.DayNight.Time, args.Contains("flow"));
            Directory.CreateDirectory(args[3]);
            var view = typeof(VoxelPreview);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            foreach (var shot in args.Skip(4))
            {
                if (shot.StartsWith("prefs:")) continue;
                if (shot.StartsWith("time:")) { preview.SetTime(double.Parse(shot[5..]), args.Contains("flow")); continue; }
                if (shot.StartsWith("style:")) { preview.SetLightStyle(int.Parse(shot[6..])); continue; }
                if (shot.StartsWith("fx:")) { preview.SetEffects(preview.DayNight.Effects.With(shot[3..])); continue; }
                if (shot.StartsWith("wait:"))
                {
                    // Real seconds (waving plants, water ripples move with time).
                    var until = Time.GetTicksMsec() + (ulong)(double.Parse(shot[5..], System.Globalization.CultureInfo.InvariantCulture) * 1000);
                    while (Time.GetTicksMsec() < until) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    continue;
                }
                if (shot.StartsWith("size:"))
                {
                    var wh = shot[5..].Split('x').Select(int.Parse).ToArray();
                    preview.Size = new Vector2I(wh[0], wh[1]);
                    for (int i = 0; i < 3; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    continue;
                }
                // From the round 1 review helper: press a button by its text, shoot the current view (the default
                // camera if nothing moved it), let time flow at a speed, print the memory.
                if (shot.StartsWith("click:"))
                {
                    var text = shot[6..];
                    var all = new List<Node>(); void Walk(Node n) { foreach (var c in n.GetChildren()) { all.Add(c); Walk(c); } } Walk(preview);
                    var button = all.OfType<BaseButton>().FirstOrDefault(x => (x as Button)?.Text == text);
                    if (button is null) GD.Print("NOBUTTON " + text);
                    else if (button.ToggleMode) button.ButtonPressed = !button.ButtonPressed; else button.EmitSignal(BaseButton.SignalName.Pressed);
                    for (int i = 0; i < 3; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    continue;
                }
                if (shot.StartsWith("snap:"))
                {
                    for (int i = 0; i < 6; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    var snapPath = Path.Combine(args[3], shot[5..] + ".png");
                    preview.GetTexture().GetImage().SavePng(snapPath);
                    GD.Print("SHOT " + snapPath + " rss=" + (System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 >> 20));
                    continue;
                }
                if (shot.StartsWith("speed:")) { preview.SetTime(preview.DayNight.Time, true, double.Parse(shot[6..])); continue; }
                if (shot.StartsWith("mem:"))
                {
                    GD.Print("MEM " + shot[4..] + " rss=" + (System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 >> 20) +
                        " time=" + preview.DayNight.Time.ToString("0") + " shadows=" + preview.DayNight.CastsShadows);
                    continue;
                }
                if (shot.StartsWith("toolbar:")) { preview.ToolbarCollapsed = shot[8..] == "0"; await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); continue; }
                if (shot.StartsWith("weather:"))
                {
                    preview.Weather.EaseSeconds = 0;
                    preview.SetWeather((WeatherKind)int.Parse(shot[8..]));
                    continue;
                }
                if (!shot.Contains('=')) continue;
                var parts = shot.Split('=', 2);
                var v = parts[1].Split(',').Select(float.Parse).ToArray();
                view.GetField("_target", flags)!.SetValue(preview, new Vector3(v[0] - b[0], v[1], v[2] - b[1]));
                view.GetField("_yaw", flags)!.SetValue(preview, Mathf.DegToRad(v[3]));
                view.GetField("_pitch", flags)!.SetValue(preview, Mathf.DegToRad(v[4]));
                view.GetField("_distance", flags)!.SetValue(preview, v[5]);
                for (int i = 0; i < 6; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var path = Path.Combine(args[3], parts[0] + ".png");
                preview.GetTexture().GetImage().SavePng(path);
                GD.Print("SHOT " + path);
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
