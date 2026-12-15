using System.Reflection;
using Godot;
namespace Shadowbox.Viewer;

/// <summary>
/// Drives the real desktop UI for a screen recording: opens 選區原況, plays the selection's server recording, orbits, then follows villagers.
/// Args: world folder, client JAR ("-" for none), caption, selection "minX,minZ,maxX,maxZ[,minY,maxY]"
/// (no Y = full height), then optionally a world focus "x,y,z" and villager UUIDs (as JSON arrays) to follow.
/// Run with --write-movie to record; prints the status line once per second.
/// </summary>
public partial class RecordDemo : Node
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    public override async void _Ready()
    {
        VoxelPreview.LightPreferencesPath = null;   // the 「光影」 choice of a real run is neither read nor changed
        try
        {
            var args = OS.GetCmdlineUserArgs();
            var bounds = args[3].Split(',').Select(int.Parse).ToArray();
            var app = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate<Main>();
            AddChild(app);
            await Frames(2);
            T Field<T>(string name) => (T)typeof(Main).GetField(name, Private)!.GetValue(app)!;
            Field<LineEdit>("_path").Text = args[0];
            if (args[1] != "-") Field<LineEdit>("_resource").Text = args[1];
            bool full = bounds.Length == 4;
            Field<CheckBox>("_fullHeight").ButtonPressed = full;
            if (!full)
            {
                Field<LineEdit>("_minY").Text = bounds[4].ToString();
                Field<LineEdit>("_maxY").Text = bounds[5].ToString();
            }
            var focus = args.Length > 4 ? args[4].Split(',').Select(float.Parse).ToArray() : null;
            var followIds = args.Skip(5).ToArray();
            int[] corners = [bounds[0], bounds[1], bounds[2], bounds[1], bounds[2], bounds[3], bounds[0], bounds[3]];
            var fields = Field<List<LineEdit>>("_coordinates");
            for (int i = 0; i < 8; i++) fields[i].Text = corners[i].ToString();
            await Seconds(1);
            Field<Button>("_contentsPreview").EmitSignal(Button.SignalName.Pressed);

            VoxelPreview? preview = null;
            Button? start = null;
            for (int i = 0; i < 20000 && start is null; i++)
            {
                await Frames(1);
                preview = app.GetChildren().OfType<VoxelPreview>().FirstOrDefault();
                start = preview is null ? null : All(preview).OfType<Button>().FirstOrDefault(b => b.Text.Contains("伺服器錄製") && b.Text != "載入伺服器錄製");
            }
            if (preview is null || start is null) throw new Exception("選區原況 did not open");
            preview.Position = Vector2I.Zero;
            preview.Size = GetWindow().Size;
            var caption = new Label { Text = args[2], Position = new Vector2(16, GetWindow().Size.Y - 64) };
            caption.AddThemeFontSizeOverride("font_size", 26);
            caption.AddThemeColorOverride("font_color", Colors.Yellow);
            caption.AddThemeColorOverride("font_outline_color", Colors.Black);
            caption.AddThemeConstantOverride("outline_size", 8);
            var layer = new CanvasLayer { Layer = 50 };
            layer.AddChild(caption);
            preview.AddChild(layer);

            var view = typeof(VoxelPreview);
            void Orbit(float yaw, float pitch, float distance)
            {
                view.GetField("_yaw", Private)!.SetValue(preview, yaw);
                view.GetField("_pitch", Private)!.SetValue(preview, pitch);
                view.GetField("_distance", Private)!.SetValue(preview, distance);
            }
            float Yaw() => (float)view.GetField("_yaw", Private)!.GetValue(preview)!;
            void Target()
            {
                if (focus is not null)
                    view.GetField("_target", Private)!.SetValue(preview, new Vector3(focus[0] - bounds[0], focus[1], focus[2] - bounds[1]));
            }
            if (focus is not null)
            {
                All(preview).OfType<Button>().Single(b => b.Text == "完整選區").EmitSignal(Button.SignalName.Pressed);
                await Seconds(3);
            }
            Target();
            Orbit(.7f, .75f, 32);
            await Seconds(2);   // the server recording of the selection, if any, is already playing
            for (int s = 0; s < 16; s++)
            {
                for (int f = 0; f < 30; f++) { Target(); Orbit(Yaw() + .006f, .75f, 32); await Frames(1); }
                Report(preview, s);
            }
            var follow = All(preview).OfType<Button>().Single(b => b.Text == "跟拍村民");
            for (int round = 0; round < 2; round++)
            {
                follow.EmitSignal(Button.SignalName.Pressed);
                if (round < followIds.Length) view.GetField("_followedVillager", Private)!.SetValue(preview, followIds[round]);
                // Near-overhead so walls and roofs of villager pens do not hide the villager.
                Orbit(Yaw(), 1.2f, 9);
                for (int s = 0; s < 7; s++)
                {
                    for (int f = 0; f < 30; f++) { Orbit(Yaw() + .004f, 1.2f, 9); await Frames(1); }
                    Report(preview, 16 + round * 7 + s);
                }
            }
            All(preview).OfType<Button>().Single(b => b.Text == "俯視").EmitSignal(Button.SignalName.Pressed);
            for (int s = 0; s < 5; s++) { await Seconds(1); Report(preview, 30 + s); }
            GD.Print("DONE");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }

    private static void Report(VoxelPreview preview, int second)
    {
        var status = All(preview).OfType<Label>().FirstOrDefault(l => l.Text.StartsWith("本機 tick "));
        GD.Print($"[{second,2}s] {status?.Text.Replace('\n', ' ')}");
    }

    private async Task Frames(int count)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Seconds(double seconds) =>
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);

    private static IEnumerable<Node> All(Node node) =>
        node.GetChildren().SelectMany(child => All(child).Prepend(child));
}
