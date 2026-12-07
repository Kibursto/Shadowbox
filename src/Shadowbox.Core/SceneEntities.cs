using fNbt;
using System.Text.Json.Nodes;
namespace Shadowbox.Core;

public sealed record SceneEntity(string Id,double X,double Y,double Z,float Yaw,float Pitch,JsonObject Data);
public static class SceneEntities
{
    public static bool InSelection(SceneEntity e,AreaSelection s) => double.IsFinite(e.X)&&double.IsFinite(e.Y)&&double.IsFinite(e.Z)&&e.X>=s.MinX&&e.X<s.MaxX+1d&&e.Z>=s.MinZ&&e.Z<s.MaxZ+1d&&e.Y>=s.Height.Min&&e.Y<s.Height.Max+1d&&s.Contains((int)Math.Floor(e.X),(int)Math.Floor(e.Z));
    public static SceneEntity? FromBlock(NbtCompound tag)
    {
        if(tag["id"] is not NbtString id || tag["x"] is not NbtInt x || tag["y"] is not NbtInt y || tag["z"] is not NbtInt z)return null;
        return new(id.Value,x.Value,y.Value,z.Value,0,0,(JsonObject)ToJson(tag)!);
    }
    public static (List<SceneEntity> Entities,List<string> Warnings) Read(string world,AreaSelection selection)
    {
        selection.Validate();var entities=new List<SceneEntity>();var warnings=new List<string>();
        var dimension=selection.Dimension switch {"nether"=>Path.Combine(world,"DIM-1"),"end"=>Path.Combine(world,"DIM1"),_=>world};
        var path=Path.Combine(dimension,"entities");
        if(!Directory.Exists(path))return(entities,warnings);
        var seen=new HashSet<string>();
        for(int z=AreaSelection.Chunk(selection.MinZ);z<=AreaSelection.Chunk(selection.MaxZ);z++)
        for(int x=AreaSelection.Chunk(selection.MinX);x<=AreaSelection.Chunk(selection.MaxX);x++)
        {
            try
            {
                var root=AreaInventory.ReadChunk(path,x,z);
                if(root?["Entities"] is NbtList list)foreach(var entity in list.OfType<NbtCompound>())Visit(entity,0);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or NbtFormatException or NotSupportedException)
            {warnings.Add($"實體區塊 {x},{z}：{ex.Message}");}
        }
        return(entities,warnings);
        void Visit(NbtCompound tag,int depth)
        {
            if(depth>32){warnings.Add("乘客實體巢狀過深，已略過。");return;}
            if(tag["id"] is NbtString id && tag["Pos"] is NbtList p && p.Count>=3 && p[0] is NbtDouble px && p[1] is NbtDouble py && p[2] is NbtDouble pz)
            {
                var rotation=tag["Rotation"] as NbtList;
                var entity=new SceneEntity(id.Value,px.Value,py.Value,pz.Value,rotation?.Count>=2&&rotation[0] is NbtFloat yaw?yaw.Value:0,rotation?.Count>=2&&rotation[1] is NbtFloat pitch?pitch.Value:0,(JsonObject)ToJson(tag)!);
                var uuid=(tag["UUID"] as NbtIntArray)?.Value;
                if(InSelection(entity,selection) && (uuid is null || seen.Add(string.Join(',',uuid))))entities.Add(entity);
            }
            else warnings.Add("略過缺少 id 或有效 Pos 的實體。");
            if(tag["Passengers"] is NbtList passengers)foreach(var passenger in passengers.OfType<NbtCompound>())Visit(passenger,depth+1);
        }
    }
    private static JsonNode? ToJson(NbtTag tag)=>tag switch
    {
        NbtCompound compound=>new JsonObject(compound.Select(t=>new KeyValuePair<string,JsonNode?>(t.Name!,ToJson(t)))),
        NbtList list=>new JsonArray(list.Select(ToJson).ToArray()),
        NbtString s=>JsonValue.Create(s.Value),NbtByte b=>JsonValue.Create(unchecked((sbyte)b.Value)),NbtShort s=>JsonValue.Create(s.Value),NbtInt n=>JsonValue.Create(n.Value),NbtLong n=>JsonValue.Create(n.Value),
        NbtFloat f=>float.IsFinite(f.Value)?JsonValue.Create(f.Value):null,NbtDouble d=>double.IsFinite(d.Value)?JsonValue.Create(d.Value):null,
        NbtIntArray a=>new JsonArray(a.Value.Select(n=>(JsonNode?)JsonValue.Create(n)).ToArray()),NbtLongArray a=>new JsonArray(a.Value.Select(n=>(JsonNode?)JsonValue.Create(n)).ToArray()),NbtByteArray a=>JsonValue.Create(Convert.ToBase64String(a.Value)),_=>null
    };
}
