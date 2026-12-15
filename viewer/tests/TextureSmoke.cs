using Godot;
using Shadowbox.Core;
using System.Text.Json;
using System.IO.Compression;
namespace Shadowbox.Viewer;
public partial class TextureSmoke : Node
{
    public override async void _Ready()
    {
        VoxelPreview.LightPreferencesPath = null;   // the 「光影」 choice of a real run is neither read nor changed
        try
        {
            var args=OS.GetCmdlineUserArgs();
            var scene=await Task.Run(()=>VoxelScene.Read(args[0],VoxelPreview.DemoSelection));
            if(scene.Report.CountedBlocks!=31*31*384 || scene.Report.FailedChunks!=0)throw new Exception("Incomplete data");
            GD.Print("BIOMES: "+string.Join(", ",scene.Blocks.Select(b=>b.Biome).Distinct()));
            GD.Print("STATES: "+string.Join(", ",scene.Blocks.Where(b=>b.Properties?.Count>0).Select(b=>b.Id).Distinct()));
            using(var assets=new MinecraftAssets(args[1]))
            {
                var child=assets.Model("minecraft:block/stone");
                if(child["elements"] is null || assets.TextureName(child,"#all")!="minecraft:block/stone")throw new Exception("Parent texture inheritance");
                if(assets.Texture("minecraft:block/water_still").Frames<=1)throw new Exception("Animated texture not loaded");
                if(!assets.Texture("minecraft:block/poppy").HasAlpha)throw new Exception("Cutout PNG not detected");
            }
            var overlayPath=Path.Combine(Path.GetTempPath(),"shadowbox-overlay-"+Guid.NewGuid()+".zip");
            try
            {
                using(var zip=ZipFile.Open(overlayPath,ZipArchiveMode.Create))
                using(var writer=new StreamWriter(zip.CreateEntry("assets/minecraft/models/block/stone.json").Open()))
                    writer.Write("{\"parent\":\"minecraft:block/cube_all\",\"textures\":{\"all\":\"minecraft:block/gold_block\"}}");
                using var layered=new MinecraftAssets(args[1],[overlayPath]);
                if(layered.TextureName(layered.Model("minecraft:block/stone"),"#all")!="minecraft:block/gold_block")throw new Exception("Overlay precedence or cross-pack parent inheritance failed");
                if(layered.Texture("minecraft:block/gold_block").Pixels.GetWidth()<=0)throw new Exception("Base-pack texture fallback failed");
            }
            finally{File.Delete(overlayPath);}
            var preview=new VoxelPreview();AddChild(preview);var result=preview.OpenTextured(scene,args[1]);
            if(result.FallbackBlocks!=0)throw new Exception("Unexpected placeholders: "+string.Join(";",result.Warnings));
            var partitions=new List<ArrayMesh>();
            var triangle=new Godot.Collections.Array();triangle.Resize((int)Mesh.ArrayType.Max);
            triangle[(int)Mesh.ArrayType.Vertex]=new Vector3[]{Vector3.Zero,Vector3.Right,Vector3.Up};
            var material=new StandardMaterial3D();
            for(int i=0;i<300;i++)TexturedMeshBuilder.AppendSurface(partitions,triangle,material);
            if(partitions.Count!=2 || partitions.Sum(m=>m.GetSurfaceCount())!=300)throw new Exception("Material partitioning lost surfaces");
            var sample=new Voxel(0,0,0,"minecraft:stone");
            TexturedResult Build(params Voxel[] voxels)=>TexturedMeshBuilder.Build(scene with {Blocks=voxels},args[1]);
            if(Build(sample).Faces!=6 || Build(sample,sample with{X=1}).Faces!=10)throw new Exception("Solid culling");
            var slab=Build(sample with {Id="minecraft:oak_slab",Properties=new Dictionary<string,string>{{"type","bottom"},{"waterlogged","false"}}});
            if(slab.FallbackBlocks!=0 || !Mathf.IsEqualApprox(slab.Mesh.GetAabb().Size.Y,0.5f))throw new Exception("Slab geometry");
            var stair=Build(sample with {Id="minecraft:oak_stairs",Properties=new Dictionary<string,string>{{"facing","east"},{"half","bottom"},{"shape","inner_left"},{"waterlogged","false"}}});
            if(stair.FallbackBlocks!=0 || stair.Faces<=6)throw new Exception("Stair variant geometry");
            var fence=Build(sample with {Id="minecraft:oak_fence",Properties=new Dictionary<string,string>{{"north","true"},{"east","false"},{"south","false"},{"west","false"},{"waterlogged","false"}}});
            if(fence.FallbackBlocks!=0 || fence.Faces<=6)throw new Exception("Multipart fence");
            var glass=Build(sample,sample with {X=1,Id="minecraft:glass"});if(glass.Faces!=11)throw new Exception("Transparent neighbor incorrectly occludes stone");
            var unknown=Build(sample with{Id="missing:block"});if(unknown.FallbackBlocks!=1)throw new Exception("Missing model not reported");
            var tintTop=scene.Blocks.FirstOrDefault(b=>b.Id=="minecraft:grass_block");
            if(tintTop?.Properties is null || tintTop.Biome=="unknown")throw new Exception("State or biome not preserved");
            var path=ProjectSettings.GlobalizePath("res://demo/area-0-30.json.gz");System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            using(var output=System.IO.File.Create(path))using(var gzip=new GZipStream(output,CompressionLevel.SmallestSize))JsonSerializer.Serialize(gzip,scene with{Report=scene.Report with{WorldPath=""}});
            if(args.Contains("--capture"))
            {
                await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
                await ToSignal(GetTree().CreateTimer(2),SceneTreeTimer.SignalName.Timeout);
                preview.GetTexture().GetImage().SavePng("/tmp/shadowbox-textured-preview.png");
                for(int i=0;i<4;i++)preview.PushInput(new InputEventMouseButton { ButtonIndex=MouseButton.WheelUp,Pressed=true,Position=new Vector2(600,400) });
                await ToSignal(GetTree().CreateTimer(0.5),SceneTreeTimer.SignalName.Timeout);
                preview.GetTexture().GetImage().SavePng("/tmp/shadowbox-textured-closeup.png");
            }
            GD.Print($"TEXTURES PASS: {result.Faces} faces, {result.Mesh.GetSurfaceCount()} materials, {result.FallbackBlocks} placeholders. Slabs, stairs, multipart, alpha, animation, culling, biome/state preservation.");
            foreach(var warning in result.Warnings)GD.Print(warning);
            GetTree().Quit();
        }
        catch(Exception ex){GD.PrintErr(ex);GetTree().Quit(1);}
    }
}
