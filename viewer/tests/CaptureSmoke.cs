using Godot;
using Shadowbox.Core;
namespace Shadowbox.Viewer;
public partial class CaptureSmoke:Node
{
    public override async void _Ready()
    {
        VoxelPreview.LightPreferencesPath = null;   // the 「光影」 choice of a real run is neither read nor changed
        try
        {
            var captured=CaptureArchive.Read(OS.GetCmdlineUserArgs()[0]);
            var preview=new VoxelPreview();AddChild(preview);preview.OpenCapture(captured);
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            var meshes=All(preview).OfType<MeshInstance3D>().Where(m=>m.Mesh is not null&&m.Mesh.GetSurfaceCount()>0).ToArray();
            if(meshes.Length==0)throw new Exception("No imported geometry");
            var animationButton=All(preview).OfType<Button>().Single(b=>b.Text.Contains("播放"));
            var players=All(preview).OfType<AnimationPlayer>().ToArray();
            if(captured.Manifest.FrameCount==1&&!animationButton.Disabled)throw new Exception("Static capture advertised animation");
            if(captured.Manifest.FrameCount>1){
                if(animationButton.Disabled||players.Length==0)throw new Exception("Missing captured animation");
                var player=players[0];var name=player.GetAnimationList().First(n=>n!="RESET");
                if(captured.Manifest.SampleTimesSeconds is {Length:>1} recordedTimes && Math.Abs(player.GetAnimation(name).Length-(recordedTimes[^1]+captured.Manifest.FrameIntervalSeconds))>0.02)throw new Exception("Recorded duration was changed to target FPS");
                player.Play(name);player.Seek(0,true);player.Advance(0);var before=meshes.Select(m=>(m.GlobalTransform.Basis.Scale,m.IsVisibleInTree())).ToArray();
                var sampleTime=captured.Manifest.SampleTimesSeconds is {Length:>2} times?(times[1]+times[2])/2:captured.Manifest.FrameIntervalSeconds*1.5;
                player.Seek(sampleTime,true);player.Advance(0);var after=meshes.Select(m=>(m.GlobalTransform.Basis.Scale,m.IsVisibleInTree())).ToArray();
                if(before.SequenceEqual(after))throw new Exception("Animation did not switch recorded geometry");
                if(meshes.Count(m=>m.IsVisibleInTree())!=1)throw new Exception("Hidden capture frames still rendered");
                player.Pause();player.Seek(0,true);
            }
            if(OS.GetCmdlineUserArgs().Length>1){for(int i=0;i<10;i++)await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);preview.GetTexture().GetImage().SavePng(OS.GetCmdlineUserArgs()[1]);}
            GD.Print("PASS: capture archive imported into 3D viewer; "+meshes.Length+" meshes; animation state verified");
            preview.QueueFree();await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);GetTree().Quit();
        }
        catch(Exception e){GD.PrintErr(e);GetTree().Quit(1);}
    }
    static IEnumerable<Node> All(Node root){foreach(var child in root.GetChildren()){yield return child;foreach(var nested in All(child))yield return nested;}}
}
