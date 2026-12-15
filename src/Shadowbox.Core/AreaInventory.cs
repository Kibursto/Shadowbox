using System.Buffers.Binary;
using fNbt;
namespace Shadowbox.Core;

public sealed record AreaReport(int SchemaVersion, string WorldPath, DateTimeOffset ScannedAt,
    AreaSelection Selection, long SelectedColumns, long SelectedVolume, long CountedBlocks,
    int RequestedChunks, int ReadChunks, int MissingChunks, int FailedChunks,
    IReadOnlyDictionary<string,long> Blocks, IReadOnlyDictionary<string,long> BlockEntities, IReadOnlyList<string> Warnings);

/// <summary>A chunk section's stored light: 2,048-byte nibble arrays, or null where the save leaves them out.</summary>
public sealed record SectionLight(int Y, byte[]? Sky, byte[]? Block);

public static class AreaInventory
{
    public static AreaReport Scan(string worldPath, AreaSelection selection) => Scan(worldPath, selection, null);

    internal static AreaReport Scan(string worldPath, AreaSelection selection, List<Voxel>? voxels, List<SceneEntity>? blockEntities = null,
        Action<int, int, IReadOnlyList<int>, IReadOnlyList<Voxel>>? visitChunk = null,
        Action<int, int, IReadOnlyList<SectionLight>>? visitLight = null)
    {
        selection.Validate();
        var world=Path.GetFullPath(worldPath);
        if(!File.Exists(Path.Combine(world,"level.dat"))) throw new FileNotFoundException("找不到 level.dat，請選擇世界根資料夾。");
        var dimension=selection.Dimension switch { "nether"=>Path.Combine(world,"DIM-1"), "end"=>Path.Combine(world,"DIM1"), _=>world };
        var region=Path.Combine(dimension,"region");
        if(!Directory.Exists(region)) throw new DirectoryNotFoundException("選取維度沒有 region 資料夾。請確認選擇世界根資料夾，而非 DIM-1 或 DIM1。");
        RejectLinks(region);
        var groups=new Dictionary<(int,int),List<(int X,int Z)>>();
        for(int z=selection.MinZ;z<=selection.MaxZ;z++) for(int x=selection.MinX;x<=selection.MaxX;x++)
            if(selection.Contains(x,z))
            {
                var key=(AreaSelection.Chunk(x),AreaSelection.Chunk(z));
                if(!groups.TryGetValue(key,out var list)) groups[key]=list=new();
                list.Add((x,z));
            }
        var blocks=new Dictionary<string,long>(); var entities=new Dictionary<string,long>(); var warnings=new List<string>();
        int read=0,missing=0,failed=0; long columns=groups.Values.Sum(g=>(long)g.Count);
        foreach(var (pos,points) in groups)
        {
            try
            {
                var nbt=ReadChunk(region,pos.Item1,pos.Item2);
                if(nbt is null) { missing++; continue; }
                var localBlocks=new Dictionary<string,long>(); var localEntities=new Dictionary<string,long>();
                var localVoxels = voxels is null && visitChunk is null ? null : new List<Voxel>();
                var sections = visitChunk is null ? null : new List<int>();
                var lights = visitLight is null ? null : new List<SectionLight>();
                Count(nbt,pos.Item1,pos.Item2,points,selection,localBlocks,localEntities,localVoxels,sections,lights);
                if(lights is not null) visitLight!(pos.Item1,pos.Item2,lights);
                if(localVoxels is not null)
                {
                    voxels?.AddRange(localVoxels);
                    if(sections is not null) visitChunk!(pos.Item1, pos.Item2, sections, localVoxels);
                }
                if(blockEntities is not null && nbt["block_entities"] is NbtList blockList)
                    foreach(var item in blockList.OfType<NbtCompound>())
                    {
                        var entity=SceneEntities.FromBlock(item);
                        if(entity is not null && SceneEntities.InSelection(entity,selection))blockEntities.Add(entity);
                    }
                foreach(var (id,n) in localBlocks) Add(blocks,id,n);
                foreach(var (id,n) in localEntities) Add(entities,id,n);
                read++;
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or NbtFormatException or NotSupportedException)
            { failed++; if(warnings.Count<50) warnings.Add($"區塊 {pos.Item1}, {pos.Item2}：{ex.Message}"); }
        }
        warnings.Add("支援 Java 1.18+ 調色盤區塊（gzip、zlib、未壓縮）；LZ4 與舊格式尚未支援。缺少區段、未生成或讀取失敗的格子不計為空氣。");
        warnings.Add("方塊按 ID 合併，不區分朝向等狀態；方塊實體按 ID 計數，未讀取物品內容或生物／寵物。邊界座標與 Y 上下限均包含在內。");
        if(selection.FullHeight) warnings.Add("全高度採用原版維度：主世界 -64～319，地獄／終界 0～255；自訂高度世界請指定 Y。");
        return new(1,world,DateTimeOffset.UtcNow,selection,columns,columns*(selection.Height.Max-selection.Height.Min+1),blocks.Values.Sum(),groups.Count,read,missing,failed,blocks,entities,warnings);
    }
    private static void Add(Dictionary<string,long> counts,string id,long n=1) => counts[id]=counts.GetValueOrDefault(id)+n;
    private static void RejectLinks(string path)
    {
        for(var p=new DirectoryInfo(Path.GetDirectoryName(path)!);p!=null;p=p.Parent)
            if((p.Attributes&FileAttributes.ReparsePoint)!=0) throw new IOException("不讀取經連結的區域路徑。");
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException("不讀取連結檔案。");
    }
    internal static NbtCompound? ReadChunk(string region,int x,int z)
    {
        var rx=(int)Math.Floor(x/32d); var rz=(int)Math.Floor(z/32d);
        var path=Path.Combine(region,$"r.{rx}.{rz}.mca");
        if(!File.Exists(path)) return null;
        RejectLinks(path);
        using var file=File.OpenRead(path);
        if(file.Length<8192) throw new InvalidDataException("區域檔頭不完整。");
        file.Position=4*((x&31)+(z&31)*32);
        Span<byte> entry=stackalloc byte[4]; file.ReadExactly(entry);
        int offset=(entry[0]<<16)|(entry[1]<<8)|entry[2], sectors=entry[3];
        if(offset==0 && sectors==0) return null;
        if(offset<2 || sectors==0 || ((long)offset+sectors)*4096>file.Length) throw new InvalidDataException("區塊偏移超出檔案。");
        file.Position=offset*4096L; file.ReadExactly(entry);
        int length=BinaryPrimitives.ReadInt32BigEndian(entry); int compression=file.ReadByte();
        if(length<1 || length>sectors*4096-4) throw new InvalidDataException("區塊長度無效。");
        byte[] payload;
        if((compression&128)!=0)
        {
            var external=Path.Combine(region,$"c.{x}.{z}.mcc"); RejectLinks(external);
            if(new FileInfo(external).Length>64*1024*1024) throw new InvalidDataException("外部區塊過大。");
            payload=File.ReadAllBytes(external); compression&=127;
        }
        else { payload=new byte[length-1]; file.ReadExactly(payload); }
        var mode=compression switch { 1=>NbtCompression.GZip,2=>NbtCompression.ZLib,3=>NbtCompression.None,_=>throw new NotSupportedException($"不支援壓縮類型 {compression}。") };
        using var data=new MemoryStream(payload);
        var nbt=new NbtFile(new NbtOptions { Flavor=NbtFlavor.Java,MaxAllocation=64*1024*1024,ValidateOnRead=true });
        nbt.LoadFromStream(data,mode); return nbt.RootTag;
    }
    private static void Count(NbtCompound chunk,int cx,int cz,List<(int X,int Z)> points,AreaSelection selection,Dictionary<string,long> blocks,Dictionary<string,long> entities, List<Voxel>? voxels, List<int>? knownSections, List<SectionLight>? lights = null)
    {
        if(chunk["DataVersion"] is not NbtInt version || version.Value<2860) throw new NotSupportedException("僅支援 1.18+ 區塊。");
        if(chunk["xPos"] is not NbtInt xPos || xPos.Value!=cx || chunk["zPos"] is not NbtInt zPos || zPos.Value!=cz) throw new InvalidDataException("區塊座標不一致。");
        if(chunk["Status"] is not NbtString status || status.Value is not ("full" or "minecraft:full")) throw new NotSupportedException("區塊尚未完整生成。");
        if(chunk["sections"] is not NbtList sections) throw new InvalidDataException("缺少 sections。");
        var (lo,hi)=selection.Height; var seen=new HashSet<int>();
        foreach(var tag in sections)
        {
            if(tag is not NbtCompound section || section["Y"] is not NbtByte sy) throw new InvalidDataException("區段 Y 無效。");
            int bottom=unchecked((sbyte)sy.Value)*16;
            if(!seen.Add(bottom)) throw new InvalidDataException("重複區段。");
            // Light is kept one section beyond the height range too: faces at the edges look into it.
            if(lights is not null && bottom<=hi+16 && bottom+15>=lo-16)
                lights.Add(new(bottom/16,(section["SkyLight"] as NbtByteArray)?.Value,(section["BlockLight"] as NbtByteArray)?.Value));
            if(bottom>hi || bottom+15<lo) continue;
            if(section["block_states"] is not NbtCompound states) continue;
            if(states["palette"] is not NbtList palette || palette.Count==0 || palette.Count>4096) throw new InvalidDataException("調色盤無效。");
            var names=palette.Select(p=>(p as NbtCompound)?["Name"] is NbtString n ? n.Value : throw new InvalidDataException("方塊 ID 無效。")).ToArray();
            var properties=palette.Select(p => ((p as NbtCompound)?["Properties"] as NbtCompound)?.OfType<NbtString>().ToDictionary(t=>t.Name!,t=>t.Value)).ToArray();
            var biomes=section["biomes"] as NbtCompound;
            var biomePalette=(biomes?["palette"] as NbtList)?.OfType<NbtString>().Select(t=>t.Value).ToArray();
            var biomeData=(biomes?["data"] as NbtLongArray)?.Value;
            var sky=(section["SkyLight"] as NbtByteArray)?.Value;
            var light=(section["BlockLight"] as NbtByteArray)?.Value;
            int Nibble(byte[]? data,int i,int fallback) => data is not null && data.Length>i/2 ? (data[i/2]>>((i%2)*4))&15 : fallback;
            string Biome(int x,int y,int z)
            {
                if(biomePalette is null || biomePalette.Length==0)return "unknown";
                if(biomePalette.Length==1)return biomePalette[0];
                int bits=Math.Max(1,(int)Math.Ceiling(Math.Log2(biomePalette.Length))), per=64/bits;
                int i=((y-bottom)/4)*16+((z&15)/4)*4+(x&15)/4;
                if(biomeData is null || i/per>=biomeData.Length)return "unknown";
                int id=(int)((unchecked((ulong)biomeData[i/per])>>((i%per)*bits))&((1UL<<bits)-1));
                return id<biomePalette.Length ? biomePalette[id] : "unknown";
            }
            var bits=Math.Max(4,(int)Math.Ceiling(Math.Log2(names.Length))); int perLong=64/bits;
            var packed=(states["data"] as NbtLongArray)?.Value;
            if(names.Length>1 && (packed is null || packed.Length!=(4096+perLong-1)/perLong)) throw new InvalidDataException("方塊索引長度無效。");
            foreach(var (x,z) in points) for(int y=Math.Max(lo,bottom);y<=Math.Min(hi,bottom+15);y++)
            {
                int index=((y-bottom)*16+(z&15))*16+(x&15);
                int id=names.Length==1 ? 0 : (int)((unchecked((ulong)packed![index/perLong])>>((index%perLong)*bits))&((1UL<<bits)-1));
                if(id>=names.Length) throw new InvalidDataException("方塊索引超出調色盤。");
                Add(blocks,names[id]);
                if(voxels is not null && names[id] is not ("minecraft:air" or "minecraft:cave_air" or "minecraft:void_air")) voxels.Add(new(x,y,z,names[id],properties[id],Biome(x,y,z),Nibble(sky,index,15),Nibble(light,index,0)));
            }
            knownSections?.Add(bottom / 16);
        }
        if(chunk["block_entities"] is NbtList list) foreach(var item in list)
        {
            if(item is not NbtCompound entity || entity["x"] is not NbtInt x || entity["y"] is not NbtInt y || entity["z"] is not NbtInt z || entity["id"] is not NbtString id) continue;
            if(AreaSelection.Chunk(x.Value)==cx && AreaSelection.Chunk(z.Value)==cz && y.Value>=lo && y.Value<=hi && selection.Contains(x.Value,z.Value)) Add(entities,id.Value);
        }
    }
}
