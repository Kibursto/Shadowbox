using Shadowbox.Core;
using fNbt;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

if(args.Length>0)
{
    var report=AreaInventory.Scan(args[0],new("overworld",[new(-32,-32),new(31,-32),new(31,31),new(-32,31)],true,0,0));
    Console.WriteLine(JsonSerializer.Serialize(report,new JsonSerializerOptions { WriteIndented=true }));
    return;
}
var world=Path.Combine(Path.GetTempPath(),"shadowbox-area-"+Guid.NewGuid());
Directory.CreateDirectory(Path.Combine(world,"region"));
File.WriteAllBytes(Path.Combine(world,"level.dat"),[0]);
try
{
    foreach(int x in new[]{-1,0}) foreach(int z in new[]{-1,0}) WriteChunk(x,z);
    WriteEntities();
    var before=Hashes();
    var selection=new AreaSelection("overworld",[new(-1,-1),new(0,-1),new(0,0),new(-1,0)],false,-1,0);
    var report=AreaInventory.Scan(world,selection);
    Check(report.SelectedVolume==8 && report.CountedBlocks==8 && report.ReadChunks==4,"negative boundaries and exact height");
    Check(report.Blocks["minecraft:stone"]==4 && report.Blocks["test:block_0"]==2 && report.Blocks["test:block_15"]==2,"padded five-bit palette");
    Check(report.BlockEntities.GetValueOrDefault("minecraft:chest")==1,"block entities clipped to bounds");
    var captured=VoxelScene.Read(world,selection);
    Check(captured.BlockEntities?.Single().Data["CustomName"]?.GetValue<string>()=="kept", "block entity payload preserved");
    Check(captured.Entities?.Count==2 && captured.Entities.Any(e=>e.Id=="test:passenger") && captured.Entities.Any(e=>e.Id=="test:vehicle"&&e.X==0.75&&e.Yaw==90),"entities: fractional clipping, passengers, UUID dedup, rotation");
    Check(captured.EntityWarnings?.Count==0,"valid entity fixture warnings");
    var diamond=selection with { Corners=[new(0,-1),new(1,0),new(0,1),new(-1,0)],MinY=0,MaxY=0 };
    report=AreaInventory.Scan(world,diamond);
    Check(report.SelectedColumns==5 && report.CountedBlocks==5,"polygon boundary and interior");
    var reverse=diamond with { Corners=diamond.Corners.Reverse().ToArray() };
    Check(AreaInventory.Scan(world,reverse).SelectedColumns==5,"reverse winding");
    report=AreaInventory.Scan(world,selection with { FullHeight=true });
    Check(report.SelectedVolume==4*384 && report.CountedBlocks==4*32,"absent sections remain unknown");
    report=AreaInventory.Scan(world,selection with { Corners=[new(16,0),new(17,0),new(17,1),new(16,1)] });
    Check(report.MissingChunks==1 && report.CountedBlocks==0,"missing chunks are unknown");
    Reject(selection with { Corners=[new(0,0),new(2,2),new(2,0),new(0,2)] });
    Reject(selection with { MaxY=-2 });
    Reject(selection with { Corners=[new(0,0),new(0,0),new(2,2),new(0,2)] });
    (selection with { Corners=[new(0,0),new(30000000,0),new(30000000,30000000),new(0,30000000)] }).Validate();
    var large=VoxelScene.Read(world,selection with { Corners=[new(32,32),new(111,32),new(111,111),new(32,111)], FullHeight=true });
    Check(large.Report.SelectedVolume==2457600 && large.Blocks.Count==0,"3D accepts more than two million cells");
    Check(before.SequenceEqual(Hashes()),"source hashes unchanged");
    File.WriteAllBytes(Path.Combine(world,"region","r.0.0.mca"),[1,2,3]);
    report=AreaInventory.Scan(world,selection);
    Check(report.FailedChunks==1 && report.ReadChunks==3 && report.CountedBlocks==6,"corrupt chunk isolated without partial totals");
    Console.WriteLine("PASS: polygon, negative coordinates, height, padded palettes, entities, missing/corrupt chunks, validation, source hashes");
}
finally { Directory.Delete(world,true); }
void Check(bool ok,string message) { if(!ok) throw new Exception(message); }
void Reject(AreaSelection selection) { try { selection.Validate(); } catch(ArgumentException) { return; } throw new Exception("Accepted invalid selection"); }
string[] Hashes()=>Directory.GetFiles(world,"*",SearchOption.AllDirectories).Order().Select(p=>p+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))).ToArray();
void WriteChunk(int cx,int cz)
{
    var root=new NbtCompound("") { new NbtInt("DataVersion",4440),new NbtInt("xPos",cx),new NbtInt("zPos",cz),new NbtString("Status","minecraft:full") };
    var sections=new NbtList("sections",NbtTagType.Compound);
    sections.Add(new NbtCompound { new NbtByte("Y",255),new NbtCompound("block_states") { new NbtList("palette",new NbtTag[]{new NbtCompound { new NbtString("Name","minecraft:stone") }}) } });
    var palette=new NbtList("palette",NbtTagType.Compound);
    for(int i=0;i<17;i++) palette.Add(new NbtCompound { new NbtString("Name","test:block_"+i) });
    var packed=new long[342];
    for(int i=0;i<4096;i++) packed[i/12]|=(long)(i%16)<<((i%12)*5);
    sections.Add(new NbtCompound { new NbtByte("Y",0),new NbtCompound("block_states") { palette,new NbtLongArray("data",packed) } });
    root.Add(sections);
    var entities=new NbtList("block_entities",NbtTagType.Compound);
    entities.Add(new NbtCompound { new NbtString("id","minecraft:chest"),new NbtString("CustomName","kept"),new NbtInt("x",cx*16),new NbtInt("y",0),new NbtInt("z",cz*16) });
    root.Add(entities);
    using var compressed=new MemoryStream();
    int compression = cx == 0 ? 2 : cz == 0 ? 1 : 3;
    new NbtFile(root).SaveToStream(compressed, compression == 1 ? NbtCompression.GZip : compression == 2 ? NbtCompression.ZLib : NbtCompression.None);
    var payload=compressed.ToArray(); int sectors=(payload.Length+5+4095)/4096;
    var bytes=new byte[8192+sectors*4096]; int index=4*((cx&31)+(cz&31)*32);
    bytes[index+2]=2;bytes[index+3]=(byte)sectors;
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8192),payload.Length+1);bytes[8196]=(byte)compression;payload.CopyTo(bytes,8197);
    if(cx==0 && cz==-1)
    {
        File.WriteAllBytes(Path.Combine(world,"region",$"c.{cx}.{cz}.mcc"),payload);
        bytes=new byte[12288]; bytes[index+2]=2; bytes[index+3]=1;
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8192),1); bytes[8196]=(byte)(128|compression);
    }
    File.WriteAllBytes(Path.Combine(world,"region",$"r.{Math.Floor(cx/32d)}.{Math.Floor(cz/32d)}.mca"),bytes);
}

void WriteEntities()
{
    Directory.CreateDirectory(Path.Combine(world,"entities"));
    NbtCompound Entity(string id,double x,int uuid)=>new(){new NbtString("id",id),new NbtList("Pos",new NbtTag[]{new NbtDouble(null,x),new NbtDouble(null,0.5),new NbtDouble(null,0.5)}),new NbtList("Rotation",new NbtTag[]{new NbtFloat(null,90),new NbtFloat(null,10)}),new NbtIntArray("UUID",[0,0,0,uuid])};
    var vehicle=Entity("test:vehicle",0.75,1);vehicle.Add(new NbtList("Passengers",new NbtTag[]{Entity("test:passenger",0.5,2)}));
    var root=new NbtCompound(""){new NbtInt("DataVersion",4440),new NbtList("Entities",new NbtTag[]{vehicle,Entity("test:duplicate",0.5,1),Entity("test:outside",1.0,3)})};
    using var memory=new MemoryStream();new NbtFile(root).SaveToStream(memory,NbtCompression.ZLib);var payload=memory.ToArray();var bytes=new byte[12288];bytes[2]=2;bytes[3]=1;BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8192),payload.Length+1);bytes[8196]=2;payload.CopyTo(bytes,8197);File.WriteAllBytes(Path.Combine(world,"entities","r.0.0.mca"),bytes);
}
