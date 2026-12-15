using Godot;
using Shadowbox.Core;
using System.Text.Json;

namespace Shadowbox.Viewer;

public partial class Main : Control
{
    private LineEdit _path = null!;
    private Button _scan = null!, _browse = null!, _export = null!;
    private Label _status = null!, _heading = null!;
    private RichTextLabel _details = null!;
    private FileDialog _folder = null!, _save = null!;
    private object? _report;
    private string _reportWorld = "";
    private readonly List<LineEdit> _coordinates = new();
    private OptionButton _dimension = null!;
    private CheckBox _fullHeight = null!;
    private LineEdit _minY = null!, _maxY = null!;
    private Button _areaScan = null!, _preview = null!, _demo = null!;
    private Button _contentsPreview = null!;
    private bool _busy;
    private string[] _modFiles=[];
    private Button _modsBrowse=null!;
    private Label _modsLabel=null!;
    private LineEdit _resource = null!;
    private FileDialog _resourceDialog = null!;
    private Button _resourceBrowse = null!;

    public override void _Ready()
    {
        var font = new SystemFont { FontNames = new[] { "Microsoft JhengHei", "Noto Sans CJK TC", "sans-serif" } };
        Theme = new Theme { DefaultFont = font, DefaultFontSize = 18 };
        var background = new ColorRect { Color = new Color("#111d24"), MouseFilter = MouseFilterEnum.Ignore };
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(background);
        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (var side in new[] { "left", "top", "right", "bottom" })
            margin.AddThemeConstantOverride("margin_" + side, 30);
        AddChild(margin);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 8);
        margin.AddChild(column);
        var title = new Label { Text = "Shadowbox   /   世界檔案室" };
        title.AddThemeFontSizeOverride("font_size", 32);
        column.AddChild(title);
        var subtitle = new HBoxContainer();
        column.AddChild(subtitle);
        subtitle.AddChild(new Label { Text = "桌面測試版 · 世界預覽與選區原況", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        subtitle.AddChild(new MemoryMeter { Name = "Memory" });
        column.AddChild(new HSeparator());
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        column.AddChild(row);
        _path = new LineEdit { PlaceholderText = "選擇含有 level.dat 的世界資料夾", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddChild(_path);
        _browse = new Button { Text = "選擇資料夾", CustomMinimumSize = new Vector2(140, 44) };
        row.AddChild(_browse);
        _scan = new Button { Text = "世界概覽", CustomMinimumSize = new Vector2(120, 44) };
        row.AddChild(_scan);
        AddAreaInputs(column);
        var resources=new HBoxContainer();column.AddChild(resources);
        resources.AddChild(new Label { Text="Minecraft 資源：" });
        _resource=new LineEdit { Name="ResourcePath",PlaceholderText="選擇對應版本的 Minecraft 客戶端 JAR",SizeFlagsHorizontal=SizeFlags.ExpandFill };resources.AddChild(_resource);
        _resourceBrowse=new Button { Text="選擇版本 JAR" };resources.AddChild(_resourceBrowse);
        _resourceDialog=new FileDialog { FileMode=FileDialog.FileModeEnum.OpenFile,Access=FileDialog.AccessEnum.Filesystem,UseNativeDialog=true,Filters=new[]{"*.jar,*.zip ; Minecraft 資源"} };AddChild(_resourceDialog);
        _resourceBrowse.Pressed+=()=>_resourceDialog.PopupCenteredRatio(0.8f);
        _resourceDialog.FileSelected+=path=>{_resource.Text=path;var config=new ConfigFile();config.SetValue("resources","path",path);config.Save("user://resources.cfg");};
        var modsRow=new HBoxContainer();column.AddChild(modsRow);
        _modsBrowse=new Button { Text="加入模組／資源包" };modsRow.AddChild(_modsBrowse);
        var clearMods=new Button { Text="清除" };modsRow.AddChild(clearMods);
        _modsLabel=new Label { Text="未加入模組；後加入的資源優先",SizeFlagsHorizontal=SizeFlags.ExpandFill };modsRow.AddChild(_modsLabel);
        var modsDialog=new FileDialog { FileMode=FileDialog.FileModeEnum.OpenFiles,Access=FileDialog.AccessEnum.Filesystem,UseNativeDialog=true,Filters=new[]{"*.jar,*.zip ; 模組／資源包"} };AddChild(modsDialog);
        _modsBrowse.Pressed+=()=>modsDialog.PopupCenteredRatio(0.8f);
        modsDialog.FilesSelected+=files=>{_modFiles=_modFiles.Concat(files).Distinct().ToArray();_modsLabel.Text=$"已加入 {_modFiles.Length} 個檔案（後加入優先）";};
        clearMods.Pressed+=()=>{if(_busy)return;_modFiles=[];_modsLabel.Text="未加入模組；後加入的資源優先";};
        var settings=new ConfigFile();
        if(settings.Load("user://resources.cfg")==Error.Ok)_resource.Text=settings.GetValue("resources","path","").AsString();
        if(!System.IO.File.Exists(_resource.Text))
        {
            var appData=OS.GetEnvironment("APPDATA");
            var minecraft=string.IsNullOrEmpty(appData)?System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),".minecraft"):System.IO.Path.Combine(appData,".minecraft");
            var candidate=System.IO.Path.Combine(minecraft,"versions","1.21.8","1.21.8.jar");
            if(System.IO.File.Exists(candidate))_resource.Text=candidate;
        }
        _status = new Label { Text = "準備就緒 · 請先關閉 Minecraft 中的世界，再讀取存檔。", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        column.AddChild(_status);
        _heading = new Label { Text = "你的第一個世界" };
        _heading.AddThemeFontSizeOverride("font_size", 26);
        column.AddChild(_heading);
        _details = new RichTextLabel
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 110),   // the steps must stay readable in the default 780-pixel window
            SelectionEnabled = true,
            Text = "選好世界和範圍後，按「選區原況」回到你的基地（日夜、生物、箱子、天氣都在這裡）。\n" +
                "1. 關閉遊戲裡的這個世界，按「選擇資料夾」選有 level.dat 的世界（ZIP 先解壓縮）。\n" +
                "2. 「Minecraft 資源」選 1.21.8 客戶端 JAR（.minecraft\\versions\\1.21.8\\1.21.8.jar）。\n" +
                "3. 按「以玩家最後位置為中心」或「以世界出生點為中心」，或自己輸入四角 X、Z。\n" +
                "其他功能：「統計選區」列出方塊種類與數量並可匯出 JSON；「產生 3D」只看方塊材質和模型；「指定區域範例」開啟內建的小範例。"
        };
        column.AddChild(_details);
        var bottom = new HBoxContainer();
        column.AddChild(bottom);
        bottom.AddChild(new Label { Text = "存檔唯讀 · 本機處理", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _export = new Button { Text = "匯出 JSON 報告", Disabled = true, CustomMinimumSize = new Vector2(180, 44) };
        bottom.AddChild(_export);
        var footer = new Label
        {
            Text = "NOT AN OFFICIAL MINECRAFT PRODUCT. NOT APPROVED BY OR ASSOCIATED WITH MOJANG OR MICROSOFT.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        footer.AddThemeFontSizeOverride("font_size", 12);
        column.AddChild(footer);
        _folder = new FileDialog { FileMode = FileDialog.FileModeEnum.OpenDir, Access = FileDialog.AccessEnum.Filesystem, Title = "選擇世界資料夾", UseNativeDialog = true };
        AddChild(_folder);
        _save = new FileDialog { FileMode = FileDialog.FileModeEnum.SaveFile, Access = FileDialog.AccessEnum.Filesystem, Title = "將報告另存至世界資料夾外", UseNativeDialog = true, Filters = new[] { "*.json ; JSON 報告" } };
        AddChild(_save);
        _browse.Pressed += () => _folder.PopupCenteredRatio(0.8f);
        _folder.DirSelected += path => { _path.Text = path; _status.Text = "已選取世界。決定範圍後按「選區原況」。"; };
        var openCapture=new Button { Text="開啟遊戲擷取檔" };bottom.AddChild(openCapture);
        var captureDialog=new FileDialog { FileMode=FileDialog.FileModeEnum.OpenFile,Access=FileDialog.AccessEnum.Filesystem,UseNativeDialog=true,Filters=new[]{"*.shadowbox, *.guju ; 遊戲擷取檔"} };AddChild(captureDialog);
        openCapture.Pressed+=()=>captureDialog.PopupCenteredRatio(0.8f);
        captureDialog.FileSelected+=path=>
        {
            VoxelPreview? preview=null;
            try {var captured=CaptureArchive.Read(path);preview=new VoxelPreview();AddChild(preview);preview.OpenCapture(captured);_heading.Text="擷取報告";_details.Text=$"Minecraft {captured.Manifest.Source.MinecraftVersion} · {captured.Manifest.Source.Loader}\n擷取幀數：{captured.Manifest.FrameCount}\n目標取樣率：{captured.Manifest.RequestedFps:0.##} FPS · 實際：{captured.Manifest.ActualSamplesPerSecond:0.##} 幀／秒\n\n"+string.Join("\n",captured.Manifest.Coverage.Warnings)+"\n\n各渲染器輸出頂點：\n"+string.Join("\n",(captured.Manifest.VertexContributions??new Dictionary<string,long>()).Where(p=>p.Value>0).Select(p=>$"{p.Key}：{p.Value:N0}"));}
            catch(Exception ex){preview?.QueueFree();_status.Text="擷取檔讀取失敗："+ex.Message;}
        };
        _scan.Pressed += Scan;
        _path.TextSubmitted += _ => ScanArea();
        _export.Pressed += () => { _save.CurrentFile = "shadowbox-report.json"; _save.PopupCenteredRatio(0.8f); };
        _save.FileSelected += Export;
    }

    private void AddAreaInputs(VBoxContainer column)
    {
        var settings = new HBoxContainer();
        settings.AddThemeConstantOverride("separation", 14);
        column.AddChild(settings);
        settings.AddChild(new Label { Text = "保存範圍" });
        _dimension = new OptionButton();
        foreach (var name in new[] { "主世界", "地獄", "終界" }) _dimension.AddItem(name);
        settings.AddChild(_dimension);
        _fullHeight = new CheckBox { Text = "全高度", ButtonPressed = true };
        settings.AddChild(_fullHeight);
        settings.AddChild(new Label { Text = "自訂 Y：" });
        _minY = new LineEdit { Text = "-64", CustomMinimumSize = new Vector2(85, 0), Editable = false };
        _maxY = new LineEdit { Text = "319", CustomMinimumSize = new Vector2(85, 0), Editable = false };
        settings.AddChild(_minY);
        settings.AddChild(new Label { Text = "至" });
        settings.AddChild(_maxY);
        _fullHeight.Toggled += full => { _minY.Editable = _maxY.Editable = !full && !_busy; };
        var corners = new HBoxContainer();
        corners.AddThemeConstantOverride("separation", 10);
        column.AddChild(corners);
        int[] defaults = { 0, 30, 30, 30, 30, 0, 0, 0 };
        for (int i=0; i<4; i++)
        {
            var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            corners.AddChild(box);
            box.AddChild(new Label { Text = $"角 {i+1}    X / Z" });
            var row = new HBoxContainer(); box.AddChild(row);
            for (int j=0; j<2; j++)
            {
                var field = new LineEdit { Text = defaults[i*2+j].ToString(), SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(90, 0) };
                _coordinates.Add(field); row.AddChild(field);
            }
        }
        // Most players do not know their base's coordinates without opening the game: centre on where they last stood.
        var centre = new HBoxContainer(); centre.AddThemeConstantOverride("separation", 10); column.AddChild(centre);
        var fromPlayer = new Button { Text = "以玩家最後位置為中心", TooltipText = "單人世界：讀取存檔裡玩家最後站的位置，填入四角。" };
        centre.AddChild(fromPlayer);
        var fromSpawn = new Button { Text = "以世界出生點為中心", TooltipText = "用世界出生點填入四角；伺服器世界沒有單一玩家的位置時可以用這個。" };
        centre.AddChild(fromSpawn);
        centre.AddChild(new Label { Text = "半徑" });
        _radius = new LineEdit { Text = "64", CustomMinimumSize = new Vector2(80, 0) };
        centre.AddChild(_radius);
        centre.AddChild(new Label { Text = "格" });
        _estimate = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true, MouseFilter = MouseFilterEnum.Pass };
        centre.AddChild(_estimate);
        fromPlayer.Pressed += () => Centre(true);
        fromSpawn.Pressed += () => Centre(false);
        foreach (var field in _coordinates) field.TextChanged += _ => UpdateEstimate();
        _fullHeight.Toggled += _ => UpdateEstimate();
        _minY.TextChanged += _ => UpdateEstimate();
        _maxY.TextChanged += _ => UpdateEstimate();
        UpdateEstimate();
        var action = new HBoxContainer(); column.AddChild(action);
        action.AddChild(new Label { Text = "四角依繞行順序輸入，包含邊界；全高度：主世界 -64～319，其他 0～255。", AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _areaScan = new Button { Text = "統計選區", CustomMinimumSize = new Vector2(140, 44) };
        action.AddChild(_areaScan);
        _areaScan.Pressed += ScanArea;
        _preview = new Button { Text = "產生 3D", CustomMinimumSize = new Vector2(120,44) };
        action.AddChild(_preview); _preview.Pressed += ()=>Preview(false);
        _demo = new Button { Text = "指定區域範例" }; action.AddChild(_demo);
        _demo.Pressed += ()=>Preview(true);

        _contentsPreview = new Button { Text = "選區原況" };
        action.AddChild(_contentsPreview);
        _contentsPreview.Pressed += PreviewContents;
    }

    private LineEdit _radius = null!;
    private Label _estimate = null!;

    /// <summary>Fills the four corners with a square around the player's last position (single player) or the world spawn.</summary>
    private void Centre(bool player)
    {
        if (_busy) return;
        var level = System.IO.Path.Combine(_path.Text.Trim().Trim('"'), "level.dat");
        if (!System.IO.File.Exists(level)) { _status.Text = "請先選擇世界資料夾（裡面要有 level.dat）。"; return; }
        if (!int.TryParse(_radius.Text.Trim(), out var radius) || radius < 1 || radius > 2000) { _status.Text = "半徑請輸入 1～2000 的整數。"; return; }
        WorldMetadata meta;
        try { meta = WorldMetadata.Read(level); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { _status.Text = "讀不到世界資訊：" + ex.Message; return; }
        int x, z;
        string where;
        if (player)
        {
            if (meta.PlayerPosition is not { } pos)
            {
                _status.Text = "這個存檔裡沒有玩家位置：伺服器世界的玩家資料不存在 level.dat 裡。" +
                    (meta.Spawn is { } s ? $"可以改按「以世界出生點為中心」（出生點 X {s.X}、Z {s.Z}）。" : "請自己輸入四角座標。");
                return;
            }
            x = (int)Math.Floor(pos.X); z = (int)Math.Floor(pos.Z);
            int dimension = meta.PlayerDimension switch { "minecraft:the_nether" => 1, "minecraft:the_end" => 2, _ => 0 };
            _dimension.Selected = dimension;
            where = $"玩家最後的位置（{_dimension.GetItemText(dimension)} X {x}、Z {z}）";
        }
        else
        {
            if (meta.Spawn is not { } spawn) { _status.Text = "這個存檔裡沒有世界出生點，請自己輸入四角座標。"; return; }
            (x, z) = spawn;
            _dimension.Selected = 0;
            where = $"世界出生點（X {x}、Z {z}）";
        }
        var corners = AreaSelection.Square(x, z, radius);
        for (int i = 0; i < 4; i++) { _coordinates[i * 2].Text = corners[i].X.ToString(); _coordinates[i * 2 + 1].Text = corners[i].Z.ToString(); }
        UpdateEstimate();
        _status.Text = $"已用{where}為中心、半徑 {radius} 格填入四角。按「選區原況」開啟。";
    }

    /// <summary>Chunks the selection reads and a rough memory figure, so a too-large area is noticed before loading.</summary>
    private void UpdateEstimate()
    {
        if (_estimate is null) return;
        AreaSelection selection;
        try { selection = ReadSelection(); }
        catch (ArgumentException) { _estimate.Text = ""; return; }
        long chunks = selection.ChunkCount;
        int megabytes = AreaSelection.EstimatedMegabytes(chunks, selection.HeightFraction);
        bool large = megabytes > 1024;
        string amount = megabytes > 1024 ? $"{megabytes / 1024.0:0.0} GB" : $"{megabytes:N0} MB";
        // One short line, so it never wraps and pushes the page down; the details are in the tooltip.
        _estimate.Text = $"{chunks:N0} 區塊，開啟後整個程式約 {amount}" + (large ? "，建議縮小範圍" : "");
        _estimate.TooltipText = "整個程式的總量（不是另外再加的量）。粗估播放伺服器錄製時的記憶體，依實測推算" + (selection.FullHeight ? "（全高度）" : "（已按所選高度縮小）") +
            "。載入時的短暫高峰會更高。" + (large ? "\n估計超過 1 GB：載入會很慢，電腦記憶體不夠時可能卡住。" : "");
        _estimate.Modulate = large ? new Color("ffb36b") : Colors.White;
    }

    private void SetAreaEnabled(bool enabled)
    {
        _preview.Disabled = _demo.Disabled = _contentsPreview.Disabled = !enabled;
        _resource.Editable=enabled;_resourceBrowse.Disabled=_modsBrowse.Disabled=!enabled;
        _areaScan.Disabled = _dimension.Disabled = _fullHeight.Disabled = !enabled;
        foreach (var field in _coordinates) field.Editable = enabled;
        _minY.Editable = _maxY.Editable = enabled && !_fullHeight.ButtonPressed;
    }

    private AreaSelection ReadSelection()
    {
            int Parse(LineEdit field) => int.TryParse(field.Text.Trim(), out var value) ? value : throw new ArgumentException("座標必須是整數（可使用負數）。");
            var corners = Enumerable.Range(0, 4).Select(i => new Shadowbox.Core.Corner(Parse(_coordinates[i*2]), Parse(_coordinates[i*2+1]))).ToArray();
            var selection = new AreaSelection(new[] { "overworld", "nether", "end" }[_dimension.Selected], corners, _fullHeight.ButtonPressed,
                _fullHeight.ButtonPressed ? 0 : Parse(_minY), _fullHeight.ButtonPressed ? 0 : Parse(_maxY));
            selection.Validate();
            return selection;
    }
    private async void PreviewContents()
    {
        if (_busy) return;
        VoxelPreview? window = null;
        try
        {
            var selection = ReadSelection();
            var path = _path.Text.Trim().Trim('"');
            _busy = true;
            SetAreaEnabled(false);
            _scan.Disabled = _browse.Disabled = true;
            _path.Editable = false;
            _status.Text = $"正在唯讀載入選區的方塊、生物與液體（約 {selection.ChunkCount:N0} 個區塊）…";
            var contents = await Task.Run(() => SavedWorldContents.Read(path, selection));
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            window = new VoxelPreview();
            AddChild(window);
            var resources = _resource.Text.Trim().Trim('"');
            window.OpenSavedContents(contents, System.IO.File.Exists(resources) ? resources : null, _modFiles);
            _status.Text = "選區原況已開啟 · 原世界唯讀。";
        }
        catch (Exception ex)
        {
            window?.QueueFree();
            if (IsInstanceValid(this)) _status.Text = "無法開啟選區原況：" + ex.Message;
        }
        finally
        {
            _busy = false;
            if (IsInstanceValid(this) && IsInsideTree())
            {
                SetAreaEnabled(true);
                _scan.Disabled = _browse.Disabled = false;
                _path.Editable = true;
            }
        }
    }

    private async void Preview(bool demo)
    {
        if(_busy)return;
        try
        {
            var selection=demo?VoxelPreview.DemoSelection:ReadSelection(); var path=_path.Text.Trim().Trim('"');
            var jar=_resource.Text.Trim().Trim('"');
            if(!System.IO.File.Exists(jar))throw new IOException("請先選擇對應版本的 Minecraft 客戶端 JAR；程式不內置原版素材。");
            _busy=true; SetAreaEnabled(false);_scan.Disabled=_browse.Disabled=true;_path.Editable=false;
            _status.Text="正在讀取材質、方塊模型並產生 3D… 大範圍可能耗用大量記憶體。";
            VoxelScene scene;
            if(demo)
            {
                var data=Godot.FileAccess.GetFileAsBytes("res://demo/area-0-30.json.gz");
                scene=await Task.Run(()=>{using var memory=new System.IO.MemoryStream(data);using var gzip=new System.IO.Compression.GZipStream(memory,System.IO.Compression.CompressionMode.Decompress);return JsonSerializer.Deserialize<VoxelScene>(gzip)??throw new IOException("範例資料無效。");});
            }
            else scene=await Task.Run(()=>VoxelScene.Read(path,selection));
            if(!IsInsideTree())return;
            var window=new VoxelPreview();AddChild(window);
            TexturedResult result;
            try { result=window.OpenTextured(scene,jar,_modFiles); }
            catch { window.QueueFree();throw; }
            _status.Text=$"3D 已開啟：{scene.Blocks.Count:N0} 方塊；佔位 {result.FallbackBlocks}；未知 {scene.Report.SelectedVolume-scene.Report.CountedBlocks:N0} 格。";
            if(result.Warnings.Count>0){_heading.Text="3D 讀取說明";_details.Text=string.Join("\n",result.Warnings);}
        }
        catch(Exception ex) { _status.Text="3D 無法產生："+ex.Message; }
        finally
        {
            _busy=false;
            if(IsInsideTree()){SetAreaEnabled(true);_scan.Disabled=_browse.Disabled=false;_path.Editable=true;}
        }
    }

    private async void ScanArea()
    {
        if (_busy) return;
        AreaSelection selection;
        try
        {
            selection = ReadSelection();
        }
        catch (Exception ex) { _status.Text = ex.Message; return; }
        _busy = true; SetAreaEnabled(false);
        _scan.Disabled = _browse.Disabled = _export.Disabled = true;
        _path.Editable = false; _report = null;
        _heading.Text = "正在統計選區…";
        _status.Text = "正在讀取範圍內區塊，視窗仍可操作。";
        _details.Text = "";
        var path = _path.Text.Trim().Trim('"');
        try
        {
            var report = await Task.Run(() => AreaInventory.Scan(path, selection));
            if (!IsInsideTree()) return;
            _report = report; _reportWorld = report.WorldPath;
            _heading.Text = "選區統計結果";
            var air = report.Blocks.Where(p => p.Key is "minecraft:air" or "minecraft:cave_air" or "minecraft:void_air").Sum(p => p.Value);
            var lines = new List<string>
            {
                $"維度：{selection.Dimension}    Y：{selection.Height.Min} ～ {selection.Height.Max}",
                "四角：" + string.Join(" → ", selection.Corners.Select(c => $"({c.X}, {c.Z})")),
                $"選區：{report.SelectedColumns:N0} 柱，{report.SelectedVolume:N0} 格；已辨識 {report.CountedBlocks:N0} 格，未知 {report.SelectedVolume-report.CountedBlocks:N0} 格",
                $"非空氣：{report.CountedBlocks-air:N0}    空氣：{air:N0}    方塊 ID：{report.Blocks.Count:N0} 種",
                $"區塊：成功 {report.ReadChunks} ／ 缺少 {report.MissingChunks} ／ 失敗 {report.FailedChunks} （共 {report.RequestedChunks}）",
                "", "方塊種類（數量由多至少）"
            };
            foreach (var pair in report.Blocks.OrderByDescending(p => p.Value).ThenBy(p => p.Key)) lines.Add($"{pair.Key}    {pair.Value:N0}");
            lines.Add("\n方塊實體（不含物品內容）");
            foreach (var pair in report.BlockEntities.OrderByDescending(p => p.Value)) lines.Add($"{pair.Key}    {pair.Value:N0}");
            if (report.BlockEntities.Count == 0) lines.Add("已讀取區塊中沒有找到範圍內的方塊實體。");
            lines.Add("\n讀取說明"); lines.AddRange(report.Warnings);
            _details.Text = string.Join("\n", lines);
            _status.Text = report.CountedBlocks == report.SelectedVolume && report.FailedChunks == 0 ? "統計完成 · 可匯出包含四角設定的 JSON。" : "統計完成，但有未知資料；請查看區塊覆蓋與讀取說明。";
            _export.Disabled = false;
        }
        catch (Exception ex) { _heading.Text = "無法統計選區"; _details.Text = ex.Message; _status.Text = "請檢查世界資料夾、維度和座標。"; }
        finally
        {
            _busy = false;
            if (IsInsideTree()) { SetAreaEnabled(true); _scan.Disabled = _browse.Disabled = false; _path.Editable = true; }
        }
    }

    private async void Scan()
    {
        if (_busy) return;
        var path = _path.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path)) { _status.Text = "請先選擇世界資料夾。"; return; }
        _busy = true;
        _scan.Disabled = _browse.Disabled = true;
        _path.Editable = false;
        _export.Disabled = true;
        _report = null;
        SetAreaEnabled(false);
        _heading.Text = "正在讀取…";
        _details.Text = "";
        _status.Text = "正在盤點檔案，較大的世界可能需要一些時間…";
        try
        {
            var report = await Task.Run(() => WorldInventory.Scan(path));
            if (!IsInsideTree()) return;
            _report = report;
            _reportWorld = report.WorldPath;
            var m = report.Metadata;
            _heading.Text = m?.Name ?? "世界資訊無法讀取";
            var lines = new List<string>
            {
                $"版本：{m?.VersionName ?? "未知"}     DataVersion：{m?.DataVersion?.ToString() ?? "未知"}",
                $"最後遊玩（本機時間）：{m?.LastPlayed?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "未知"}",
                $"遊戲累計時間：{m?.Time?.ToString("N0") ?? "未知"} ticks     日夜時間：{m?.DayTime?.ToString("N0") ?? "未知"} ticks",
                $"下雨：{Flag(m?.Raining)}     雷暴：{Flag(m?.Thundering)}",
                "",
                $"來源大小：{report.TotalBytes / 1048576d:N1} MiB     檔案：{report.Files.Count:N0}",
                "（包含資料夾內所有維度與子資料夾）", ""
            };
            var names = new Dictionary<string, string> { ["terrain"] = "地形區域", ["entities"] = "實體區域", ["pointsOfInterest"] = "興趣點", ["players"] = "玩家資料", ["statistics"] = "統計資料", ["advancements"] = "進度資料", ["worldMetadata"] = "世界資訊", ["other"] = "其他檔案" };
            foreach (var g in report.Files.GroupBy(f => f.Category).OrderBy(g => g.Key))
                lines.Add($"{names.GetValueOrDefault(g.Key, g.Key)}    {g.Count():N0} 個檔案    {g.Sum(f => f.Bytes) / 1048576d:N1} MiB");
            lines.Add("\n讀取說明");
            lines.AddRange(report.Warnings);
            _details.Text = string.Join("\n", lines);
            _status.Text = m is null ? "檔案盤點完成，但世界資訊無法解析；請查看下方說明。" : "讀取完成 · 原始存檔未修改。";
            _export.Disabled = false;
        }
        catch (Exception ex)
        {
            _heading.Text = "無法開啟這個世界";
            _details.Text = "請確認選取的是包含 level.dat 的資料夾，而不是 ZIP 檔案，且你有權限讀取。\n\n" + ex.Message;
            _status.Text = "讀取失敗 · 請重新選擇資料夾。";
        }
        finally
        {
            _busy = false;
            _scan.Disabled = _browse.Disabled = false;
            _path.Editable = true;
            SetAreaEnabled(true);
        }
    }

    private void Export(string path)
    {
        if (_report is null) return;
        try
        {
            var destination = System.IO.Path.GetFullPath(path);
            var root = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(_reportWorld));
            if (destination.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                destination.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("請將報告存到原始世界資料夾外。");
            // Reject link/junction aliases that could redirect writes into a source world.
            for (var parent = new System.IO.DirectoryInfo(System.IO.Path.GetDirectoryName(destination)!); parent != null; parent = parent.Parent)
                if ((parent.Attributes & System.IO.FileAttributes.ReparsePoint) != 0)
                    throw new IOException("請選擇不經過符號連結或接合點的儲存路徑。");
            if (System.IO.File.Exists(destination) && (System.IO.File.GetAttributes(destination) & System.IO.FileAttributes.ReparsePoint) != 0)
                throw new IOException("無法將報告寫入連結檔案。");
            var json = JsonSerializer.Serialize(_report, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            System.IO.File.WriteAllText(destination, json);
            _status.Text = "報告已儲存：" + destination;
        }
        catch (Exception ex) { _status.Text = "匯出失敗：" + ex.Message; }
    }

    private static string Flag(bool? value) => value is null ? "未知" : value.Value ? "是" : "否";
}
