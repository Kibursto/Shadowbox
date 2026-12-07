using System.Reflection;
using Godot;
using Shadowbox.Core;
namespace Shadowbox.Viewer;

/// <summary>
/// Plays a machine recording inside 選區原況 and scripts the camera for a screen recording.
/// Args: world, client JAR, recording.jsonl, display "minX,minZ,maxX,maxZ,minY,maxY", caption,
/// tower focus "x,y,z", control-circuit focus "x,y,z", cut z.
/// </summary>
public partial class ReplayDemo : Node
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;

    public override async void _Ready()
    {
        try
        {
            var args = OS.GetCmdlineUserArgs();
            var d = args[3].Split(',').Select(int.Parse).ToArray();
            float[] V(string s) => s.Split(',').Select(float.Parse).ToArray();
            var tower = V(args[5]); var control = V(args[6]); int cut = int.Parse(args[7]);
            var selection = new AreaSelection("overworld", [new(d[0], d[1]), new(d[2], d[1]), new(d[2], d[3]), new(d[0], d[3])], false, d[4], d[5]);
            var contents = SavedWorldContents.Read(args[0], selection);
            var (min, max) = MachineReplay.Box(args[2]);
            const int floor = 63;   // the river below the machine stays part of the static scene
            min.Y = Math.Max(min.Y, floor);
            bool Inside(double x, double y, double z) => x >= min.X && x < max.X + 1 && y >= min.Y && y < max.Y + 1 && z >= min.Z && z < max.Z + 1;
            contents.Terrain.ClearBox(min.X, min.Y, min.Z, max.X, max.Y, max.Z);
            var outside = contents with
            {
                Fluids = contents.Fluids.Where(f => !Inside(f.Block.X, f.Block.Y, f.Block.Z)).ToList(),
                Scene = contents.Scene with
                {
                    Entities = (contents.Scene.Entities ?? []).Where(e => !Inside(e.X, e.Y, e.Z)).ToList(),
                    BlockEntities = (contents.Scene.BlockEntities ?? []).Where(e => !Inside(e.X, e.Y, e.Z)).ToList()
                }
            };
            var preview = new VoxelPreview();
            AddChild(preview);
            preview.OpenSavedContents(outside, args[1]);
            preview.Position = Vector2I.Zero;
            preview.Size = new Vector2I(1280, 800);
            foreach (var panel in All(preview).OfType<PanelContainer>()) panel.Hide();

            using var assets = new MinecraftAssets(args[1]);
            var replay = new MachineReplay();
            var overlay = All(preview).OfType<Node3D>().First(n => n.Name == "SavedContents").GetParent();
            overlay.AddChild(replay);
            replay.Load(args[2], assets, contents.Scene.Report, contents.Terrain, floor);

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
            var banner = Text(40, new Vector2(18, 150), new Color("ffd54a"));
            Text(24, new Vector2(18, 752), Colors.Yellow).Text = args[4];

            var view = typeof(VoxelPreview);
            void Camera(float[] focus, float yaw, float pitch, float distance)
            {
                view.GetField("_target", Flags)!.SetValue(preview, new Vector3(focus[0] - d[0], focus[1], focus[2] - d[1]));
                view.GetField("_yaw", Flags)!.SetValue(preview, yaw);
                view.GetField("_pitch", Flags)!.SetValue(preview, pitch);
                view.GetField("_distance", Flags)!.SetValue(preview, distance);
            }
            int on = -1, off = -1;
            string State()
            {
                if (replay.LastNote?.StartsWith("開機") == true && on < 0) on = replay.LastNoteFrame;
                if (replay.LastNote?.StartsWith("關機") == true && off < 0) off = replay.LastNoteFrame;
                if (on < 0) return "待機（拉桿未撥動）";
                if (off < 0) return "運轉中";
                return replay.TntCount > 0 ? "關機中：最後的 TNT 引爆中" : "已停機";
            }
            void Hud()
            {
                hud.Text = $"機器回放 · 原版 1.21.8 伺服器逐 tick 記錄 · tick {replay.FrameIndex}/{replay.FrameCount - 1}\n" +
                    $"狀態：{State()}\n" +
                    $"點燃的 TNT {replay.TntCount} · 掉落物 {replay.ItemCount} · 爆炸 {replay.Explosions} 次 · " +
                    $"炸碎圓石 {replay.Broken} · 再生圓石 {replay.Regrown}" + (replay.CutZ is null ? "" : "\n剖面：切開機器南半邊");
                banner.Text = replay.FrameIndex - replay.LastNoteFrame < 60 ? replay.LastNote ?? "" : "";
            }

            float yaw = -.5f;
            for (int i = 0; i < 45; i++) { Camera(tower, yaw += .004f, .35f, 46); Hud(); await Frame(); }
            replay.Playing = true;
            int lastReport = -1;
            while (replay.FrameIndex + 1 < replay.FrameCount)
            {
                int f = replay.FrameIndex;
                bool close = f >= 300 && f < 420;
                replay.CutZ = f >= 61 && !close ? cut : null;
                if (close) Camera(control, .55f, .5f, 9);
                else if (f < 61) Camera(tower, yaw += .004f, .35f, 46);
                else Camera(tower, Mathf.Lerp(-.45f, .45f, (f - 61) / (float)(replay.FrameCount - 61)), .28f, 30);
                Hud();
                if (f % 100 == 0 && f != lastReport)
                {
                    lastReport = f;
                    GD.Print($"frame {f}: rebuilds={replay.Rebuilds} avgRebuildMs={replay.RebuildMilliseconds / Math.Max(1, replay.Rebuilds):0.0}");
                }
                await Frame();
            }
            for (int i = 0; i < 60; i++) { Hud(); await Frame(); }
            GD.Print($"DONE explosions={replay.Explosions} broken={replay.Broken} regrown={replay.Regrown} " +
                $"rebuilds={replay.Rebuilds} avgRebuildMs={replay.RebuildMilliseconds / Math.Max(1, replay.Rebuilds):0.0} " +
                $"memoryMB={OS.GetStaticMemoryUsage() / 1048576}");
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
