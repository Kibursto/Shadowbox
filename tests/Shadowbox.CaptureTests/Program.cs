using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Shadowbox.Core;

var folder=Path.Combine(Path.GetTempPath(),"shadowbox-capture-tests-"+Guid.NewGuid());Directory.CreateDirectory(folder);
try
{
    var manifest=new CaptureManifest(1,new("1.20.1","Forge",new Dictionary<string,string>{{"create","6.0.8"}}),new("overworld",[new(0,0),new(2,0),new(2,2),new(0,2)],false,0,2),"scene.glb",new(false,["Static snapshot"]));
    var glb=MakeGlb();var good=Archive("valid",JsonSerializer.Serialize(manifest),glb);
    var read=CaptureArchive.Read(good);
    Check(read.Glb.SequenceEqual(glb)&&read.Manifest.Source.Mods["create"]=="6.0.8"&&!read.Manifest.Coverage.Complete,"roundtrip");
    Reject(Archive("version",JsonSerializer.Serialize(manifest with {SchemaVersion=2}),glb));
    Reject(Archive("external",JsonSerializer.Serialize(manifest),MakeGlb(true)));
    Reject(Archive("truncated",JsonSerializer.Serialize(manifest),glb[..^1]));
    Reject(Archive("corners",JsonSerializer.Serialize(manifest with {Selection=manifest.Selection with{Corners=[new(0,0),new(2,2),new(2,0),new(0,2)]}}),glb));
    var timed=manifest with {FrameCount=3,FrameIntervalSeconds=1f/60,RequestedFps=60,ActualSamplesPerSecond=10,SampleTimesSeconds=[0,0.1f,0.2f]};
    Check(CaptureArchive.Read(Archive("timed",JsonSerializer.Serialize(timed),glb)).Manifest.SampleTimesSeconds![2]==0.2f,"actual timing preserved without claiming target rate");
    Reject(Archive("time-order",JsonSerializer.Serialize(timed with {SampleTimesSeconds=[0,0.2f,0.1f]}),glb));
    Reject(Archive("time-count",JsonSerializer.Serialize(timed with {SampleTimesSeconds=[0,0.1f]}),glb));
    var duplicate=Archive("duplicate",JsonSerializer.Serialize(manifest),glb);using(var z=ZipFile.Open(duplicate,ZipArchiveMode.Update))z.CreateEntry("manifest.json");Reject(duplicate);
    if(args.Length>0)File.Copy(good,args[0],true);
    Console.WriteLine("PASS: capture roundtrip, version, embedded resources, truncation, selection, duplicate entries");
}
finally{Directory.Delete(folder,true);}
void Check(bool ok,string label){if(!ok)throw new Exception(label);}
void Reject(string path){try{CaptureArchive.Read(path);}catch(InvalidDataException){return;}catch(ArgumentException){return;}throw new Exception("Accepted bad archive: "+path);}
string Archive(string name,string manifest,byte[] glb){var path=Path.Combine(folder,name+".shadowbox");using var zip=ZipFile.Open(path,ZipArchiveMode.Create);using(var s=new StreamWriter(zip.CreateEntry("manifest.json").Open()))s.Write(manifest);using(var s=zip.CreateEntry("scene.glb").Open())s.Write(glb);return path;}
byte[] MakeGlb(bool external=false)
{
    var bin=new byte[36];float[] vertices=[0,0,0,2,0,0,0,2,0];for(int i=0;i<vertices.Length;i++)BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(i*4),vertices[i]);
    var obj=new{asset=new{version="2.0"},scene=0,scenes=new[]{new{nodes=new[]{0}}},nodes=new[]{new{mesh=0}},meshes=new[]{new{primitives=new[]{new{attributes=new{POSITION=0},material=0}}}},materials=new[]{new{pbrMetallicRoughness=new{baseColorFactor=new[]{1,0,0,1},metallicFactor=0,roughnessFactor=1},doubleSided=true}},buffers=external?(object)new[]{new{byteLength=36,uri="https://example.invalid/external.bin"}}:new[]{new{byteLength=36}},bufferViews=new[]{new{buffer=0,byteLength=36}},accessors=new[]{new{bufferView=0,componentType=5126,count=3,type="VEC3",min=new[]{0,0,0},max=new[]{2,2,0}}}};
    byte[] json=JsonSerializer.SerializeToUtf8Bytes(obj);int length=(json.Length+3)&~3;
    using var memory=new MemoryStream();using var writer=new BinaryWriter(memory);writer.Write(0x46546c67);writer.Write(2);writer.Write(28+length+bin.Length);writer.Write(length);writer.Write(0x4e4f534a);writer.Write(json);for(int i=json.Length;i<length;i++)writer.Write((byte)32);writer.Write(bin.Length);writer.Write(0x004e4942);writer.Write(bin);return memory.ToArray();
}
