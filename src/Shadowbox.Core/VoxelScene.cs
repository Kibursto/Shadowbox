namespace Shadowbox.Core;
public sealed record Voxel(int X,int Y,int Z,string Id, IReadOnlyDictionary<string,string>? Properties = null, string Biome = "minecraft:plains", int SkyLight = 15, int BlockLight = 0);
public sealed record VoxelScene(AreaReport Report, IReadOnlyList<Voxel> Blocks, IReadOnlyList<SceneEntity>? Entities = null, IReadOnlyList<SceneEntity>? BlockEntities = null, IReadOnlyList<string>? EntityWarnings = null)
{
    public static VoxelScene Read(string world,AreaSelection selection)
    {
        selection.Validate();
        var blocks=new List<Voxel>();
        var blockEntities=new List<SceneEntity>();
        var report=AreaInventory.Scan(world,selection,blocks,blockEntities);
        var (entities,warnings)=SceneEntities.Read(world,selection);
        return new(report,blocks,entities,blockEntities,warnings);
    }
}
