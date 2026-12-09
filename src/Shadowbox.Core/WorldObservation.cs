using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shadowbox.Core;

/// <param name="HeadYaw">Where the head faces (degrees, like <paramref name="Yaw"/>); NaN when not recorded.</param>
public sealed record ObservedEntity(string Id, string Uuid, double X, double Y, double Z, float Yaw, float Pitch,
    float Width, float Height, float HeadYaw = float.NaN, string? Kind = null);
public sealed record ObservedBlockEntity(string Id, int X, int Y, int Z, string State);
public sealed record ObservedFluid(string Id, int X, int Y, int Z, double Height, int Amount, bool Source, double[]? Flow);

public sealed record WorldObservation(int SchemaVersion, string Dimension, long GameTick,
    int MinY, int MaxY, Corner[] Corners, int RequestedChunks, int LoadedChunks, int QueuedChunks,
    ObservedEntity[] Entities, ObservedBlockEntity[] BlockEntities, ObservedFluid[] Fluids)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static WorldObservation Read(string path, AreaSelection selection)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 128 * 1024 * 1024)
            throw new InvalidDataException("即時觀測檔超過 128 MiB。");
        var frame = JsonSerializer.Deserialize<WorldObservation>(stream, Json);
        if (frame is null || frame.SchemaVersion != 1 || frame.Entities is null || frame.BlockEntities is null || frame.Fluids is null)
            throw new InvalidDataException("即時觀測檔格式無效。");
        var dimension = selection.Dimension switch
        {
            "overworld" => "minecraft:overworld", "nether" => "minecraft:the_nether", _ => "minecraft:the_end"
        };
        if (frame.Dimension != dimension || frame.MinY != selection.Height.Min || frame.MaxY != selection.Height.Max ||
            frame.Corners is null || !frame.Corners.SequenceEqual(selection.Corners))
            throw new InvalidDataException("即時觀測的維度、四角順序和高度須與桌面選區一致。");
        return frame;
    }

    public bool SameFluids(WorldObservation other)
    {
        if (Fluids.Length != other.Fluids.Length) return false;
        for (int i = 0; i < Fluids.Length; i++)
        {
            var a = Fluids[i];
            var b = other.Fluids[i];
            if (a.Id != b.Id || a.X != b.X || a.Y != b.Y || a.Z != b.Z || a.Height != b.Height ||
                !(a.Flow ?? []).AsSpan().SequenceEqual(b.Flow ?? [])) return false;
        }
        return true;
    }

    public SavedWorldContents Apply(SavedWorldContents original, IReadOnlyList<SavedFluid>? unchangedFluids = null)
    {
        var entities = Entities.Select(e => new SceneEntity(e.Id, e.X, e.Y, e.Z, e.Yaw, e.Pitch, new JsonObject
        {
            ["Width"] = e.Width, ["Height"] = e.Height
        })).ToArray();
        var blocks = BlockEntities.Select(e => new SceneEntity(e.Id, e.X, e.Y, e.Z, 0, 0,
            new JsonObject { ["State"] = e.State })).ToArray();
        var fluids = unchangedFluids ?? Fluids.Select(f =>
        {
            var kind = f.Id switch
            {
                "minecraft:flowing_water" => "minecraft:water",
                "minecraft:flowing_lava" => "minecraft:lava",
                _ => f.Id
            };
            var flow = f.Flow is { Length: 3 } v ? v : null;
            return new SavedFluid(new Voxel(f.X, f.Y, f.Z, kind), kind, 0,
                flow?[0] ?? 0, flow?[1] ?? 0, flow?[2] ?? 0, f.Height);
        }).ToArray();
        return new(original.Scene with { Entities = entities, BlockEntities = blocks }, fluids, original.Terrain);
    }
}
