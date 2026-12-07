using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
namespace Shadowbox.Core;

public sealed record CaptureSource(string MinecraftVersion,string Loader,IReadOnlyDictionary<string,string> Mods);
public sealed record CaptureCoverage(bool Complete,IReadOnlyList<string> Warnings);
public sealed record CaptureManifest(int SchemaVersion,CaptureSource Source,AreaSelection Selection,string Scene,CaptureCoverage Coverage,int FrameCount=1,float FrameIntervalSeconds=0,IReadOnlyDictionary<string,long>? VertexContributions=null,float RequestedFps=0,float ActualSamplesPerSecond=0,float[]? SampleTimesSeconds=null);
public sealed record CapturedScene(CaptureManifest Manifest,byte[] Glb);

/// <summary>Self-contained geometry captured by the running game; never executes archive content.</summary>
public static class CaptureArchive
{
    public static CapturedScene Read(string path)
    {
        using var zip=ZipFile.OpenRead(path);
        if(zip.Entries.GroupBy(e=>e.FullName,StringComparer.Ordinal).Any(g=>g.Count()>1))throw new InvalidDataException("擷取檔包含重複項目。");
        var manifestEntry=zip.GetEntry("manifest.json")??throw new InvalidDataException("缺少 manifest.json。");
        if(manifestEntry.Length>1024*1024)throw new InvalidDataException("擷取資訊過大。");
        using var json=manifestEntry.Open();
        var manifest=JsonSerializer.Deserialize<CaptureManifest>(json,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("擷取資訊無效。");
        if(manifest.SchemaVersion!=1 || manifest.Scene!="scene.glb" || manifest.Source is null || manifest.Coverage?.Warnings is null || manifest.Selection?.Corners is null)throw new InvalidDataException("擷取格式版本或必要欄位無效。");
        manifest.Selection.Validate();
        if(manifest.FrameCount<1 || !float.IsFinite(manifest.FrameIntervalSeconds) || manifest.FrameIntervalSeconds<0 || !float.IsFinite(manifest.RequestedFps) || manifest.RequestedFps<0 || !float.IsFinite(manifest.ActualSamplesPerSecond) || manifest.ActualSamplesPerSecond<0)throw new InvalidDataException("擷取時間資訊無效。");
        if(manifest.SampleTimesSeconds is {} times)
        {
            if(times.Length!=manifest.FrameCount || times.Length==0 || times[0]!=0 || times.Any(t=>!float.IsFinite(t)||t<0) || times.Zip(times.Skip(1)).Any(p=>p.First>=p.Second))throw new InvalidDataException("擷取幀時間必須從零開始並依序遞增。");
        }
        var scene=zip.GetEntry("scene.glb")??throw new InvalidDataException("缺少 scene.glb。");
        if(scene.Length>Array.MaxLength)throw new InvalidDataException("擷取模型超過桌面版容量上限。");
        using var input=scene.Open();
        var bytes=GC.AllocateUninitializedArray<byte>((int)scene.Length);
        input.ReadExactly(bytes);
        if(input.ReadByte()!=-1)throw new InvalidDataException("擷取模型長度不符。");
        ValidateGlb(bytes);return new(manifest,bytes);
    }
    public static void ValidateGlb(byte[] data)
    {
        if(data.Length<20 || BinaryPrimitives.ReadUInt32LittleEndian(data)!=0x46546c67 || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4))!=2 || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8))!=data.Length)throw new InvalidDataException("無效的 GLB 2.0 檔案。");
        uint length=BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12));
        if(length>data.Length-20 || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16))!=0x4e4f534a)throw new InvalidDataException("GLB JSON 區段無效。");
        using var document=JsonDocument.Parse(data.AsMemory(20,(int)length));
        foreach(var name in new[]{"buffers","images"})
            if(document.RootElement.TryGetProperty(name,out var values))foreach(var value in values.EnumerateArray())
                if(value.TryGetProperty("uri",out _))throw new InvalidDataException("擷取檔必須內嵌全部材質與緩衝資料，不能引用外部檔案。");
    }
}
