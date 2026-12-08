using System.Reflection;
using Godot;
using Shadowbox.Core;
namespace Shadowbox.Viewer;

/// <summary>
/// Renders 選區原況 from fixed cameras into PNGs, for before/after comparisons of rendering changes.
/// Args: world, client JAR, selection "minX,minZ,maxX,maxZ[,minY,maxY]", output folder,
/// then shots "name=x,y,z,yawDeg,pitchDeg,distance" (target in world coordinates).
/// </summary>
public partial class Snapshot : Node
{
    public override async void _Ready()
    {
        try
        {
            var args = OS.GetCmdlineUserArgs();
            var b = args[2].Split(',').Select(int.Parse).ToArray();
            var selection = new AreaSelection("overworld", [new(b[0], b[1]), new(b[2], b[1]), new(b[2], b[3]), new(b[0], b[3])],
                b.Length == 4, b.Length == 4 ? 0 : b[4], b.Length == 4 ? 0 : b[5]);
            var contents = SavedWorldContents.Read(args[0], selection);
            VoxelPreview.AutoPlayLife = false;   // stills and checks need the mobs where the save left them
            var preview = new VoxelPreview();
            AddChild(preview);
            preview.OpenSavedContents(contents, args[1]);
            preview.Position = Vector2I.Zero;
            preview.Size = new Vector2I(1280, 800);
            Directory.CreateDirectory(args[3]);
            var view = typeof(VoxelPreview);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            foreach (var shot in args.Skip(4))
            {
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
