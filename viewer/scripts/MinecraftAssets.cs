using Godot;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Shadowbox.Core;
namespace Shadowbox.Viewer;

public sealed record ModelInstance(JsonObject Model, int X, int Y, bool UvLock);
public sealed record TextureInfo(Texture2D Texture, bool HasAlpha, int Frames, float FrameTime, Image Pixels, bool HasTranslucency = false);

/// <summary>Reads resource definitions directly from a user-supplied Java client JAR/resource ZIP.</summary>
public sealed class MinecraftAssets : IDisposable
{
    private readonly List<ZipArchive> _packs = new();
    private readonly Dictionary<string,JsonObject> _json = new();
    private readonly Dictionary<string,JsonObject> _models = new();
    private readonly Dictionary<string,TextureInfo> _textures = new();
    private readonly Dictionary<string,List<ModelInstance>> _variants = new();
    private readonly Dictionary<string,bool> _random = new();
    private readonly Dictionary<string,Color> _tints = new();
    public HashSet<string> Warnings { get; } = new();
    public MinecraftAssets(string path,IEnumerable<string>? overlays=null)
    {
        try
        {
            _packs.Add(ZipFile.OpenRead(path));
            if(_packs[0].GetEntry("assets/minecraft/blockstates/stone.json") is null)throw new InvalidDataException("請先選擇對應世界版本的 Minecraft 客戶端 JAR，再加入模組／資源包。");
            foreach(var overlay in overlays??[])_packs.Add(ZipFile.OpenRead(overlay));
        }
        catch { Dispose();throw; }
    }
    private ZipArchiveEntry? Entry(string path)
    {
        for(int i=_packs.Count-1;i>=0;i--)if(_packs[i].GetEntry(path) is {} entry)return entry;
        return null;
    }
    public void Dispose(){foreach(var pack in _packs)pack.Dispose();}
    public static string Asset(string id,string kind,string extension)
    {
        var pair=id.Split(':',2);return $"assets/{(pair.Length==2?pair[0]:"minecraft")}/{kind}/{pair[^1]}{extension}";
    }
    private byte[] Bytes(string path)
    {
        var entry=Entry(path)??throw new InvalidDataException("缺少資源："+path);
        if(entry.Length>32*1024*1024)throw new InvalidDataException("資源過大："+path);
        using var stream=entry.Open();using var memory=new MemoryStream();stream.CopyTo(memory);return memory.ToArray();
    }
    public JsonObject Json(string path)
    {
        if(!_json.TryGetValue(path,out var value))_json[path]=value=JsonNode.Parse(Bytes(path)) as JsonObject??throw new InvalidDataException("JSON 資源格式錯誤："+path);
        return value;
    }
    public JsonObject Model(string id,int depth=0)
    {
        if(depth>32)throw new InvalidDataException("模型 parent 循環或深度過大。");
        if(_models.TryGetValue(id,out var cached))return cached;
        var own=Json(Asset(id,"models",".json"));
        if(own["loader"] is not null)Warnings.Add($"{id} 使用自訂模型載入器 {own["loader"]}，目前僅解析其標準 JSON 部分，特殊外觀需要遊戲內擷取。");
        var merged=own["parent"] is JsonValue parent ? (JsonObject)Model(parent.GetValue<string>(),depth+1).DeepClone() : new JsonObject();
        foreach(var property in own)
        {
            if(property.Key=="parent")continue;
            if(property.Key=="textures" && property.Value is JsonObject textures)
            {
                var target=merged["textures"] as JsonObject??new JsonObject();
                foreach(var t in textures)target[t.Key]=t.Value?.DeepClone();
                if(merged["textures"] is null)merged["textures"]=target;
            }
            else merged[property.Key]=property.Value?.DeepClone();
        }
        _models[id]=merged;return merged;
    }
    public static bool Matches(JsonObject when,IReadOnlyDictionary<string,string>? state)
    {
        foreach(var (key,value) in when)
        {
            if(key=="OR") {if(value is not JsonArray a || !a.OfType<JsonObject>().Any(c=>Matches(c,state)))return false;}
            else if(key=="AND") {if(value is not JsonArray a || !a.OfType<JsonObject>().All(c=>Matches(c,state)))return false;}
            else if(state is null || !state.TryGetValue(key,out var actual) || !(value?.GetValue<string>()??"").Split('|').Contains(actual))return false;
        }
        return true;
    }
    public List<ModelInstance> Resolve(Voxel voxel)
    {
        // Weighted alternatives are selected deterministically per position (not Java's exact RNG).
        var signature=voxel.Id+"|"+string.Join(',',voxel.Properties?.OrderBy(p=>p.Key).Select(p=>p.Key+"="+p.Value)??[]);
        var definition=Json(Asset(voxel.Id,"blockstates",".json"));
        if(!_random.TryGetValue(voxel.Id,out bool random)) _random[voxel.Id]=random=definition.ToJsonString().Contains("\"weight\"") || (definition["variants"] as JsonObject)?.Any(p=>p.Value is JsonArray)==true;
        uint positionHash=unchecked((uint)(voxel.X*73428767^voxel.Y*912931^voxel.Z*438289))&255;
        var key=signature+(random?$"@{positionHash}":"");
        if(_variants.TryGetValue(key,out var cached))return cached;
        var instances=new List<ModelInstance>();
        void Apply(JsonNode node)
        {
            JsonObject item;
            if(node is JsonArray array)
            {
                var choices=array.OfType<JsonObject>().ToArray();int total=choices.Sum(c=>c["weight"]?.GetValue<int>()??1);
                if(total<=0)throw new InvalidDataException("模型權重無效。");
                int pick=(int)(positionHash%(uint)total);
                item=choices[^1];foreach(var choice in choices){pick-=choice["weight"]?.GetValue<int>()??1;if(pick<0){item=choice;break;}}
            }
            else item=node as JsonObject??throw new InvalidDataException("模型 apply 無效。");
            instances.Add(new(Model(item["model"]!.GetValue<string>()),item["x"]?.GetValue<int>()??0,item["y"]?.GetValue<int>()??0,item["uvlock"]?.GetValue<bool>()??false));
        }
        if(definition["variants"] is JsonObject variants)
            foreach(var (variant,node) in variants)
            {
                var matches=variant.Length==0 || variant.Split(',').All(v=>{var pair=v.Split('=',2);return pair.Length==2 && voxel.Properties?.GetValueOrDefault(pair[0]) is string current && pair[1].Split('|').Contains(current);});
                if(matches){Apply(node!);break;}
            }
        if(definition["multipart"] is JsonArray parts)
            foreach(var part in parts.OfType<JsonObject>()) if(part["when"] is not JsonObject when || Matches(when,voxel.Properties))Apply(part["apply"]!);
        if(instances.Count==0)throw new InvalidDataException("找不到符合方塊狀態的模型："+signature);
        _variants[key]=instances;return instances;
    }
    public string TextureName(JsonObject model,string reference)
    {
        var textures=model["textures"] as JsonObject;
        var seen=new HashSet<string>();
        while(reference.StartsWith('#'))
        {
            if(!seen.Add(reference))throw new InvalidDataException("材質引用循環。");
            reference=textures?[reference[1..]]?.GetValue<string>()??throw new InvalidDataException("缺少模型材質引用："+reference);
        }
        return reference;
    }
    public TextureInfo Texture(string id)
    {
        if(_textures.TryGetValue(id,out var info))return info;
        var path=Asset(id,"textures",".png");var image=new Image();
        if(image.LoadPngFromBuffer(Bytes(path))!=Error.Ok)throw new InvalidDataException("無法讀取 PNG："+path);
        image.Convert(Image.Format.Rgba8);
        bool alpha=false,translucent=false;
        for(int y=0;y<image.GetHeight();y++)for(int x=0;x<image.GetWidth();x++)
        {float value=image.GetPixel(x,y).A;if(value<0.99f)alpha=true;if(value>0.01f&&value<0.99f)translucent=true;}
        int frames=1;float time=1;
        if(Entry(path+".mcmeta") is not null && Json(path+".mcmeta")["animation"] is JsonObject animation)
        {
            int width=animation["width"]?.GetValue<int>()??image.GetWidth();
            int height=animation["height"]?.GetValue<int>()??width;
            if(width!=image.GetWidth() || height<=0 || image.GetHeight()%height!=0)throw new InvalidDataException("未支援的動畫圖集尺寸："+id);
            int available=image.GetHeight()/height;
            int frameTime=animation["frametime"]?.GetValue<int>()??1;
            if(frameTime<1 || frameTime>1000)throw new InvalidDataException("動畫時間無效。");
            var sequence=new List<int>();
            if(animation["frames"] is JsonArray list)
                foreach(var entry in list)
                {
                    int index=entry is JsonObject obj?obj["index"]!.GetValue<int>():entry!.GetValue<int>();
                    int duration=entry is JsonObject o?o["time"]?.GetValue<int>()??frameTime:frameTime;
                    if(index<0||index>=available||duration<1||duration>1000)throw new InvalidDataException("動畫影格無效。");
                    sequence.AddRange(Enumerable.Repeat(index,duration));
                }
            else for(int i=0;i<available;i++)sequence.AddRange(Enumerable.Repeat(i,frameTime));
            if(sequence.Count<1||sequence.Count>2048||height*sequence.Count>16384)throw new InvalidDataException("動畫圖集過大。");
            var strip=Image.CreateEmpty(width,height*sequence.Count,false,Image.Format.Rgba8);
            for(int i=0;i<sequence.Count;i++)strip.BlitRect(image,new Rect2I(0,sequence[i]*height,width,height),new Vector2I(0,i*height));
            image=strip;frames=sequence.Count;time=0.05f;
        }
        if(frames==1)image.GenerateMipmaps();
        info=new(ImageTexture.CreateFromImage(image),alpha,frames,time,image,translucent);_textures[id]=info;return info;
    }
    public Color Tint(Voxel voxel,string texture)
    {
        var key=voxel.Id+"|"+voxel.Biome+"|"+voxel.Properties?.GetValueOrDefault("power");
        if(!_tints.TryGetValue(key,out var color)) _tints[key]=color=ReadTint(voxel);
        return color;
    }
    private Color ReadTint(Voxel voxel)
    {
        if(voxel.Id=="minecraft:redstone_wire")
        {
            int.TryParse(voxel.Properties?.GetValueOrDefault("power"),out var power);float p=power/15f;
            return new(power==0?0.3f:p*0.6f+0.4f,Mathf.Max(0,p*p*0.7f-0.5f),Mathf.Max(0,p*p*0.6f-0.7f));
        }
        if(voxel.Id.Contains("spruce_leaves"))return new("#619961");
        if(voxel.Id.Contains("birch_leaves"))return new("#80a755");
        var pair=voxel.Biome.Split(':',2);var path=$"data/{(pair.Length==2?pair[0]:"minecraft")}/worldgen/biome/{pair[^1]}.json";
        if(Entry(path) is null){Warnings.Add("部分生態域資料缺失，使用 plains 著色。");path="data/minecraft/worldgen/biome/plains.json";}
        var biome=Json(path);var effects=biome["effects"] as JsonObject;
        Color FromInt(int value)=>Color.Color8((byte)(value>>16),(byte)(value>>8),(byte)value);
        if(voxel.Id=="minecraft:water")return FromInt(effects?["water_color"]?.GetValue<int>()??0x3f76e4);
        bool foliage=voxel.Id.Contains("leaves")||voxel.Id.Contains("vine");
        var explicitColor=effects?[foliage?"foliage_color":"grass_color"];
        if(explicitColor is not null)return FromInt(explicitColor.GetValue<int>());
        var mapName=foliage?"foliage":"grass";
        var map=Texture("minecraft:colormap/"+mapName).Pixels;
        float temp=Mathf.Clamp(biome["temperature"]?.GetValue<float>()??0.8f,0,1), rain=Mathf.Clamp(biome["downfall"]?.GetValue<float>()??0.4f,0,1)*temp;
        var result=map.GetPixel((int)((1-temp)*255),(int)((1-rain)*255));
        var modifier=effects?["grass_color_modifier"]?.GetValue<string>();
        if(!foliage && modifier=="dark_forest")result=(result+new Color("#28340a"))*0.5f;
        if(!foliage && modifier=="swamp") {result=new Color("#6a7039");Warnings.Add("沼澤草色使用固定色，尚未還原噪聲混色。");}
        return result;
    }
}
