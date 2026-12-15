using fNbt;

namespace Shadowbox.Core;

public sealed record WorldMetadata(string? Name, string? VersionName, int? DataVersion,
    long? Time, long? DayTime, DateTimeOffset? LastPlayed, bool? Raining, bool? Thundering)
{
    /// <summary>Where the single-player player last stood (Data.Player.Pos); null for server worlds, which keep players in playerdata.</summary>
    public (double X, double Y, double Z)? PlayerPosition { get; init; }
    /// <summary>The single-player player's dimension, e.g. "minecraft:overworld".</summary>
    public string? PlayerDimension { get; init; }
    /// <summary>The world spawn (SpawnX/SpawnZ), when present.</summary>
    public (int X, int Z)? Spawn { get; init; }

    public static WorldMetadata Read(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("level.dat 是連結，已略過。");
        try
        {
            var file = new NbtFile(new NbtOptions
            {
                Flavor = NbtFlavor.Java,
                MaxAllocation = 64 * 1024 * 1024,
                ValidateOnRead = true
            });
            using var input = File.OpenRead(path);
            file.LoadFromStream(input, NbtCompression.AutoDetect);
            var data = file.RootTag["Data"] as NbtCompound
                ?? throw new InvalidDataException("缺少 Data compound。");
            var version = data["Version"] as NbtCompound;
            var lastPlayed = (data["LastPlayed"] as NbtLong)?.Value;
            DateTimeOffset? date = null;
            if (lastPlayed is { } milliseconds)
            {
                try { date = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds); }
                catch (ArgumentOutOfRangeException ex)
                {
                    throw new InvalidDataException("LastPlayed 超出可表示的日期範圍。", ex);
                }
            }
            (double, double, double)? player = null;
            string? playerDimension = null;
            if (data["Player"] is NbtCompound p)
            {
                if (p["Pos"] is NbtList { Count: 3 } pos && pos.All(t => t is NbtDouble))
                    player = (pos[0].DoubleValue, pos[1].DoubleValue, pos[2].DoubleValue);
                playerDimension = (p["Dimension"] as NbtString)?.Value;
            }
            (int, int)? spawn = data["SpawnX"] is NbtInt sx && data["SpawnZ"] is NbtInt sz ? (sx.Value, sz.Value) : null;
            return new WorldMetadata(
                (data["LevelName"] as NbtString)?.Value,
                (version?["Name"] as NbtString)?.Value,
                (data["DataVersion"] as NbtInt)?.Value,
                (data["Time"] as NbtLong)?.Value,
                (data["DayTime"] as NbtLong)?.Value,
                date,
                data["raining"] is NbtByte rain ? rain.Value != 0 : null,
                data["thundering"] is NbtByte thunder ? thunder.Value != 0 : null)
            { PlayerPosition = player, PlayerDimension = playerDimension, Spawn = spawn };
        }
        catch (NbtFormatException ex)
        {
            throw new InvalidDataException($"NBT 格式錯誤：{ex.Message}", ex);
        }
    }
}
