using System.Text.Json;
using Shadowbox.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args.Length == 1 && args[0] is "--help" or "-h")
{
    Usage();
    return 0;
}
if (args.Length is < 1 or > 2 || (args.Length == 2 && args[1] != "--json"))
{
    Usage();
    return 1;
}
try
{
    var report = WorldInventory.Scan(args[0]);
    if (args.Length == 2)
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        }));
    else
    {
        Console.WriteLine($"{ShadowboxInfo.Name} v{ShadowboxInfo.Version} — 存檔盤點");
        Console.WriteLine($"世界：{report.WorldPath}");
        if (report.Metadata is { } metadata)
        {
            Console.WriteLine($"名稱：{metadata.Name ?? "未知"}；版本：{metadata.VersionName ?? "未知"}");
            Console.WriteLine($"遊戲時間：{metadata.Time?.ToString() ?? "未知"} ticks；日夜時間：{metadata.DayTime?.ToString() ?? "未知"} ticks");
            Console.WriteLine($"最後遊玩：{metadata.LastPlayed?.ToString("O") ?? "未知"}");
        }
        Console.WriteLine($"檔案：{report.Files.Count}；來源大小：{report.TotalBytes:N0} bytes");
        foreach (var group in report.Files.GroupBy(f => f.Category).OrderBy(g => g.Key))
            Console.WriteLine($"  {group.Key}: {group.Count()} 個檔案，{group.Sum(f => f.Bytes):N0} bytes");
        foreach (var warning in report.Warnings) Console.WriteLine($"注意：{warning}");
    }
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
{
    Console.Error.WriteLine($"無法盤點世界：{ex.Message}");
    return 2;
}
static void Usage() => Console.WriteLine("用法：shadowbox <世界資料夾路徑> [--json]\n唯讀盤點來源檔案；--json 將報告輸出至標準輸出。");
