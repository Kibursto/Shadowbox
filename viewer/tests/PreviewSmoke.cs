using Godot;
using Shadowbox.Core;
namespace Shadowbox.Viewer;
public partial class PreviewSmoke : Node
{
    public override async void _Ready()
    {
        VoxelPreview.LightPreferencesPath = null;   // the 「光影」 choice of a real run is neither read nor changed
        try
        {
            var args=OS.GetCmdlineUserArgs();
            var scene=await Task.Run(()=>VoxelScene.Read(args[0],VoxelPreview.DemoSelection));
            if(scene.Report.FailedChunks!=0 || scene.Report.MissingChunks!=0 || scene.Report.CountedBlocks!=31*31*384)throw new Exception("Incomplete demo data");
            if(scene.Blocks.Any(b=>b.X<0||b.X>30||b.Z<0||b.Z>30))throw new Exception("Out of range voxel");
            VoxelPreview.BuildMesh([new(0,0,0,"stone")],out int one);
            VoxelPreview.BuildMesh([new(0,0,0,"stone"),new(1,0,0,"stone")],out int two);
            if(one!=6||two!=10)throw new Exception("Face culling failed");
            var preview=new VoxelPreview();AddChild(preview);preview.Open(scene);
            System.IO.Directory.CreateDirectory(ProjectSettings.GlobalizePath("res://demo"));
            var result=ResourceSaver.Save(preview.PreviewMesh,"res://demo/area-0-30.res",ResourceSaver.SaverFlags.Compress);
            if(result!=Error.Ok)throw new Exception(result.ToString());
            GD.Print($"3D PASS: {scene.Blocks.Count} voxels; {preview.FaceCount} faces; {scene.Report.CountedBlocks} cells; demo saved");
            if(args.Contains("--capture"))
            {
                await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
                await ToSignal(GetTree().CreateTimer(2),SceneTreeTimer.SignalName.Timeout);
                preview.GetTexture().GetImage().SavePng("/tmp/shadowbox-3d-preview.png");
            }
            var camera=preview.GetChildren().OfType<Node3D>().Single().GetChildren().OfType<Camera3D>().Single();
            var before=camera.Position;
            preview.PushInput(new InputEventMouseButton { ButtonIndex=MouseButton.WheelUp,Pressed=true,Position=new Vector2(600,400) });
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(camera.Position.IsEqualApprox(before))throw new Exception("Wheel zoom input did not move camera");
            before=camera.Position;
            preview.PushInput(new InputEventMouseMotion { ButtonMask=MouseButtonMask.Right,Relative=new Vector2(40,10),Position=new Vector2(600,400) });
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(camera.Position.IsEqualApprox(before))throw new Exception("Orbit input did not move camera");
            before=camera.Position;
            preview.PushInput(new InputEventMouseMotion { ButtonMask=MouseButtonMask.Middle,Relative=new Vector2(20,10),Position=new Vector2(600,400) });
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(camera.Position.IsEqualApprox(before))throw new Exception("Pan input did not move camera");
            GD.Print("CAMERA PASS: wheel, orbit, pan dispatched through preview viewport");
            GetTree().Quit();
        }
        catch(Exception ex){GD.PrintErr(ex);GetTree().Quit(1);}
    }
}
