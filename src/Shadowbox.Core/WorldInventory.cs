namespace Shadowbox.Core;

public sealed record InventoryFile(string Path, long Bytes, string Category);
public sealed record InventoryReport(int SchemaVersion, string WorldPath,
    DateTimeOffset ScannedAt, WorldMetadata? Metadata, long TotalBytes, IReadOnlyList<InventoryFile> Files,
    IReadOnlyList<string> Warnings);

/// <summary>唯讀檔案盤點；檔案數量並非遊戲內物件數量。</summary>
public static class WorldInventory
{
    public static InventoryReport Scan(string worldPath)
    {
        var root = Path.GetFullPath(worldPath);
        if (!File.Exists(Path.Combine(root, "level.dat")))
            throw new FileNotFoundException("世界資料夾內找不到 level.dat。");
        var files = new List<InventoryFile>();
        var warnings = new List<string>
        {
            "尚未解析區域檔案；箱子、告示牌、書與寵物數量未知。",
            "總大小是來源檔案大小，不是快照大小估計。掃描期間請關閉世界。"
        };
        WorldMetadata? metadata = null;
        try { metadata = WorldMetadata.Read(Path.Combine(root, "level.dat")); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            warnings.Add($"無法解析 level.dat：{ex.Message}");
        }
        Visit(root);
        files.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
        return new(2, root, DateTimeOffset.UtcNow, metadata, files.Sum(f => f.Bytes), files, warnings);

        void Visit(string directory)
        {
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    try
                    {
                        var relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                        var attributes = File.GetAttributes(entry);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            warnings.Add($"略過連結：{relative}");
                            continue;
                        }
                        if ((attributes & FileAttributes.Directory) != 0) Visit(entry);
                        else files.Add(new(relative, new FileInfo(entry).Length, Category(relative)));
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        warnings.Add($"無法讀取 {Path.GetRelativePath(root, entry)}：{ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                warnings.Add($"無法列出 {Path.GetRelativePath(root, directory)}：{ex.Message}");
            }
        }
    }

    private static string Category(string path)
    {
        var parts = path.Split('/');
        var parent = parts.Length > 1 ? parts[^2] : "";
        return (parent, Path.GetExtension(path)) switch
        {
            ("region", ".mca") => "terrain",
            ("entities", ".mca") => "entities",
            ("poi", ".mca") => "pointsOfInterest",
            ("stats", ".json") => "statistics",
            ("advancements", ".json") => "advancements",
            ("playerdata", ".dat") => "players",
            ("data", ".dat") when path.StartsWith("players/", StringComparison.Ordinal) => "players",
            _ when path == "level.dat" => "worldMetadata",
            _ => "other"
        };
    }
}
