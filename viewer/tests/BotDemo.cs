using System.Reflection;
using Godot;
using Shadowbox.Core;
namespace Shadowbox.Viewer;

/// <summary>
/// Opens 選區原況, plays a Shadowbox Recorder bot recording in it through the real "播放假人錄製" path and scripts the
/// camera for a screen recording. Args: world, client JAR, Epic Fight JAR, recording.jsonl,
/// selection "minX,minZ,maxX,maxZ,minY,maxY", caption, [loops], [snapshot folder].
/// With a snapshot folder it saves a few PNG stills instead of running the camera script.
/// </summary>
public partial class BotDemo : Node
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;

    public override async void _Ready()
    {
        VoxelPreview.LightPreferencesPath = null;   // the 「光影」 choice of a real run is neither read nor changed
        try
        {
            var args = OS.GetCmdlineUserArgs();
            var d = args[4].Split(',').Select(int.Parse).ToArray();
            var selection = new AreaSelection("overworld", [new(d[0], d[1]), new(d[2], d[1]), new(d[2], d[3]), new(d[0], d[3])], false, d[4], d[5]);
            var contents = SavedWorldContents.Read(args[0], selection);
            VoxelPreview.AutoPlayLife = false;   // stills and checks need the mobs where the save left them
            var preview = new VoxelPreview();
            AddChild(preview);
            preview.OpenSavedContents(contents, args[1], args[2].Split(';'));
            preview.Position = Vector2I.Zero;
            preview.Size = new Vector2I(1280, 800);
            foreach (var panel in All(preview).OfType<PanelContainer>()) panel.Hide();
            var bot = preview.PlayActorRecording(args[3]);
            bot.Loop = false;
            var start = bot.Current;
            GD.Print($"BOT {bot.Weapon} ({bot.Category}) frames={bot.FrameCount} stage={start + new Vector3(d[0], 0, d[1])}");
            GD.Print($"WEAPON {bot.WeaponLook} offhand={bot.Offhand ?? "-"}");
            int loops = args.Length > 6 ? int.Parse(args[6]) : 2;

            var layer = new CanvasLayer { Layer = 50 };
            preview.AddChild(layer);
            Label Text(int size, Vector2 at, Color color)
            {
                var label = new Label { Position = at };
                label.AddThemeFontSizeOverride("font_size", size);
                label.AddThemeColorOverride("font_color", color);
                label.AddThemeColorOverride("font_outline_color", Colors.Black);
                label.AddThemeConstantOverride("outline_size", 8);
                layer.AddChild(label);
                return label;
            }
            var hud = Text(22, new Vector2(18, 14), Colors.White);
            var banner = Text(40, new Vector2(18, 120), new Color("ffd54a"));
            Text(24, new Vector2(18, 752), Colors.Yellow).Text = args[5];
            var view = typeof(VoxelPreview);
            void Camera(float yaw, float pitch, float distance)
            {
                view.GetField("_yaw", Flags)!.SetValue(preview, yaw);
                view.GetField("_pitch", Flags)!.SetValue(preview, pitch);
                view.GetField("_distance", Flags)!.SetValue(preview, distance);
            }
            void Hud(int loop)
            {
                hud.Text = $"假人演示 · Shadowbox Recorder（方法三：伺服器記憶體逐 tick 記錄）· 第 {loop + 1}/{loops} 遍\n" +
                    $"武器：{bot.Weapon}（{bot.Category}{(bot.Offhand is null ? "" : "，雙持")}）· {bot.WeaponLook} · tick {bot.FrameIndex}/{bot.FrameCount - 1}\n" +
                    $"動畫：{bot.Animation}";
                banner.Text = bot.Label;
            }

            if (args.Length > 7)
            {
                Directory.CreateDirectory(args[7]);
                bot.Playing = false;
                int[] ticks = [5, 33, 45, 75, 118];
                float[] yaws = [.6f, .6f, 2.2f, -.9f, 3.6f];
                for (int i = 0; i < ticks.Length; i++)
                {
                    while (bot.FrameIndex < Math.Min(ticks[i], bot.FrameCount - 1)) { bot.Playing = true; await Frame(); }
                    bot.Playing = false;
                    Camera(yaws[i], .25f, 4.5f);
                    for (int f = 0; f < 30; f++) { Hud(0); await Frame(); }
                    var path = Path.Combine(args[7], $"bot-{i}-tick{bot.FrameIndex}.png");
                    preview.GetTexture().GetImage().SavePng(path);
                    GD.Print("SHOT " + path);
                }
                GetTree().Quit();
                return;
            }

            float yawNow = .5f;
            bot.Playing = false;
            for (int i = 0; i < 45; i++) { Camera(yawNow += .01f, .45f, 14 - i * .15f); Hud(0); await Frame(); }
            for (int loop = 0; loop < loops; loop++)
            {
                bot.Restart();
                bot.Playing = true;
                while (bot.Playing)
                {
                    yawNow += loop == 0 ? .004f : -.006f;
                    Camera(yawNow, loop == 0 ? .28f : .5f, loop == 0 ? 5.5f : 8f);
                    Hud(loop);
                    await Frame();
                }
                for (int i = 0; i < 20; i++) { Hud(loop); await Frame(); }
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

    private async Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    private static IEnumerable<Node> All(Node node) => node.GetChildren().SelectMany(c => All(c).Prepend(c));
}
