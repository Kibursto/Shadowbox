using Godot;
namespace Shadowbox.Viewer;

/// <summary>Where the program's memory is, in megabytes.</summary>
/// <param name="Total">Physical memory the whole process holds (what the task manager shows).</param>
/// <param name="Managed">.NET heap in use.</param>
/// <param name="ManagedReserved">.NET heap kept from the system, including space freed but not yet returned.</param>
/// <param name="Engine">Godot's own allocations.</param>
/// <param name="Meshes">Vertex and index buffers held by the renderer.</param>
/// <param name="Textures">Textures held by the renderer.</param>
public readonly record struct MemorySample(double Total, double Managed, double ManagedReserved, double Engine, double Meshes, double Textures)
{
    private static readonly System.Diagnostics.Process Self = System.Diagnostics.Process.GetCurrentProcess();
    /// <summary>The project's memory target (docs/design.md §7.5).</summary>
    public const double TargetMegabytes = 1024;

    public static MemorySample Take()
    {
        const double mb = 1048576;
        Self.Refresh();
        return new(Self.WorkingSet64 / mb, GC.GetTotalMemory(false) / mb, GC.GetGCMemoryInfo().TotalCommittedBytes / mb,
            OS.GetStaticMemoryUsage() / mb, RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.BufferMemUsed) / mb,
            RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TextureMemUsed) / mb);
    }

    public string Summary => $"記憶體 {Total:N0} MB";
    public string Details =>
        $"整個程式佔用的實體記憶體：{Total:N0} MB（目標低於 {TargetMegabytes:N0} MB）\n" +
        $"・.NET 資料（世界、推算）：使用中 {Managed:N0} MB，向系統保留 {ManagedReserved:N0} MB\n" +
        $"・Godot 引擎：{Engine:N0} MB\n" +
        $"・網格：{Meshes:N0} MB\n" +
        $"・貼圖：{Textures:N0} MB\n" +
        "其餘是顯示驅動和程式本身。網格和貼圖在有顯示卡的電腦上主要放在顯示記憶體。\n" +
        "點一下：立刻回收已經不用的記憶體。";
}

/// <summary>Shows the program's memory use, refreshed once a second. Hover for the breakdown; click to collect garbage now.</summary>
public partial class MemoryMeter : Button
{
    public MemorySample Last { get; private set; }

    public override void _Ready()
    {
        Flat = true;
        FocusMode = FocusModeEnum.None;
        var timer = new Godot.Timer { WaitTime = 1, Autostart = true };
        AddChild(timer);
        timer.Timeout += Refresh;
        Pressed += () => { VoxelPreview.TrimMemory(); Refresh(); };
        Refresh();
    }

    public void Refresh()
    {
        Last = MemorySample.Take();
        Text = Last.Summary;
        TooltipText = Last.Details;
        if (Last.Total > MemorySample.TargetMegabytes) AddThemeColorOverride("font_color", new Color("#ff9d7a"));
        else RemoveThemeColorOverride("font_color");
    }
}
