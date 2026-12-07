using Godot;
using Shadowbox.Core;
namespace Shadowbox.Viewer;

public partial class VoxelPreview : Window
{
    private Camera3D _camera = null!;
    private Vector3 _target, _surfaceTarget, _wholeTarget;
    private float _yaw = 0.7f, _pitch = 0.65f, _distance, _surfaceDistance, _wholeDistance;
    private MeshInstance3D _model = null!;
    private VBoxContainer _previewToolbar = null!;
    private Label _previewNotes = null!;
    private ObservedActors? _liveActors;
    private string? _followedVillager;
    public int FaceCount { get; private set; }
    public ArrayMesh PreviewMesh => (ArrayMesh)_model.Mesh;
    public static readonly AreaSelection DemoSelection = new("overworld", [new(0,30),new(30,30),new(30,0),new(0,0)],true,0,0);

    public void Open(VoxelScene scene)
    {
        if(scene.Blocks.Count==0) throw new InvalidOperationException("選區沒有可顯示的非空氣方塊。請查看統計結果中的未知資料。");
        var mesh = BuildMesh(scene.Blocks, out var faces);
        FaceCount=faces;
        OpenMesh(mesh,$"選區 {scene.Report.Selection.MinX}～{scene.Report.Selection.MaxX} / {scene.Report.Selection.MinZ}～{scene.Report.Selection.MaxZ} · {scene.Blocks.Count:N0} 方塊 · {faces:N0} 外露面" +
            (scene.Report.CountedBlocks<scene.Report.SelectedVolume ? " · 含未知資料（空缺不代表空氣）" : ""));
    }
    public TexturedResult OpenTextured(VoxelScene scene,string resourcePath,IEnumerable<string>? overlays=null)
    {
        var result=TexturedMeshBuilder.Build(scene,resourcePath,overlays);
        FaceCount=result.Faces;
        var notes=$"實體記錄 {scene.Entities?.Count??0}（尚未繪製）；方塊實體記錄 {scene.BlockEntities?.Count??0}\n材質與 JSON 模型 · {result.Faces:N0} 面 · 佔位方塊 {result.FallbackBlocks:N0}";
        if(scene.EntityWarnings?.Count>0)notes+=$"\n實體讀取警告 {scene.EntityWarnings.Count} 項";
        if(result.Warnings.Count>0)notes+="\n"+string.Join("；",result.Warnings.Take(3));
        OpenMesh(result.Mesh,$"{scene.Report.Selection.Dimension} 選區 {scene.Report.Selection.MinX}～{scene.Report.Selection.MaxX} / {scene.Report.Selection.MinZ}～{scene.Report.Selection.MaxZ}",notes,result.AdditionalMeshes);
        return result;
    }
    public void OpenSavedContents(SavedWorldContents contents, string? resources = null, IEnumerable<string>? overlays = null)
    {
        var scene = contents.Scene;
        var selection = scene.Report.Selection;
        var (x, z) = (selection.MinX, selection.MinZ);
        ArrayMesh mesh;
        IReadOnlyList<ArrayMesh>? extra = null;
        var fluidSkins = new Dictionary<string, TextureInfo>();
        // Actor id → villager appearance, and the skins/entity textures, prepared while the client JAR is open.
        var savedEntities = scene.Entities ?? [];
        var looks = savedEntities.Select((entity, index) => (entity, index)).Where(p => p.entity.Id == "minecraft:villager")
            .ToDictionary(p => LocalSimulation.ActorId(p.entity, p.index), p => VillagerModel.Key(p.entity));
        const string defaultLook = "plains|none|1";
        var villagerSkins = new Dictionary<string, Texture2D?>();
        var blockTextures = new Dictionary<string, Texture2D>();
        string appearance;
        if (resources is not null)
        {
            using var assets = new MinecraftAssets(resources, overlays);
            contents.Terrain.SetOccluders(TexturedMeshBuilder.OcclusionTest(assets));
            var blocks = contents.Terrain.SurfaceBlocks().ToList();
            if (blocks.Count > 0)
            {
                var textured = TexturedMeshBuilder.Build(scene with { Blocks = blocks }, assets, contents.Terrain);
                mesh = textured.Mesh;
                extra = textured.AdditionalMeshes;
                FaceCount = textured.Faces;
            }
            else mesh = new ArrayMesh();
            foreach (var look in looks.Values.Append(defaultLook).Distinct())
                villagerSkins[look] = VillagerModel.Skin(look, id => TryTexture(assets, id)?.Pixels);
            foreach (var entity in scene.BlockEntities ?? [])
                if (contents.Terrain.Block((int)entity.X, (int)entity.Y, (int)entity.Z) is { } state &&
                    BlockEntityModels.Texture(state) is { } textureId && !blockTextures.ContainsKey(textureId) &&
                    TryTexture(assets, textureId) is { } texture)
                    blockTextures[textureId] = texture.Texture;
            foreach (string kind in new[] { "water", "lava" })
                if (TryTexture(assets, $"minecraft:block/{kind}_still") is { } image) fluidSkins.Add("minecraft:" + kind, image);
            appearance = "Minecraft 資源材質";
        }
        else
        {
            contents.Terrain.SetOccluders(SavedTerrain.LikelyOccludes);
            mesh = BuildMesh(contents.Terrain.SurfaceBlocks(), out var faces, (x, z), contents.Terrain.Occludes);
            FaceCount = faces;
            appearance = "簡化材質 · 主畫面可選擇版本 JAR";
        }

        string notes = $"{appearance} · 未知區塊 {scene.Report.MissingChunks + scene.Report.FailedChunks:N0}";
        if (scene.EntityWarnings is { Count: > 0 } warnings)
            notes += $" · 實體讀取警告 {warnings.Count:N0}";
        var overlay = new Node3D();
        Node3D visual = SavedContentsPreview.Build(contents, x, z, includeEntities: false, fluidSkins: fluidSkins,
            blockTextures: blockTextures);
        overlay.AddChild(visual);
        var actors = new ObservedActors();
        actors.Configure(x, z, id => looks.GetValueOrDefault(id, defaultLook),
            look => villagerSkins.GetValueOrDefault(look) ?? villagerSkins.GetValueOrDefault(defaultLook));
        _liveActors = actors;
        OpenMesh(mesh, "選區原況 · 原世界唯讀", notes + " · 存檔液位估算", extra, contentsRoot: overlay);
        overlay.AddChild(actors);
        // Saved mobs are drawn with the same models the simulation animates, standing where the save left them.
        actors.Apply(0, LocalSimulation.SavedActors(savedEntities));

        var labels = new Label { Text = DescribeContents(contents), MouseFilter = Control.MouseFilterEnum.Pass };
        _previewToolbar.AddChild(labels);
        var actions = new HBoxContainer();
        _previewToolbar.AddChild(actions);
        var localButton = new Button { Text = "開始本機推算" };
        actions.AddChild(localButton);
        var pick = new Button { Text = "接上 Minecraft 觀測" };
        actions.AddChild(pick);
        var follow = new Button { Text = "跟拍村民", Disabled = true };
        actions.AddChild(follow);
        follow.Pressed += () =>
        {
            _followedVillager = actors.SelectVillager(_target, _followedVillager);
            _distance = 4;
            _pitch = .35f;
            UpdateCamera();
        };
        _savedContents = contents;
        _savedOverlay = overlay;
        _savedResources = resources;
        _savedOverlays = overlays?.ToArray();
        var bot = new Button { Text = "播放假人錄製", TooltipText = "Shadowbox Recorder（伺服器端錄製）錄下的 Epic Fight 假人演示 .jsonl" };
        actions.AddChild(bot);
        var botDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem,
            Filters = ["*.jsonl ; Shadowbox Recorder 錄製檔"], UseNativeDialog = true, Title = "選擇假人錄製檔"
        };
        AddChild(botDialog);
        bot.Pressed += () => botDialog.PopupCenteredRatio(.75f);
        botDialog.FileSelected += path =>
        {
            try
            {
                var replay = PlayActorRecording(path);
                labels.Text = $"假人演示：{replay.Weapon}（{replay.Category}）· {replay.FrameCount} tick · 鏡頭已移到假人旁";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                labels.Text = "無法播放假人錄製：" + ex.Message;
            }
        };
        var dialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem,
            Filters = ["shadowbox-observation.json, guju-observation.json ; Minecraft 即時觀測"], UseNativeDialog = true,
            Title = "選擇世界副本的即時觀測檔"
        };
        AddChild(dialog);
        pick.Pressed += () => dialog.PopupCenteredRatio(.75f);
        var timer = new Godot.Timer { WaitTime = .35 };
        AddChild(timer);
        string? observationPath = null;
        (DateTime Time, long Size)? lastFile = null;
        WorldObservation? previous = null;
        WorldObservation? fluidFrame = null;
        IReadOnlyList<SavedFluid>? displayedFluids = null;
        ulong lastFrameTime = 0, fluidTime = 0;
        bool busy = false;
        int connection = 0;
        LocalSimulation? local = null;
        bool firstLocalFrame = false;
        localButton.Pressed += async () =>
        {
            if (local is not null)
            {
                if (timer.IsStopped())
                {
                    timer.Start();
                    localButton.Text = "暫停本機推算";
                    actors.SetPaused(false);
                    _previewNotes.Text = notes + " · 本機推算";
                }
                else
                {
                    timer.Stop();
                    localButton.Text = "繼續本機推算";
                    actors.SetPaused(true);
                    _previewNotes.Text = notes + " · 本機推算已暫停";
                }
                return;
            }

            int selected = ++connection;
            timer.Stop();
            observationPath = null;
            previous = fluidFrame = null;
            displayedFluids = null;
            lastFile = null;
            _followedVillager = null;
            actors.ResetSamples();
            follow.Disabled = true;
            localButton.Disabled = true;
            labels.Text = "正在準備本機推算…";
            try
            {
                var simulation = await Task.Run(() => new LocalSimulation(contents));
                if (!IsInstanceValid(this) || IsQueuedForDeletion() || selected != connection) return;
                local = simulation;
                firstLocalFrame = true;
                timer.WaitTime = .25;
                timer.Start();
                localButton.Text = "暫停本機推算";
                _previewNotes.Text = notes + " · 本機推算";
            }
            catch (Exception ex)
            {
                if (IsInstanceValid(this) && !IsQueuedForDeletion() && selected == connection)
                    labels.Text = "無法啟動本機推算：" + ex.Message;
            }
            finally
            {
                if (IsInstanceValid(this) && !IsQueuedForDeletion() && selected == connection)
                    localButton.Disabled = false;
            }
        };
        dialog.FileSelected += path =>
        {
            observationPath = path;
            connection++;
            local = null;
            localButton.Disabled = false;
            localButton.Text = "開始本機推算";
            previous = fluidFrame = null;
            displayedFluids = null;
            lastFile = null;
            lastFrameTime = 0;
            _followedVillager = null;
            actors.ResetSamples();
            labels.Text = "正在連接 Minecraft 觀測…";
            timer.WaitTime = .35;
            timer.Start();
        };
        timer.Timeout += async () =>
        {
            if (busy) return;
            string? path = observationPath;
            var simulation = local;
            if (path is null && simulation is null) return;
            int selected = connection;
            busy = true;
            try
            {
                if (simulation is not null)
                {
                    var focus = _target;
                    var sample = await Task.Run(() => simulation.Advance(x + (double)focus.X, z + (double)focus.Z));
                    if (!IsInstanceValid(this) || IsQueuedForDeletion() || selected != connection) return;
                    actors.Apply(sample.Tick, sample.Entities);
                    if (firstLocalFrame || sample.ChangedFluids is not null)
                    {
                        var liquids = sample.ChangedFluids ?? contents.Fluids;
                        ReplaceVisual(contents with { Fluids = liquids }, true);
                        firstLocalFrame = false;
                    }
                    int villagers = sample.Entities.Count(e => e.Id == "minecraft:villager");
                    follow.Disabled = villagers == 0;
                    var blockEntities = scene.BlockEntities ?? [];
                    string stuck = sample.StartBlocked + sample.Enclosed == 0 ? "" :
                        $" · 無法起步 {sample.StartBlocked:N0} · 被圍住 {sample.Enclosed:N0}（滑鼠停留看原因）";
                    labels.Text = $"本機 tick {sample.Tick:N0} · 附近運算 {sample.ActiveAnimals:N0} · 本次移動村民 {actors.MovingVillagers:N0}{stuck}\n" +
                        $"實體 {sample.Entities.Length:N0}（村民 {villagers:N0}） · 方塊實體 {blockEntities.Count:N0}" +
                        $"（箱子 {blockEntities.Count(e => SavedContentsPreview.IsChest(e.Id)):N0}） · 液體格 {sample.LiquidCells:N0}";
                    labels.TooltipText = stuck.Length == 0 ? "" : string.Join("\n", simulation.DescribeStuck(12));
                    return;
                }

                var file = new FileInfo(path!);
                if (!file.Exists) throw new FileNotFoundException("找不到即時觀測檔。");
                var stamp = (file.LastWriteTimeUtc, file.Length);
                if (stamp == lastFile)
                {
                    if (lastFrameTime != 0 && Time.GetTicksMsec() - lastFrameTime > 5000)
                        _previewNotes.Text = notes + " · 等候伺服器下一次更新";
                    return;
                }
                var baseFluids = fluidFrame;
                var oldFluids = displayedFluids;
                ulong updatedFluids = fluidTime;
                ulong now = Time.GetTicksMsec();
                var result = await Task.Run(() =>
                {
                    var frame = WorldObservation.Read(path!, selection);
                    bool refreshFluids = baseFluids is null || now - updatedFluids >= 2500 && !frame.SameFluids(baseFluids);
                    return (Frame: frame, RefreshFluids: refreshFluids,
                        Displayed: frame.Apply(contents, refreshFluids ? null : oldFluids));
                });
                if (!IsInstanceValid(this) || IsQueuedForDeletion() || selected != connection) return;
                lastFile = stamp;
                var frame = result.Frame;
                if (frame.GameTick == previous?.GameTick) return;
                if (frame.LoadedChunks == 0)
                {
                    labels.Text = "Minecraft 正在載入選區區塊…";
                    return;
                }

                var observed = result.Displayed;
                actors.Apply(frame);
                bool rebuild = previous is null || result.RefreshFluids || !frame.BlockEntities.SequenceEqual(previous.BlockEntities);
                if (rebuild) ReplaceVisual(observed, result.RefreshFluids);
                previous = frame;
                if (result.RefreshFluids)
                {
                    fluidFrame = frame;
                    displayedFluids = observed.Fluids;
                    fluidTime = now;
                }
                lastFrameTime = Time.GetTicksMsec();
                _previewNotes.Text = notes + " · Forge 即時觀測";
                follow.Disabled = !frame.Entities.Any(e => e.Id == "minecraft:villager");
                labels.Text = $"Minecraft tick {frame.GameTick:N0} · 區塊 {frame.LoadedChunks}/{frame.RequestedChunks} · " +
                    $"本次移動村民 {actors.MovingVillagers:N0}\n" + DescribeContents(observed);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                if (IsInstanceValid(this) && !IsQueuedForDeletion() && selected == connection)
                    labels.Text = (simulation is null ? "等候 Minecraft 觀測：" : "本機推算暫未更新：") + ex.Message;
            }
            finally { busy = false; }
        };

        void ReplaceVisual(SavedWorldContents display, bool refreshFluids)
        {
            var replacement = SavedContentsPreview.Build(display, x, z, refreshFluids,
                includeEntities: false, fluidSkins: fluidSkins, blockTextures: blockTextures);
            overlay.AddChild(replacement);
            if (!refreshFluids) visual.GetNode<Node3D>("SavedFluids").Reparent(replacement, false);
            visual.Hide();
            visual.QueueFree();
            visual = replacement;
        }
    }

    private static TextureInfo? TryTexture(MinecraftAssets assets, string id)
    {
        try { return assets.Texture(id); }
        catch (InvalidDataException) { return null; }
    }

    private static string DescribeContents(SavedWorldContents contents)
    {
        var entities = contents.Scene.Entities ?? [];
        var blockEntities = contents.Scene.BlockEntities ?? [];
        return $"實體 {entities.Count:N0}（村民 {entities.Count(e => e.Id == "minecraft:villager"):N0}） · " +
            $"方塊實體 {blockEntities.Count:N0}（箱子 {blockEntities.Count(e => SavedContentsPreview.IsChest(e.Id)):N0}） · 液體格 {contents.Fluids.Count:N0}";
    }

    private SavedWorldContents? _savedContents;
    private Node3D? _savedOverlay;
    private string? _savedResources;
    private string[]? _savedOverlays;
    private ActorReplay? _actorReplay;
    /// <summary>Keeps the camera on the recorded bot until the view is moved by hand.</summary>
    public bool FollowBot { get; set; }
    public ActorReplay? ActorReplay => _actorReplay;

    /// <summary>
    /// Plays a bot recorded by Shadowbox Recorder inside the open 選區原況. A recording made at a place inside the
    /// selection keeps its coordinates; one made elsewhere (a flat test world) is put on the nearest level, dry spot
    /// to the selection's centre that has room for the bot's whole recorded path. Needs the Epic Fight JAR among the
    /// mods/resource packs for its biped mesh and weapon models.
    /// </summary>
    public ActorReplay PlayActorRecording(string recording)
    {
        if (_savedContents is not { } contents || _savedOverlay is null)
            throw new InvalidDataException("請先開啟選區原況。");
        if (_savedResources is null) throw new InvalidDataException("播放假人需要客戶端 JAR 和 Epic Fight JAR（主畫面「模組／資源包」）。");
        _actorReplay?.QueueFree();
        var replay = new ActorReplay { Name = "ActorReplay" };
        var selection = contents.Scene.Report.Selection;
        using (var assets = new MinecraftAssets(_savedResources, _savedOverlays))
        {
            var origin = new Vector3(selection.MinX, 0, selection.MinZ);
            replay.Load(recording, assets, -origin);
            var start = replay.RecordedStart;
            var fluids = contents.Fluids.Select(f => (f.Block.X, f.Block.Y, f.Block.Z)).ToHashSet();
            int bx = Mathf.FloorToInt(start.X), by = Mathf.FloorToInt(start.Y), bz = Mathf.FloorToInt(start.Z);
            bool inPlace = selection.Contains(bx, bz) && contents.Terrain.IsSolid(bx, by - 1, bz) && !contents.Terrain.IsSolid(bx, by, bz);
            if (!inPlace)
            {
                var stage = ActorReplay.FindStage(contents.Terrain, selection, replay.Path(), fluids)
                    ?? throw new InvalidDataException("選區內找不到夠大的平地放假人（需要一條平坦、乾燥、上方兩格空的通道）。");
                var placed = new Vector3(stage.X + .5f, stage.Y + 1, stage.Z + .5f);
                replay.Offset = placed - start - origin;
            }
        }
        _savedOverlay.AddChild(replay);
        _actorReplay = replay;
        replay.Playing = true;
        _followedVillager = null;
        FollowBot = true;
        _target = replay.Current + Vector3.Up;
        _distance = 6;
        _pitch = .3f;
        UpdateCamera();
        return replay;
    }

    public void OpenCapture(CapturedScene capture)
    {
        var document=new GltfDocument();var state=new GltfState();
        var error=document.AppendFromBuffer(capture.Glb,"",state);
        if(error!=Error.Ok)throw new IOException("無法載入擷取模型："+error);
        var root=document.GenerateScene(state,capture.Manifest.FrameCount>1&&capture.Manifest.FrameIntervalSeconds>0?1f/capture.Manifest.FrameIntervalSeconds:30f) as Node3D??throw new IOException("擷取檔沒有 3D 場景。");
        if(capture.Manifest.FrameCount>1)UseFrameVisibility(root,capture.Manifest);
        OpenMesh(new ArrayMesh(),$"遊戲內擷取 · Minecraft {capture.Manifest.Source.MinecraftVersion} · {capture.Manifest.Source.Loader}",
            (capture.Manifest.Coverage.Complete?"擷取器回報完整":"擷取器回報部分支援")+$" · {capture.Manifest.FrameCount} 幀"+(capture.Manifest.RequestedFps>0?$" · 目標 {capture.Manifest.RequestedFps:0.#} FPS／實際 {capture.Manifest.ActualSamplesPerSecond:0.#} 幀每秒":"")+"\n"+string.Join("；",capture.Manifest.Coverage.Warnings.Take(3)),null,root);
    }
    // Shadowbox GLBs encode frame switching with tiny scales for portability. In the viewer,
    // switch visibility instead so hidden frames do not all consume draw calls.
    private static void UseFrameVisibility(Node3D root,CaptureManifest manifest)
    {
        var configured=new HashSet<Node3D>();
        foreach(var player in Descendants(root).OfType<AnimationPlayer>())
        foreach(var name in player.GetAnimationList())
        {
            var animation=player.GetAnimation(name);
            for(int t=animation.GetTrackCount()-1;t>=0;t--)
            {
                if(animation.TrackGetType(t)!=Animation.TrackType.Scale3D)continue;
                var path=animation.TrackGetPath(t);
                var node=player.GetNode(player.RootNode).GetNodeOrNull<Node3D>(path);
                if(node is null || !node.Name.ToString().StartsWith("Frame_",StringComparison.Ordinal))continue;
                var keys=Enumerable.Range(0,animation.TrackGetKeyCount(t)).Select(k=>(Time:animation.TrackGetKeyTime(t,k),Scale:animation.TrackGetKeyValue(t,k).AsVector3())).ToArray();
                if(keys.Length==0 || keys.Any(k=>!k.Scale.IsEqualApprox(Vector3.One)&&k.Scale.Length()>0.0001f))continue;
                if(configured.Add(node)){node.Visible=node.Scale.Length()>0.5f;node.Scale=Vector3.One;}
                animation.RemoveTrack(t);
                int visible=animation.AddTrack(Animation.TrackType.Value);
                animation.TrackSetPath(visible,new NodePath(path.ToString()+":visible"));
                animation.ValueTrackSetUpdateMode(visible,Animation.UpdateMode.Discrete);
                animation.TrackSetInterpolationType(visible,Animation.InterpolationType.Nearest);
                if(manifest.SampleTimesSeconds is {} times && int.TryParse(node.Name.ToString()[6..],out int frame) && frame<times.Length)
                {
                    for(int i=0;i<times.Length;i++)animation.TrackInsertKey(visible,times[i],i==frame);
                    animation.TrackInsertKey(visible,times[^1]+manifest.FrameIntervalSeconds,frame==0);
                }
                else foreach(var key in keys)animation.TrackInsertKey(visible,key.Time,key.Scale.Length()>0.5f);
            }
        }
    }
    private static IEnumerable<Node> Descendants(Node root)
    {
        foreach(var child in root.GetChildren()){yield return child;foreach(var nested in Descendants(child))yield return nested;}
    }
    public void OpenMesh(ArrayMesh mesh,string description,string notes="簡化實心方塊與示意色；不含原版材質、精細形狀或生物。",IReadOnlyList<ArrayMesh>? additionalMeshes=null,Node3D? capturedRoot=null, Node3D? contentsRoot=null)
    {
        Title="Shadowbox · 3D 世界預覽"; Size=new Vector2I(1100,800); MinSize=new Vector2I(700,500); OwnWorld3D=true;
        var world=new Node3D(); AddChild(world);
        var environment=new WorldEnvironment { Environment=new Godot.Environment { BackgroundMode=Godot.Environment.BGMode.Color, BackgroundColor=new Color("#a1c9f2"), AmbientLightSource=Godot.Environment.AmbientSource.Color, AmbientLightColor=Colors.White, AmbientLightEnergy=0.7f } };
        world.AddChild(environment);
        var sun=new DirectionalLight3D { RotationDegrees=new Vector3(-55,-30,0),LightEnergy=0.8f }; world.AddChild(sun);
        _model=new MeshInstance3D { Mesh=mesh }; world.AddChild(_model);
        _camera=new Camera3D { Near=0.1f,Far=10000,Current=true }; world.AddChild(_camera);
        var box=mesh.GetAabb();
        foreach(var extra in additionalMeshes??[])
        {
            world.AddChild(new MeshInstance3D { Mesh=extra });
            box=box.Merge(extra.GetAabb());
        }
        if(capturedRoot is not null)
        {
            world.AddChild(capturedRoot);bool first=true;
            foreach(var instance in Descendants(capturedRoot).Prepend(capturedRoot).OfType<MeshInstance3D>())
            {
                var bounds=instance.GlobalTransform*instance.GetAabb();box=first?bounds:box.Merge(bounds);first=false;
            }
        }
        if (contentsRoot is not null)
        {
            world.AddChild(contentsRoot);
            foreach (var instance in Descendants(contentsRoot).OfType<GeometryInstance3D>())
                box = box.Merge(instance.GlobalTransform * instance.GetAabb());
        }
        _wholeTarget=box.GetCenter(); _wholeDistance=Mathf.Max(20,box.Size.Length()*1.25f);
        _surfaceTarget=new Vector3(_wholeTarget.X,box.End.Y-6,_wholeTarget.Z);
        _surfaceDistance=Mathf.Max(30,Mathf.Max(box.Size.X,box.Size.Z)*1.9f);
        _target=_surfaceTarget; _distance=_surfaceDistance;
        var layer=new CanvasLayer(); AddChild(layer);
        var panel=new PanelContainer();layer.AddChild(panel);
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);panel.OffsetLeft=16;panel.OffsetRight=-16;panel.OffsetTop=12;
        panel.AddThemeStyleboxOverride("panel",new StyleBoxFlat { BgColor=new Color(0.05f,0.08f,0.12f,0.86f),ContentMarginLeft=12,ContentMarginRight=12,ContentMarginTop=8,ContentMarginBottom=8 });
        var toolbar=new VBoxContainer();panel.AddChild(toolbar);_previewToolbar=toolbar;
        toolbar.Theme=new Theme { DefaultFont=new SystemFont { FontNames=new[]{"Microsoft JhengHei","Noto Sans CJK TC","sans-serif"} },DefaultFontSize=16 };
        toolbar.AddChild(new Label { Text=description });
        toolbar.AddChild(new Label { Text="右鍵拖曳：旋轉 · 中鍵拖曳：平移 · 滾輪：縮放 · WASD：平移 · Q/E：升降" });
        _previewNotes = new Label { Text=notes,AutowrapMode=TextServer.AutowrapMode.WordSmart,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill };
        toolbar.AddChild(_previewNotes);
        var buttons=new HBoxContainer();toolbar.AddChild(buttons);
        var surface=new Button { Text="地表視角" };buttons.AddChild(surface);
        surface.Pressed+=()=>{_followedVillager=null;FollowBot=false;_target=_surfaceTarget;_distance=_surfaceDistance;_pitch=0.65f;};
        var whole=new Button { Text="完整選區" };buttons.AddChild(whole);
        whole.Pressed+=()=>{_followedVillager=null;FollowBot=false;_target=_wholeTarget;_distance=_wholeDistance;_pitch=0.45f;};
        var top=new Button { Text="俯視" };buttons.AddChild(top);top.Pressed+=()=>{_followedVillager=null;FollowBot=false;_target=_surfaceTarget;_distance=_surfaceDistance;_pitch=1.55f;};
        if(capturedRoot is not null)
        {
            var players=Descendants(capturedRoot).OfType<AnimationPlayer>().ToArray();
            var play=new Button { Text="播放／暫停擷取動畫" };buttons.AddChild(play);
            play.Disabled=players.All(p=>p.GetAnimationList().All(n=>n=="RESET"));
            play.Pressed+=()=>{foreach(var player in players){if(player.IsPlaying())player.Pause();else{var animation=player.GetAnimationList().FirstOrDefault(n=>n!="RESET");if(animation is not null){player.GetAnimation(animation).LoopMode=Animation.LoopModeEnum.Linear;player.Play(animation);}}}};
        }
        CloseRequested+=QueueFree;
        PopupCentered(); UpdateCamera();
    }
    public override void _Process(double delta)
    {
        if(_camera is null || !HasFocus()) return;
        var move=Vector3.Zero;
        if(Input.IsPhysicalKeyPressed(Key.W))move.Z-=1;
        if(Input.IsPhysicalKeyPressed(Key.S))move.Z+=1;
        if(Input.IsPhysicalKeyPressed(Key.A))move.X-=1;
        if(Input.IsPhysicalKeyPressed(Key.D))move.X+=1;
        if(Input.IsPhysicalKeyPressed(Key.Q))move.Y-=1;
        if(Input.IsPhysicalKeyPressed(Key.E))move.Y+=1;
        if (move != Vector3.Zero) { _followedVillager = null; FollowBot = false; }
        _target+=move.Rotated(Vector3.Up,_yaw)*(float)delta*Mathf.Max(5,_distance*0.4f);
        UpdateCamera();
    }
    public override void _UnhandledInput(InputEvent input)
    {
        if(_camera is null) return;
        if(input is InputEventMouseMotion motion)
        {
            if((motion.ButtonMask&MouseButtonMask.Right)!=0) { _yaw-=motion.Relative.X*0.006f; _pitch=Mathf.Clamp(_pitch+motion.Relative.Y*0.006f,-1.5f,1.55f); }
            if((motion.ButtonMask&MouseButtonMask.Middle)!=0)
            {
                _followedVillager = null;
                FollowBot = false;
                _target+=(-_camera.Basis.X*motion.Relative.X+_camera.Basis.Y*motion.Relative.Y)*_distance*0.0015f;
            }
        }
        if(input is InputEventMouseButton button && button.Pressed)
        {
            if(button.ButtonIndex==MouseButton.WheelUp)_distance=Mathf.Max(2,_distance/1.12f);
            if(button.ButtonIndex==MouseButton.WheelDown)_distance=Mathf.Min(5000,_distance*1.12f);
        }
        UpdateCamera();
    }
    private void UpdateCamera()
    {
        if (_followedVillager is { } id && _liveActors?.VillagerPosition(id) is { } focus) _target = focus;
        else if (FollowBot && _actorReplay is { } bot && IsInstanceValid(bot)) _target = _target.Lerp(bot.Current + Vector3.Up, .15f);
        _camera.Position=_target+new Vector3(Mathf.Sin(_yaw)*Mathf.Cos(_pitch),Mathf.Sin(_pitch),Mathf.Cos(_yaw)*Mathf.Cos(_pitch))*_distance;
        _camera.LookAt(_target);
    }
    public static ArrayMesh BuildMesh(IEnumerable<Voxel> voxels,out int faces,(int X,int Z)? origin=null,Func<int,int,int,bool>? isSolid=null)
    {
        if (isSolid is null)
        {
            var occupied = voxels.Select(v => (v.X, v.Y, v.Z)).ToHashSet();
            isSolid = (x, y, z) => occupied.Contains((x, y, z));
        }
        var vertices=new List<Vector3>();var normals=new List<Vector3>();var colors=new List<Color>();var indices=new List<int>();
        (int X,int Y,int Z)[] steps=[(1,0,0),(-1,0,0),(0,1,0),(0,-1,0),(0,0,1),(0,0,-1)];
        Vector3[][] corners=[ [new(1,0,0),new(1,1,0),new(1,1,1),new(1,0,1)], [new(0,0,1),new(0,1,1),new(0,1,0),new(0,0,0)], [new(0,1,0),new(0,1,1),new(1,1,1),new(1,1,0)], [new(0,0,1),new(0,0,0),new(1,0,0),new(1,0,1)], [new(1,0,1),new(1,1,1),new(0,1,1),new(0,0,1)], [new(0,0,0),new(0,1,0),new(1,1,0),new(1,0,0)] ];
        faces=0;
        // Local origin avoids precision loss for worlds far from (0,0).
        var (originX,originZ)=origin??(voxels.Min(v=>v.X),voxels.Min(v=>v.Z));
        foreach(var v in voxels) for(int face=0;face<6;face++)
        {
            var d=steps[face];if(isSolid(v.X+d.X,v.Y+d.Y,v.Z+d.Z))continue;
            int start=vertices.Count; var normal=new Vector3(d.X,d.Y,d.Z); var color=BlockColor(v.Id);
            foreach(var corner in corners[face]) {vertices.Add(new Vector3(v.X-originX,v.Y,v.Z-originZ)+corner);normals.Add(normal);colors.Add(color);}
            indices.AddRange([start,start+1,start+2,start,start+2,start+3]); faces++;
        }
        var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=vertices.ToArray();arrays[(int)Mesh.ArrayType.Normal]=normals.ToArray();arrays[(int)Mesh.ArrayType.Color]=colors.ToArray();arrays[(int)Mesh.ArrayType.Index]=indices.ToArray();
        var mesh=new ArrayMesh();if(faces==0)return mesh;
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        mesh.SurfaceSetMaterial(0,new StandardMaterial3D { VertexColorUseAsAlbedo=true,Roughness=1,CullMode=BaseMaterial3D.CullModeEnum.Disabled });return mesh;
    }
    private static Color BlockColor(string id)
    {
        if(id.Contains("water"))return new("#387fa8");
        if(id.Contains("lava"))return new("#ed742c");
        if(id.Contains("grass")||id.Contains("moss"))return new("#779c49");
        if(id.Contains("leaves"))return new("#426e3b");
        if(id.Contains("dirt")||id.Contains("mud"))return new("#876044");
        if(id.Contains("sand"))return new("#d0bd87");
        if(id.Contains("snow")||id.Contains("quartz"))return new("#dedfdd");
        if(id.Contains("log")||id.Contains("wood")||id.Contains("planks")||id.Contains("chest"))return new("#977249");
        if(id.Contains("deepslate")||id.Contains("bedrock"))return new("#484c50");
        if(id.Contains("stone")||id.Contains("ore")||id.Contains("gravel"))return new("#8b9091");
        if(id.Contains("glass")||id.Contains("ice"))return new("#94c6d5");
        uint hash=2166136261;foreach(char c in id)hash=unchecked((hash^c)*16777619);
        return Color.FromHsv((hash%360)/360f,0.3f,0.75f);
    }
}
