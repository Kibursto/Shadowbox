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
    /// <param name="machines">Machine recordings (.jsonl / .jsonl.gz) to put in the scene, each with its own switch.</param>
    public void OpenSavedContents(SavedWorldContents contents, string? resources = null, IEnumerable<string>? overlays = null,
        IEnumerable<string>? machines = null)
    {
        var selection = contents.Scene.Report.Selection;
        var (x, z) = (selection.MinX, selection.MinZ);
        var machinePaths = (machines ?? []).ToList();
        if (machinePaths.Count > 0 && resources is null)
            throw new InvalidDataException("機器重播需要客戶端 JAR（主畫面「選擇版本 JAR」）。");
        var recordings = machinePaths.Select(MachineRecording.Read).ToList();
        foreach (var recording in recordings)
            if (!recording.Switchable) throw new InvalidDataException("錄製檔沒有「開機」和「關機」標記，無法切換開關。");

        // Where rain lands, taken before the machines' blocks leave the terrain.
        int width = selection.MaxX - x + 1, depth = selection.MaxZ - z + 1;
        var top = new int[width * depth];
        var biomes = new string?[width * depth];
        for (int dz = 0; dz < depth; dz++)
        for (int dx = 0; dx < width; dx++)
        {
            var surface = contents.Terrain.Surface(x + dx, z + dz);
            top[dx + dz * width] = surface?.Y ?? int.MinValue;
            biomes[dx + dz * width] = surface?.Biome;
        }
        foreach (var fluid in contents.Fluids)
        {
            int index = fluid.Block.X - x + (fluid.Block.Z - z) * width;
            if ((uint)(fluid.Block.X - x) < width && (uint)(fluid.Block.Z - z) < depth && top[index] < fluid.Block.Y) top[index] = fluid.Block.Y;
        }
        // A machine replay draws its own blocks, liquids and entities; the static scene leaves that box empty.
        foreach (var recording in recordings)
        {
            var (min, max) = MachineReplay.Box(recording);
            bool Inside(double bx, double by, double bz) =>
                bx >= min.X && bx < max.X + 1 && by >= min.Y && by < max.Y + 1 && bz >= min.Z && bz < max.Z + 1;
            contents.Terrain.ClearBox(min.X, min.Y, min.Z, max.X, max.Y, max.Z);
            contents = contents with
            {
                Fluids = contents.Fluids.Where(f => !Inside(f.Block.X, f.Block.Y, f.Block.Z)).ToList(),
                Scene = contents.Scene with
                {
                    Entities = (contents.Scene.Entities ?? []).Where(e => !Inside(e.X, e.Y, e.Z)).ToList(),
                    BlockEntities = (contents.Scene.BlockEntities ?? []).Where(e => !Inside(e.X, e.Y, e.Z)).ToList()
                }
            };
        }
        var scene = contents.Scene;
        var fall = new byte[width * depth];
        Array.Fill(fall, (byte)1);
        ArrayMesh mesh;
        IReadOnlyList<ArrayMesh>? extra = null;
        var fluidSkins = new Dictionary<string, TextureInfo>();
        // Actor id → villager appearance, and the skins/entity textures, prepared while the client JAR is open.
        var savedEntities = scene.Entities ?? [];
        var looks = savedEntities.Select((entity, index) => (entity, index)).Where(p => p.entity.Id == "minecraft:villager")
            .ToDictionary(p => SavedActors.Id(p.entity, p.index), p => VillagerModel.Key(p.entity));
        const string defaultLook = "plains|none|1";
        // Other mobs: saved ones keep their variant (pig/cow/chicken), mooshroom type and wool colour.
        var mobLooks = savedEntities.Select((entity, index) => (entity, index)).Where(p => p.entity.Id != "minecraft:villager")
            .ToDictionary(p => SavedActors.Id(p.entity, p.index), p => MobModels.Look(p.entity.Id, p.entity));
        var mobTextures = new Dictionary<string, Texture2D?>();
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
            // Every texture a mob model may need: the saved looks plus each type's plain look for mobs the server adds.
            foreach (var look in mobLooks.Values.Concat(MobModels.Ids.Concat(ThingModels.Ids).Select(id => MobModels.Look(id, null))).Distinct())
                foreach (var texture in MobModels.Textures(look))
                    if (!mobTextures.ContainsKey(texture)) mobTextures[texture] = TryTexture(assets, texture)?.Texture;
            foreach (var entity in scene.BlockEntities ?? [])
                if (contents.Terrain.Block((int)entity.X, (int)entity.Y, (int)entity.Z) is { } state &&
                    BlockEntityModels.Texture(state) is { } textureId && !blockTextures.ContainsKey(textureId) &&
                    TryTexture(assets, textureId) is { } texture)
                    blockTextures[textureId] = texture.Texture;
            foreach (string kind in new[] { "water", "lava" })
                if (TryTexture(assets, $"minecraft:block/{kind}_still") is { } image) fluidSkins.Add("minecraft:" + kind, image);
            _weatherRain = TryTexture(assets, "minecraft:environment/rain")?.Pixels;
            _weatherSnow = TryTexture(assets, "minecraft:environment/snow")?.Pixels;
            _sunTexture = TryTexture(assets, "minecraft:environment/sun")?.Texture;
            _moonTexture = TryTexture(assets, "minecraft:environment/moon_phases")?.Texture;
            foreach (var sprite in SpriteParticles.SpriteNames)
                if (TryTexture(assets, sprite) is { } particle) _particlePixels[sprite] = particle.Pixels;
            // What falls where in rain follows the biome, as in the game: nothing in dry biomes, snow in cold ones.
            var falls = new Dictionary<string, byte>();
            for (int i = 0; i < fall.Length; i++)
            {
                if (biomes[i] is not { } biome) continue;
                if (!falls.TryGetValue(biome, out byte kind))
                {
                    kind = 1;
                    try
                    {
                        var pair = biome.Split(':', 2);
                        var json = assets.Json($"data/{(pair.Length == 2 ? pair[0] : "minecraft")}/worldgen/biome/{pair[^1]}.json");
                        if (json["has_precipitation"]?.GetValue<bool>() == false) kind = 0;
                        else if ((json["temperature"]?.GetValue<float>() ?? .8f) < .15f) kind = 2;
                    }
                    catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { }
                    falls[biome] = kind;
                }
                fall[i] = kind;
            }
            appearance = "";
        }
        else
        {
            contents.Terrain.SetOccluders(SavedTerrain.LikelyOccludes);
            mesh = BuildMesh(contents.Terrain.SurfaceBlocks(), out var faces, (x, z), contents.Terrain.Occludes);
            FaceCount = faces;
            appearance = "簡化材質：在主畫面選擇 Minecraft 1.21.8 客戶端 JAR 後，才有原版材質、生物模型和火把等方塊光（現在只跟著天色變暗）";
        }

        // Only what the user should know about: the simplified look, and parts of the save that could not be read.
        var problems = new List<string>();
        if (appearance.Length > 0) problems.Add(appearance);
        if (scene.Report.MissingChunks + scene.Report.FailedChunks is > 0 and var unread)
            problems.Add($"有 {unread:N0} 個區塊讀不到（沒有產生過，或檔案損壞），那裡是空的");
        if (scene.EntityWarnings is { Count: > 0 } warnings)
            problems.Add($"有 {warnings.Count:N0} 個生物或物品讀不到");
        string notes = string.Join(" · ", problems);
        string Note(string extra) => notes.Length == 0 ? extra : notes + " · " + extra;
        var overlay = new Node3D();
        Node3D visual = SavedContentsPreview.Build(contents, x, z, includeEntities: false, fluidSkins: fluidSkins,
            blockTextures: blockTextures);
        overlay.AddChild(visual);
        var actors = new ObservedActors();
        actors.Configure(x, z, id => looks.GetValueOrDefault(id, defaultLook),
            look => villagerSkins.GetValueOrDefault(look) ?? villagerSkins.GetValueOrDefault(defaultLook),
            (type, id, kind) => mobLooks.TryGetValue(id, out var look) ? look : MobModels.Look(type, null, kind),
            texture => mobTextures.GetValueOrDefault(texture), contents.Terrain.Light);
        _liveActors = actors;
        var saved = StartTime(scene.Report.WorldPath);
        _startFromSave = saved is not null;
        _startTime = saved ?? DayCycle.Noon;
        OpenMesh(mesh, "選區原況 · 原世界唯讀", notes, extra, contentsRoot: overlay);
        overlay.AddChild(actors);
        Weather.SetSurface(width, depth, top, fall);
        // Saved mobs are drawn with the same models the recording animates, standing where the save left them.
        actors.Apply(0, SavedActors.Of(savedEntities));

        var labels = new Label { Text = DescribeContents(contents), MouseFilter = Control.MouseFilterEnum.Pass, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _previewToolbar.AddChild(labels);
        var actions = new HFlowContainer();   // wraps in a narrow window instead of widening the toolbar past it
        _previewToolbar.AddChild(actions);
        var localButton = new Button { Text = "播放伺服器錄製", Disabled = true,
            TooltipText = "生物和液體的活動由真正的 Minecraft 伺服器錄下，Shadowbox 只負責播放，不做任何推算。\n" +
                "這個選區有錄製檔時才能按；怎麼錄製見程式資料夾裡的「說明文件\\recorded-only.md」。" };
        _localButton = localButton;
        actions.AddChild(localButton);
        var pick = new Button { Text = "接上 Minecraft 觀測",
            TooltipText = "選擇 Shadowbox 觀測模組在世界副本旁寫出的 shadowbox-observation.json，即時跟著遊戲更新。\n說明見程式資料夾裡的「說明文件\\world-observation.md」。" };
        actions.AddChild(pick);
        bool savedVillagers = savedEntities.Any(e => e.Id == "minecraft:villager");
        var follow = new Button { Text = "跟拍村民", Disabled = !savedVillagers,
            TooltipText = "鏡頭跟著一個村民，再按一次換下一個。沒有伺服器錄製時，村民站在存檔裡的位置不動。\n選區裡沒有村民時不能按。" };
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

        // Machines: one row each, with a switch.
        if (recordings.Count > 0)
        {
            _machineAssets = new MinecraftAssets(resources!, overlays);
            TreeExiting += () => _machineAssets?.Dispose();
        }
        for (int i = 0; i < recordings.Count; i++)
        {
            var replay = new MachineReplay { Name = "Machine" + i };
            overlay.AddChild(replay);
            replay.Load(recordings[i], _machineAssets!, scene.Report, contents.Terrain);
            foreach (var c in recordings[i].Frames[0].Changes)
                if (c.State != MachineRecording.Air && BlockCollision.Top(MachineRecording.Name(c.State)) > 0) Weather.Cover(c.X - x, c.Z - z, c.Y);
            var row = new HFlowContainer();
            _previewToolbar.AddChild(row);
            string title = System.IO.Path.GetFileName(machinePaths[i]);
            row.AddChild(new Label { Text = "機器：" + (title.Length > 28 ? title[..28] + "…" : title), TooltipText = machinePaths[i] });
            var power = new CheckButton { Text = "開機", TooltipText = "撥動這台機器的開關。運轉和關機過程都是真實遊戲的錄製。" };
            row.AddChild(power);
            power.Toggled += on => replay.Switch(on);
            var look = new Button { Text = "看這台" };
            row.AddChild(look);
            look.Pressed += () => { _followedVillager = null; FollowBot = false; _target = replay.Centre; _distance = replay.Radius * 2.2f; _pitch = .35f; UpdateCamera(); };
            var state = new Label();
            row.AddChild(state);
            _machines.Add((replay, power, state));
        }
        var machineButton = new Button { Text = "加入機器錄製", TooltipText = "Shadowbox MachineRecorder 錄下的機器（.jsonl 或 .jsonl.gz），加入後可以隨時開機、關機。\n怎麼錄製見程式資料夾裡的「說明文件\\weather-and-machine-switch.md」。" };
        actions.AddChild(machineButton);
        var machineDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem,
            Filters = ["*.jsonl, *.gz ; Shadowbox 機器錄製"], UseNativeDialog = true, Title = "選擇機器錄製檔"
        };
        AddChild(machineDialog);
        machineButton.Pressed += () => machineDialog.PopupCenteredRatio(.75f);
        machineDialog.FileSelected += path =>
        {
            // The machine's blocks have to leave the static scene, so the view is built again with it included.
            VoxelPreview? next = null;
            try
            {
                next = new VoxelPreview { ShowStartHint = false };
                GetParent().AddChild(next);
                next.OpenSavedContents(contents, resources, overlays, machinePaths.Append(path));
                next.Position = Position;
                next.Size = Size;
                next.View(_target, _yaw, _pitch, _distance);
                next.SetWeather(Weather.Kind, Weather.Strength);
                next.Weather.EaseSeconds = Weather.EaseSeconds;
                next.Weather.Settle();   // no fade-in: the weather was already on screen
                next.SetTime(DayNight.Time, DayNight.Flowing, DayNight.Speed);
                next.DayNight.DayTime = DayNight.DayTime;
                next.SetLightStyle(DayNight.StyleIndex);
                next.SetEffects(DayNight.Effects);
                next.DayNight.Parked = DayNight.Parked;
                next.SaveLightPreferences();
                next.ToolbarCollapsed = ToolbarCollapsed;
                QueueFree();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
            {
                next?.QueueFree();
                labels.Text = "無法加入機器錄製：" + ex.Message;
            }
        };
        var bot = new Button { Text = "播放假人錄製", TooltipText = "Shadowbox Recorder（伺服器端錄製）錄下的 Epic Fight 假人演示 .jsonl。\n怎麼錄製見程式資料夾裡的「說明文件\\bot-recorder.md」。" };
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
                labels.Text = $"假人演示：{replay.Weapon}（{replay.Category}）· {replay.FrameCount / 20.0:0.#} 秒 · 鏡頭已移到假人旁";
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
        // Mobs and liquids play from a recording the real server made; nothing is simulated while the view is open.
        LifeRecording? life = null;
        long lifeStep = 0;
        Dictionary<(int X, int Y, int Z), SavedFluid>? liveFluids = null;
        bool fluidsDirty = false;
        ulong fluidsDrawn = 0, trimmed = 0;
        string lifeFolder = System.IO.Path.Combine(OS.GetUserDataDir(), "life");
        string lifePath = System.IO.Path.Combine(lifeFolder, LifeRecording.Key(contents) + ".jsonl.gz");
        var machineBoxes = recordings.Select(MachineReplay.Box).ToList();
        bool InMachine(double bx, double by, double bz) => machineBoxes.Any(m =>
            bx >= m.Min.X && bx < m.Max.X + 1 && by >= m.Min.Y && by < m.Max.Y + 1 && bz >= m.Min.Z && bz < m.Max.Z + 1);
        string noRecording = DescribeContents(contents) + "\n這個選區還沒有伺服器錄製：生物和液體照存檔原狀靜止顯示。" +
            "要讓牠們動起來，先用 Shadowbox 觀測模組在伺服器上錄製（做法見程式資料夾裡的「說明文件\\recorded-only.md」），再按「載入伺服器錄製」。";
        // Looking away from everything that moves pauses playback; after a while the recording itself is let go.
        float[][]? movingBounds = null;
        string? loadedFrom = null;
        bool userPaused = false, autoPaused = false, released = false, reloading = false;
        ulong unseenSince = 0;
        localButton.Pressed += () =>
        {
            if (released) { userPaused = false; Reload(); return; }
            if (life is null) return;
            if (timer.IsStopped())
            {
                userPaused = autoPaused = false;
                timer.Start();
                localButton.Text = "暫停伺服器錄製";
                actors.SetPaused(false);
                _previewNotes.Text = Note("播放伺服器錄製");
            }
            else
            {
                timer.Stop();
                userPaused = true;
                localButton.Text = "繼續伺服器錄製";
                actors.SetPaused(true);
                _previewNotes.Text = Note("伺服器錄製已暫停");
            }
        };

        // Without a recording the mobs stand where the save left them, and can still be followed.
        void ShowSaved()
        {
            actors.Apply(0, SavedActors.Of(savedEntities));
            follow.Disabled = !savedVillagers;
        }

        async void LoadLife(string? chosen)
        {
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
            labels.Text = chosen is null ? "正在尋找這個選區的伺服器錄製…" : "正在讀取伺服器錄製…";
            try
            {
                var (recording, path) = await Task.Run(() =>
                {
                    // Chosen by hand; else the newest of the copy kept from last time and those beside the world or
                    // the program (a newer take placed there replaces the kept copy); the kept copy wins a tie.
                    var paths = chosen is not null ? [chosen] : new[] { lifePath }.Where(System.IO.File.Exists)
                        .Concat(LifeRecording.Candidates(contents.Scene.Report.WorldPath, System.IO.Path.GetDirectoryName(OS.GetExecutablePath()) ?? "."))
                        .OrderByDescending(System.IO.File.GetLastWriteTimeUtc).ToArray();
                    foreach (var candidate in paths)
                    {
                        try
                        {
                            if (chosen is null && LifeRecording.Mismatch(candidate, selection) is not null) continue;
                            return (LifeRecording.Read(candidate, selection), candidate);
                        }
                        catch (Exception ex) when (chosen is null && ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException) { }
                    }
                    return ((LifeRecording?)null, (string?)null);
                });
                if (recording is not null && resources is not null)
                {
                    // Items dropped and blocks falling while the server ran are not in the save: load their textures now.
                    var wanted = recording.Kinds().SelectMany(k => MobModels.Textures(MobModels.Look(k.Id, null, k.Kind)))
                        .Where(t => !mobTextures.ContainsKey(t)).Distinct().ToArray();
                    if (wanted.Length > 0)
                    {
                        var loaded = await Task.Run(() =>
                        {
                            using var assets = new MinecraftAssets(resources, overlays);
                            return wanted.Select(t => (t, TryTexture(assets, t)?.Texture)).ToArray();
                        });
                        foreach (var (t, texture) in loaded) mobTextures[t] = texture;
                    }
                }
                if (!IsInstanceValid(this) || IsQueuedForDeletion() || selected != connection) return;
                if (recording is null)
                {
                    labels.Text = noRecording;
                    ShowSaved();
                    return;
                }
                if (path != lifePath)
                    try
                    {
                        // Kept, so that the selection plays at once next time even if the file is moved.
                        Directory.CreateDirectory(lifeFolder);
                        System.IO.File.Copy(path!, lifePath, true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                life = recording;
                lifeStep = 0;
                movingBounds = recording.MovingBounds();
                loadedFrom = System.IO.File.Exists(lifePath) ? lifePath : path;
                userPaused = autoPaused = released = false;
                LifeState = "playing";
                LifeMovers = recording.MoverCount;
                liveFluids = recording.Fluids.Where(f => !InMachine(f.Block.X, f.Block.Y, f.Block.Z))
                    .ToDictionary(f => (f.Block.X, f.Block.Y, f.Block.Z));
                fluidsDirty = true;
                timer.WaitTime = recording.StepSeconds;
                timer.Start();
                localButton.Disabled = false;
                localButton.Text = "暫停伺服器錄製";
                localButton.TooltipText = $"錄製檔：{lifePath}\n錄製長度 {recording.Seconds:0} 秒，來回播放。";
                _previewNotes.Text = Note("播放伺服器錄製");
                Callable.From(TrimMemory).CallDeferred();
            }
            catch (Exception ex)
            {
                if (IsInstanceValid(this) && !IsQueuedForDeletion() && selected == connection)
                {
                    labels.Text = "無法讀取伺服器錄製：" + ex.Message;
                    ShowSaved();
                }
            }
        }

        bool MovingInView()
        {
            if (movingBounds is null || _camera is null) return false;
            var planes = _camera.GetFrustum();
            var eye = _camera.GlobalPosition;
            // Beyond this distance a one-block mob is under about 1.5 pixels tall: too small to make out.
            float far = GetViewport().GetVisibleRect().Size.Y / (2 * Mathf.Tan(Mathf.DegToRad(_camera.Fov) / 2) * 1.5f);
            foreach (var b in movingBounds)
            {
                var min = new Vector3(b[0] - x, b[1], b[2] - z);
                var max = new Vector3(b[3] - x, b[4], b[5] - z);
                if (eye.Clamp(min, max).DistanceTo(eye) > far) continue;
                bool inside = true;
                foreach (var plane in planes)
                {
                    // The box corner furthest inside this plane; if even that is outside, so is the box.
                    var corner = new Vector3(plane.Normal.X > 0 ? min.X : max.X, plane.Normal.Y > 0 ? min.Y : max.Y, plane.Normal.Z > 0 ? min.Z : max.Z);
                    if (plane.IsPointOver(corner)) { inside = false; break; }
                }
                if (inside) return true;
            }
            return false;
        }

        void Resume()
        {
            autoPaused = false;
            if (life is null || userPaused) return;
            LifeState = "playing";
            timer.Start();
            actors.SetPaused(false);
            localButton.Text = "暫停伺服器錄製";
            _previewNotes.Text = Note("播放伺服器錄製");
        }

        async void Reload()
        {
            if (reloading || loadedFrom is null) return;
            reloading = true;
            int selected = connection;
            labels.Text = "鏡頭對回會動的東西：正在重新讀取伺服器錄製…";
            try
            {
                var recording = await Task.Run(() => LifeRecording.Read(loadedFrom, selection));
                if (!IsInstanceValid(this) || IsQueuedForDeletion() || selected != connection) return;
                life = recording;
                released = false;
                Resume();
                Callable.From(TrimMemory).CallDeferred();   // reading leaves a few hundred MB of garbage
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                if (IsInstanceValid(this)) labels.Text = "無法重新讀取伺服器錄製：" + ex.Message;
            }
            finally { reloading = false; }
        }

        var sight = new Godot.Timer { WaitTime = 1, Autostart = true };
        AddChild(sight);
        sight.Timeout += () =>
        {
            if (movingBounds is null || observationPath is not null || userPaused) return;
            ulong now = Time.GetTicksMsec();
            if (MovingInView())
            {
                unseenSince = 0;
                if (released) Reload();
                else if (autoPaused) Resume();
                return;
            }
            if (life is not null && !timer.IsStopped())
            {
                timer.Stop();
                actors.SetPaused(true);
                autoPaused = true;
                LifeState = "paused";
                unseenSince = now;
                localButton.Text = "繼續伺服器錄製";
                _previewNotes.Text = Note("鏡頭沒有對著會動的東西，播放已暫停");
            }
            if (autoPaused && life is { } held && !released && now - unseenSince >= ReleaseAfterSeconds * 1000)
            {
                long bytes = held.TrackBytes;
                life = null;
                released = true;
                LifeState = "released";
                Callable.From(TrimMemory).CallDeferred();
                labels.Text = DescribeContents(contents) + $"\n鏡頭沒有對著會動的東西：播放已暫停，已釋放錄製資料（約 {bytes / 1048576.0:0} MB）。" +
                    "鏡頭對回生物或液體時會自動接著播。";
            }
        };

        void DrawFluids()
        {
            fluidsDirty = false;
            fluidsDrawn = Time.GetTicksMsec();
            var built = SavedContentsPreview.Build(contents with
            {
                Fluids = liveFluids!.Values.ToList(), Scene = contents.Scene with { BlockEntities = [] }
            }, x, z, includeEntities: false, fluidSkins: fluidSkins);
            var fresh = built.GetNode<Node3D>("SavedFluids");
            built.RemoveChild(fresh);
            built.Free();
            if (visual.GetNodeOrNull<Node3D>("SavedFluids") is { } old)
            {
                visual.RemoveChild(old);
                old.QueueFree();
            }
            visual.AddChild(fresh);
            // A full liquid mesh (100k+ cells) leaves a lot behind; give it back, but not more than every 10 s.
            if (fluidsDrawn - trimmed >= 10000 || trimmed == 0)
            {
                trimmed = fluidsDrawn;
                Callable.From(TrimMemory).CallDeferred();
            }
        }

        var load = new Button { Text = "載入伺服器錄製", TooltipText = "選擇 Shadowbox 觀測模組在伺服器上錄下的 " + LifeRecording.FileName + "。\n怎麼錄製見程式資料夾裡的「說明文件\\recorded-only.md」。" };
        actions.AddChild(load);
        var lifeDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem,
            Filters = ["*.jsonl.gz, *.jsonl ; Shadowbox 伺服器錄製"], UseNativeDialog = true, Title = "選擇伺服器錄製檔"
        };
        AddChild(lifeDialog);
        load.Pressed += () => lifeDialog.PopupCenteredRatio(.75f);
        lifeDialog.FileSelected += path => LoadLife(path);
        // Entering a selection brings everything with it: the recording starts without being asked.
        // A moment later, so that what loading left behind has gone back to the system first.
        if (AutoPlayLife)
        {
            var soon = new Godot.Timer { WaitTime = 1, OneShot = true, Autostart = true };
            AddChild(soon);
            soon.Timeout += () =>
            {
                soon.QueueFree();
                if (life is null && observationPath is null) LoadLife(null);
            };
        }
        dialog.FileSelected += path =>
        {
            observationPath = path;
            connection++;
            life = null;
            localButton.Disabled = true;
            localButton.Text = "播放伺服器錄製";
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
            if (life is { } playing && observationPath is null)
            {
                var sample = playing.Sample(lifeStep);
                if (machineBoxes.Count > 0) sample = sample.Where(e => !InMachine(e.X, e.Y, e.Z)).ToArray();
                actors.Apply(playing.Tick(lifeStep), sample);
                foreach (var (cell, now) in playing.FluidsAt(lifeStep))
                {
                    if (InMachine(cell.X, cell.Y, cell.Z)) continue;
                    if (now is null) fluidsDirty |= liveFluids!.Remove(cell);
                    else { liveFluids![cell] = now; fluidsDirty = true; }
                }
                lifeStep++;
                if (fluidsDirty && Time.GetTicksMsec() - fluidsDrawn >= 1000) DrawFluids();
                int villagers = sample.Count(e => e.Id == "minecraft:villager");
                follow.Disabled = villagers == 0;
                var blockEntities = scene.BlockEntities ?? [];
                double cycle = playing.Seconds * 2;
                string text = $"伺服器錄製 {lifeStep * playing.StepSeconds % cycle:0} / {cycle:0} 秒（來回播放） · " +
                    $"會動的實體 {playing.MoverCount:N0} · 本次移動村民 {actors.MovingVillagers:N0}\n" +
                    $"實體 {sample.Length:N0}（村民 {villagers:N0}） · 方塊實體 {blockEntities.Count:N0}" +
                    $"（箱子 {blockEntities.Count(e => SavedContentsPreview.IsChest(e.Id)):N0}） · 液體格 {liveFluids!.Count:N0}" +
                    $"（伺服器錄製，變化 {playing.FluidChangeCount:N0} 次）";
                if (labels.Text != text) labels.Text = text;
                return;
            }
            if (busy) return;
            string? path = observationPath;
            if (path is null) return;
            int selected = connection;
            busy = true;
            try
            {
                var file = new FileInfo(path!);
                if (!file.Exists) throw new FileNotFoundException("找不到即時觀測檔。");
                var stamp = (file.LastWriteTimeUtc, file.Length);
                if (stamp == lastFile)
                {
                    if (lastFrameTime != 0 && Time.GetTicksMsec() - lastFrameTime > 5000)
                        _previewNotes.Text = Note("等候伺服器下一次更新");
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
                _previewNotes.Text = Note("Forge 即時觀測");
                follow.Disabled = !frame.Entities.Any(e => e.Id == "minecraft:villager");
                labels.Text = $"Minecraft tick {frame.GameTick:N0} · 區塊 {frame.LoadedChunks}/{frame.RequestedChunks} · " +
                    $"本次移動村民 {actors.MovingVillagers:N0}\n" + DescribeContents(observed);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                if (IsInstanceValid(this) && !IsQueuedForDeletion() && selected == connection)
                    labels.Text = "等候 Minecraft 觀測：" + ex.Message;
            }
            finally { busy = false; }
        };

        void ReplaceVisual(SavedWorldContents display, bool refreshFluids)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var counted = new Counted(() => { VisualRebuilds++; VisualRebuildMilliseconds += watch.Elapsed.TotalMilliseconds; });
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

    /// <summary>How often the liquids and block entities were drawn again, and the time that took.</summary>
    public int VisualRebuilds { get; private set; }
    public double VisualRebuildMilliseconds { get; private set; }
    private sealed class Counted(Action done) : IDisposable { public void Dispose() => done(); }
    /// <summary>The memory readout at the right of the weather row.</summary>
    public MemoryMeter Memory { get; private set; } = null!;
    private Button? _localButton;
    /// <summary>Seconds of looking away from everything that moves before the recording is let go (playback pauses at once).</summary>
    public static double ReleaseAfterSeconds { get; set; } = 10;
    /// <summary>"none", "playing", "paused" (looked away) or "released" (recording let go).</summary>
    public string LifeState { get; private set; } = "none";
    /// <summary>Look for this selection's server recording as soon as it opens, and play it if there is one.</summary>
    public static bool AutoPlayLife { get; set; } = true;
    /// <summary>Mobs that walk in the recording being played; 0 until one is.</summary>
    public int LifeMovers { get; private set; }
    /// <summary>Villagers that moved in the latest sample shown.</summary>
    public int MovingVillagers => _liveActors?.MovingVillagers ?? 0;
    /// <summary>Presses 「暫停／繼續伺服器錄製」, as the user would.</summary>
    public void ToggleRecording() => _localButton?.EmitSignal(BaseButton.SignalName.Pressed);

    private Image? _weatherRain, _weatherSnow;
    private Texture2D? _sunTexture, _moonTexture;
    private double _startTime = DayCycle.Noon;
    private bool _startFromSave;
    private OptionButton _speed = null!, _lightStyle = null!;
    private readonly List<Button> _timePresets = [];
    private HSlider _timeSlider = null!;
    private CheckButton _timeFlow = null!;
    private Label _clock = null!, _timeHint = null!, _noDayNight = null!;
    private ulong _timeHintUntil;
    private PanelContainer? _toolbarPanel;
    private Control? _toolbarBody;
    private Button? _collapse;
    /// <summary>Time of day and the 「光影」 style of this view.</summary>
    public DayNight DayNight { get; } = new() { Name = "DayNight" };
    private static readonly (string Name, long Ticks)[] TimePresets =
        [("日出", DayCycle.Sunrise), ("中午", DayCycle.Noon), ("日落", DayCycle.Sunset), ("午夜", DayCycle.Midnight)];
    private static readonly (string Name, double Speed)[] Speeds =
        [("1×（一天 20 分鐘）", 1), ("10×（一天 2 分鐘）", 10), ("60×（一天 20 秒）", 60)];

    /// <summary>The time the world was saved at (level.dat DayTime, days included), or null when it cannot be read.</summary>
    private static double? StartTime(string world)
    {
        try
        {
            if (WorldMetadata.Read(System.IO.Path.Combine(world, "level.dat")).DayTime is long day) return Math.Max(0, day);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    /// <summary>The slider runs by the clock, 00:00 at the left; tick 0 is 06:00.</summary>
    private static double SliderValue(double ticks) => (ticks + 6000) % DayCycle.DayLength;
    private static double SliderTicks(double value) => (value + DayCycle.DayLength - 6000) % DayCycle.DayLength;

    /// <summary>Say 「你離開時是…」 on opening; off for a window that is reopened and takes over the previous one's time.</summary>
    public bool ShowStartHint { get; set; } = true;

    /// <summary>Whether the toolbar is folded down to its title row (Tab or F1).</summary>
    public bool ToolbarCollapsed
    {
        get => _toolbarBody is { Visible: false };
        set
        {
            if (_toolbarBody is null || _toolbarPanel is null || _collapse is null) return;
            _toolbarBody.Visible = !value;
            _collapse.Text = value ? "展開工具列 ▼" : "收起工具列 ▲";
            // A container grows to fit by itself but does not shrink: ask for the smallest size again.
            var panel = _toolbarPanel;
            Callable.From(() => { if (IsInstanceValid(panel)) panel.Size = new Vector2(panel.Size.X, 0); }).CallDeferred();
        }
    }

    /// <summary>Greys out what has no effect: the time row under 「不套用光照」, the speed while time stands still.</summary>
    private void UpdateTimeControls()
    {
        if (_timeFlow is null) return;
        bool lit = DayNight.Style.Enabled;
        foreach (var button in _timePresets) button.Disabled = !lit;
        _timeSlider.Editable = lit;
        _timeSlider.Modulate = lit ? Colors.White : new Color(1, 1, 1, .4f);
        _timeFlow.Disabled = !lit;
        _speed.Disabled = !lit || !DayNight.Flowing;
        _clock.Visible = lit;
        _noDayNight.Visible = !lit;
        // The start hint suggests the time buttons; with them greyed out it would only confuse.
        if (!lit && _timeHint is not null) _timeHint.Visible = false;
    }

    /// <summary>Sets the time of day (ticks, 6000 = noon), whether it flows and how fast, as the 「時間」 row does.</summary>
    public void SetTime(double ticks, bool flowing, double speed = 1)
    {
        DayNight.Time = ticks;
        DayNight.Flowing = flowing;
        DayNight.Speed = speed;
        if (_timeFlow is null) return;
        _timeFlow.SetPressedNoSignal(flowing);
        int index = Array.FindIndex(Speeds, s => s.Speed == speed);
        if (index >= 0) _speed.Selected = index;
        _timeSlider.SetValueNoSignal(SliderValue(DayNight.Time));
        UpdateTimeControls();
    }

    /// <summary>
    /// Picks a 「光影」 style by index into <see cref="LightStyle.All"/>: 0 原版, 1 柔和, 2 暖色夜晚, 3 不套用光照,
    /// 4 高品質, 5 高品質・電影感. The 「光影效果」 switches follow the style.
    /// </summary>
    public void SetLightStyle(int index)
    {
        ClearFallbackNote();   // a style picked by hand answers the 「這次先用原版」 note
        DayNight.StyleIndex = index;
        UpdateTimeControls();
        UpdateEffectControls();
        SaveLightPreferences();
    }

    /// <summary>Sets the 「光影效果」 switches (kept until another lit style is chosen), as the checkboxes do.</summary>
    public void SetEffects(ShaderEffects effects)
    {
        DayNight.Effects = effects;
        UpdateEffectControls();
        SaveLightPreferences();
    }

    /// <summary>
    /// Where the last 「光影」 choice is kept between runs (<see cref="LightPreferences"/>); null turns remembering off
    /// (tests and measurements).
    /// </summary>
    public static string? LightPreferencesPath { get; set; } = "user://light.cfg";

    /// <summary>The graphics this runs on; tests may set it. Detected once from Godot's adapter name and type.</summary>
    public static GpuClass Gpu
    {
        get => _gpu ??= Shadowbox.Core.Gpu.Classify(RenderingServer.GetVideoAdapterName(), (int)RenderingServer.GetVideoAdapterType());
        set => _gpu = value;
    }
    private static GpuClass? _gpu;

    /// <summary>The remembered choice, or the default when there is none.</summary>
    public static LightPreferences LoadLightPreferences()
    {
        if (LightPreferencesPath is not { } path) return LightPreferences.Default;
        var config = new ConfigFile();
        return config.Load(path) == Error.Ok ? LightPreferences.Parse(config.GetValue("light", "choice", "").AsString()) : LightPreferences.Default;
    }

    private void SaveLightPreferences()
    {
        if (LightPreferencesPath is not { } path || _restoringPreferences) return;
        var config = new ConfigFile();
        config.SetValue("light", "choice", new LightPreferences(DayNight.StyleIndex, DayNight.Effects, DayNight.Parked).Format());
        config.Save(path);
    }
    private bool _restoringPreferences;

    /// <summary>Applies the remembered 「光影」 choice; on likely slow graphics a high-quality one falls back to 原版.</summary>
    private void RestoreLightPreferences()
    {
        if (LightPreferencesPath is null) return;
        var (applied, fellBack) = LoadLightPreferences().Restore(Gpu);
        _restoringPreferences = true;
        DayNight.StyleIndex = applied.Style;
        DayNight.Effects = applied.Effects;
        DayNight.Parked = applied.Parked;   // after the style: picking a style drops what was parked
        _restoringPreferences = false;
        if (fellBack)
        {
            _fallbackNote = "上次用的光影效果在這台電腦（軟體繪圖）上很慢，這次先用原版；可以在「光影」選回來。";
            // Said where it is seen at once: in the start hint (about 15 s) and beside 「光影效果」 until a style is picked.
            if (_timeHint is not null)
            {
                _timeHint.Text = (_timeHint.Text + " " + _fallbackNote).Trim();
                _timeHint.Visible = true;
                _timeHintUntil = Time.GetTicksMsec() + 15000;
            }
            SaveLightPreferences();   // said once: next time 原版 is what is remembered (the old choice stays parked)
        }
    }
    private string _fallbackNote = "";

    /// <summary>A 16-pixel empty check box: a 1-pixel white outline and a faint fill, at the given opacities.</summary>
    private static ImageTexture BoxIcon(float outline, float fill)
    {
        var image = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
        for (int y = 1; y < 15; y++)
            for (int x = 1; x < 15; x++)
            {
                bool edge = x == 1 || x == 14 || y == 1 || y == 14;
                bool corner = (x == 1 || x == 14) && (y == 1 || y == 14);   // a hint of rounding
                image.SetPixel(x, y, new Color(1, 1, 1, corner ? outline * .4f : edge ? outline : fill));
            }
        return ImageTexture.CreateFromImage(image);
    }

    private void ClearFallbackNote()
    {
        if (_fallbackNote == "") return;
        if (_timeHint is not null) _timeHint.Text = _timeHint.Text.Replace(_fallbackNote, "").Trim();
        _fallbackNote = "";
    }

    private readonly List<(CheckBox Box, Func<ShaderEffects, bool> Get, Func<ShaderEffects, bool, ShaderEffects> Set)> _effectBoxes = [];
    private OptionButton? _shadowQuality;
    private Label? _shadowQualityLabel;
    private Label? _effectsNote;
    private HFlowContainer? _effectsRow;
    private Label? _effectsWarning;
    private bool _shadowsReachView = true;

    /// <summary>Text of the cost note under the 「光影效果」 switches: the numbers measured (docs/shaders.md).</summary>
    public const string CostNote = "光影效果會多用約 80～150 MB 記憶體；沒有獨立顯示卡時 FPS 約剩一半到三分之二。";

    /// <summary>
    /// Shows the switches as they are (greyed, not cleared, under 「不套用光照」), the style menu with 「（自訂）」 when
    /// the switches differ from the style's own, and the notes: cost, slow graphics, shadows out of reach.
    /// </summary>
    private void UpdateEffectControls()
    {
        if (_shadowQuality is null) return;
        var effects = DayNight.Effects;
        bool lit = DayNight.Style.Enabled;
        foreach (var (box, get, _) in _effectBoxes)
        {
            box.SetPressedNoSignal(get(effects));
            box.Disabled = !lit;
        }
        _shadowQuality.Selected = (int)effects.Quality;
        _shadowQuality.Disabled = !lit || !effects.Shadows;
        if (_shadowQualityLabel is not null) _shadowQualityLabel.Modulate = _shadowQuality.Disabled ? new Color(1, 1, 1, .45f) : Colors.White;
        if (_lightStyle is not null)
        {
            for (int i = 0; i < _lightStyle.ItemCount; i++)
            {
                int id = _lightStyle.GetItemId(i);
                var style = LightStyle.All[id];
                string text = style.Name;
                if (id == DayNight.StyleIndex && effects.IsCustomFor(style)) text += "・自訂";
                _lightStyle.SetItemText(i, text);
            }
            _lightStyle.Selected = _lightStyle.GetItemIndex(DayNight.StyleIndex);
        }
        var active = DayNight.ActiveEffects;
        _shadowsReachView = DayNight.ShadowsReachView;
        bool far = active.Shadows && !_shadowsReachView;
        bool slowHere = Shadowbox.Core.Gpu.LikelySlow(Gpu) && active.Any;
        if (_effectsNote is not null)
        {
            var lines = new List<string>();
            if (_fallbackNote != "") lines.Add(_fallbackNote);
            if (!lit) lines.Add(DayNight.Parked is { } parked
                ? $"「不套用光照」時不能用光影效果；開關會保留，選回「{LightStyle.All[parked.Style].Name}」時恢復，選別的風格則用那個風格的預設。"
                : "「不套用光照」時不能用光影效果。");
            if (far)
            {
                var settings = ShadowSettings.For(effects.Quality);
                lines.Add($"遠處沒有陰影；靠近一點會更清楚（鏡頭離畫面中心約 {DayNight.ViewDistance:0} 格，陰影畫到 {settings.Reach(DayNight.ViewDistance):0} 格）。");
            }
            if (active.Any)
                lines.Add(!slowHere ? CostNote : Gpu == GpuClass.Software
                    ? "這台電腦沒有獨立顯示卡（軟體繪圖）：FPS 約剩一半到三分之二，記憶體多約 80～150 MB。"
                    : "這台電腦用內建顯示晶片（還沒實測過）：可能會慢，記憶體多約 80～150 MB。");
            _effectsNote.Text = string.Join("\n", lines);
            _effectsNote.Visible = _effectsRow is { Visible: true } && _effectsNote.Text != "";
        }
        if (_effectsWarning is not null)
        {
            _effectsWarning.Text = _fallbackNote != "" ? "這次先用原版" : slowHere ? "可能很慢" : far ? "遠處沒有陰影" : "";
            _effectsWarning.Visible = _effectsWarning.Text != "";
            _effectsWarning.TooltipText = _fallbackNote != "" ? _fallbackNote : _effectsNote?.Text ?? "";
        }
    }
    private readonly Dictionary<string, Image> _particlePixels = new();
    private MinecraftAssets? _machineAssets;
    private readonly List<(MachineReplay Replay, CheckButton Power, Label State)> _machines = [];
    private OptionButton _weatherKind = null!;
    private HSlider _weatherStrength = null!;
    private Label _weatherState = null!;
    /// <summary>The weather of this view; change it at any time with <see cref="SetWeather"/>.</summary>
    public Weather Weather { get; } = new() { Name = "Weather" };
    internal IReadOnlyList<MachineReplay> Machines => _machines.Select(m => m.Replay).ToList();

    public void SetWeather(WeatherKind kind, float strength = 1)
    {
        Weather.Set(kind, strength);
        _weatherKind.Selected = (int)kind;
        _weatherStrength.SetValueNoSignal(strength * 100);
    }

    /// <summary>Switches a machine in the scene on or off, as its row's switch does.</summary>
    public void SwitchMachine(int index, bool on) => _machines[index].Power.ButtonPressed = on;

    /// <summary>Points the camera: target in scene coordinates, angles in radians.</summary>
    public void View(Vector3 target, float yaw, float pitch, float distance)
    {
        _followedVillager = null;
        FollowBot = false;
        (_target, _yaw, _pitch, _distance) = (target, yaw, pitch, distance);
        UpdateCamera();
    }

    private static string Describe(MachineReplay machine) => machine.Phase switch
    {
        MachinePhase.Off => machine.On ? "啟動中" : "已停機",
        MachinePhase.Starting => machine.On ? "啟動中" : $"啟動中 · 啟動完成後關機（約 {machine.PendingSeconds:0} 秒）",
        MachinePhase.Running => machine.On ? $"運轉中 · TNT {machine.TntCount} · 掉落物 {machine.ItemCount}"
            : $"運轉中 · {machine.PendingSeconds:0.0} 秒後撥桿關機",
        _ => machine.On ? $"關機中 · 停穩後再開機（約 {machine.PendingSeconds:0} 秒）" : $"關機中 · 剩餘 TNT {machine.TntCount}"
    };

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
        var particles = new SpriteParticles { Name = "WeatherParticles" };
        particles.Configure(id => _particlePixels.GetValueOrDefault(id));
        world.AddChild(particles);
        world.AddChild(Weather);
        Weather.Configure(environment.Environment, _weatherRain, _weatherSnow, particles);
        var sun=new DirectionalLight3D { RotationDegrees=new Vector3(-55,-30,0),LightEnergy=0.8f }; world.AddChild(sun);
        world.AddChild(DayNight);
        DayNight.DayTime=_startTime;
        DayNight.Configure(environment.Environment, Weather, sun, _sunTexture, _moonTexture);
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
        var panel=new PanelContainer();layer.AddChild(panel);_toolbarPanel=panel;
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);panel.OffsetLeft=16;panel.OffsetRight=-16;panel.OffsetTop=12;
        panel.AddThemeStyleboxOverride("panel",new StyleBoxFlat { BgColor=new Color(0.05f,0.08f,0.12f,0.86f),ContentMarginLeft=12,ContentMarginRight=12,ContentMarginTop=8,ContentMarginBottom=8 });
        var outer=new VBoxContainer();panel.AddChild(outer);
        outer.Theme=new Theme { DefaultFont=new SystemFont { FontNames=new[]{"Microsoft JhengHei","Noto Sans CJK TC","sans-serif"} },DefaultFontSize=16 };
        // The default empty check box is nearly invisible on the dark toolbar (and gone when greyed): draw it with a light
        // outline, fainter but still there when disabled.
        outer.Theme.SetIcon("unchecked","CheckBox",BoxIcon(.6f,.08f));
        outer.Theme.SetIcon("unchecked_disabled","CheckBox",BoxIcon(.3f,.03f));
        // The title row stays when the toolbar is folded; everything else is in the body.
        var header=new HBoxContainer();outer.AddChild(header);
        // The fold button comes first and the title clips, so the button stays on screen in the narrowest window.
        _collapse=new Button { Text="收起工具列 ▲",TooltipText="把工具列收成一行，讓出畫面（快捷鍵：Tab 或 F1）",FocusMode=Control.FocusModeEnum.None };
        header.AddChild(_collapse);
        header.AddChild(new Label { Text=description,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,ClipText=true,TooltipText=description,MouseFilter=Control.MouseFilterEnum.Pass });
        _collapse.Pressed+=()=>ToolbarCollapsed=!ToolbarCollapsed;
        var toolbar=new VBoxContainer();outer.AddChild(toolbar);_previewToolbar=toolbar;_toolbarBody=toolbar;
        toolbar.AddChild(new Label { Text="左鍵或右鍵拖曳：旋轉 · 中鍵拖曳：平移 · 滾輪：縮放 · WASD：移動 · 空白鍵／Shift（或 E／Q）：升降 · Tab：收起工具列",AutowrapMode=TextServer.AutowrapMode.WordSmart });
        _previewNotes = new Label { Text=notes,Visible=notes.Length>0,AutowrapMode=TextServer.AutowrapMode.WordSmart,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill };
        toolbar.AddChild(_previewNotes);
        var buttons=new HFlowContainer();toolbar.AddChild(buttons);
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
        // Rows are flow containers of small groups: in a narrow window a group moves to the next line, never off screen.
        var weatherRow=new HFlowContainer();toolbar.AddChild(weatherRow);
        var weatherGroup=new HBoxContainer();weatherRow.AddChild(weatherGroup);
        weatherGroup.AddChild(new Label { Text="天氣" });
        _weatherKind=new OptionButton { TooltipText="隨時切換；和遊戲一樣約 5 秒漸變。下雨時寒冷生態域下雪、乾燥生態域不下；選「下雪」則全區下雪。" };
        foreach(var name in new[]{"晴天","下雨","雷雨","下雪"})_weatherKind.AddItem(name);
        weatherGroup.AddChild(_weatherKind);
        var strengthGroup=new HBoxContainer();weatherRow.AddChild(strengthGroup);
        strengthGroup.AddChild(new Label { Text="強度" });
        _weatherStrength=new HSlider { MinValue=10,MaxValue=100,Step=5,Value=100,CustomMinimumSize=new Vector2(140,0),SizeFlagsVertical=Control.SizeFlags.ShrinkCenter };
        strengthGroup.AddChild(_weatherStrength);
        _weatherState=new Label();strengthGroup.AddChild(_weatherState);
        Memory=new MemoryMeter { Name="Memory" };weatherRow.AddChild(Memory);
        var timeRow=new HFlowContainer();toolbar.AddChild(timeRow);
        var presets=new HBoxContainer();timeRow.AddChild(presets);
        presets.AddChild(new Label { Text="時間" });
        foreach(var (name,ticks) in TimePresets)
        {
            var preset=new Button { Text=name,TooltipText=$"跳到{name}（{DayCycle.Clock(ticks)}）" };
            presets.AddChild(preset);_timePresets.Add(preset);
            preset.Pressed+=()=>{DayNight.Time=ticks;_timeSlider.SetValueNoSignal(SliderValue(DayNight.Time));};
        }
        var clockGroup=new HBoxContainer();timeRow.AddChild(clockGroup);
        _timeSlider=new HSlider { MinValue=0,MaxValue=DayCycle.DayLength-1,Step=10,Value=SliderValue(DayNight.Time),CustomMinimumSize=new Vector2(180,0),SizeFlagsVertical=Control.SizeFlags.ShrinkCenter,
            TooltipText="拖曳調整時間：最左邊 00:00，中間 12:00，最右邊 24:00。" };
        // A visible track even near 00:00, where the filled part is next to nothing.
        _timeSlider.AddThemeStyleboxOverride("slider",new StyleBoxFlat { BgColor=new Color(1,1,1,.35f),ContentMarginTop=3,ContentMarginBottom=3,CornerRadiusTopLeft=2,CornerRadiusTopRight=2,CornerRadiusBottomLeft=2,CornerRadiusBottomRight=2 });
        clockGroup.AddChild(_timeSlider);
        _clock=new Label { Text=DayCycle.Clock(DayNight.Time),CustomMinimumSize=new Vector2(56,0) };clockGroup.AddChild(_clock);
        _noDayNight=new Label { Text="此風格不分日夜",Visible=false };clockGroup.AddChild(_noDayNight);
        var flowGroup=new HBoxContainer();timeRow.AddChild(flowGroup);
        _timeFlow=new CheckButton { Text="時間流動",ButtonPressed=DayNight.Flowing,TooltipText="讓日夜自己轉。1× 和遊戲一樣，一天 20 分鐘。" };
        flowGroup.AddChild(_timeFlow);
        _speed=new OptionButton { TooltipText="時間流動的速度（關掉「時間流動」時不能選）" };
        foreach(var (name,_) in Speeds)_speed.AddItem(name);
        flowGroup.AddChild(_speed);
        var styleGroup=new HBoxContainer();timeRow.AddChild(styleGroup);
        styleGroup.AddChild(new Label { Text="光影" });
        _lightStyle=new OptionButton { TooltipText="原版：和遊戲預設亮度一樣。柔和：陰影較淺、帶一點暖色和薄霧。暖色夜晚：火把更暖、夜色更藍。\n高品質：加上太陽／月亮陰影、植物擺動、水面反光、泛光等「光影效果」（類似光影包，Shader pack），建議有獨立顯示卡。高品質・電影感：陰影更深、對比和泛光更強。\n不套用光照：全部照亮，不分日夜。\n代價："+CostNote+"\n換風格時，「光影效果」的開關會回到那個風格的預設（從「不套用光照」切回原來的風格時恢復原本的開關）；自己改過開關時，風格名稱後面會顯示「・自訂」。\n明暗用存檔裡記下的天空光和方塊光。" };
        foreach(int id in LightStyle.MenuOrder)_lightStyle.AddItem(LightStyle.All[id].Name,id);
        _lightStyle.Selected=_lightStyle.GetItemIndex(DayNight.StyleIndex);
        styleGroup.AddChild(_lightStyle);
        var effectsToggle=new Button { Text="光影效果 ▼",TooltipText="展開或收起各項光影效果的開關（陰影、植物擺動、水面、泛光、光束、薄霧）" };
        styleGroup.AddChild(effectsToggle);
        // Stays visible with the row folded away: slow graphics, or shadows that do not reach what is on screen.
        _effectsWarning=new Label { Modulate=new Color("ffd08a"),Visible=false };styleGroup.AddChild(_effectsWarning);
        // 「光影效果」: one switch per effect, folded away by default. Each is a uniform or Environment change.
        var effectsRow=new HFlowContainer { Visible=false };toolbar.AddChild(effectsRow);_effectsRow=effectsRow;
        effectsToggle.Pressed+=()=>{effectsRow.Visible=!effectsRow.Visible;effectsToggle.Text=effectsRow.Visible?"光影效果 ▲":"光影效果 ▼";UpdateEffectControls();};
        void Effect(string name,string tip,Func<ShaderEffects,bool> get,Func<ShaderEffects,bool,ShaderEffects> set)
        {
            var box=new CheckBox { Text=name,TooltipText=tip,FocusMode=Control.FocusModeEnum.None };
            effectsRow.AddChild(box);_effectBoxes.Add((box,get,set));
            box.Toggled+=on=>SetEffects(set(DayNight.Effects,on));
        }
        Effect("陰影","陰影（Shadows）：太陽照出的陰影；晚上是月亮，月亮的影子比較淡。屋內、洞穴這些存檔裡照不到天空的地方本來就暗，不受影響。日出日落和下雨時陰影變淡，雷雨時沒有。\n開陰影時，太陽的路線會往南偏約 25°，讓中午也看得到影子（遊戲裡中午的太陽在正上方）。\n陰影只畫到鏡頭附近（看陰影品質），鏡頭太遠時要靠近一點。",e=>e.Shadows,(e,on)=>e with { Shadows=on });
        var qualityGroup=new HBoxContainer();effectsRow.AddChild(qualityGroup);
        _shadowQualityLabel=new Label { Text="陰影品質" };qualityGroup.AddChild(_shadowQualityLabel);
        _shadowQuality=new OptionButton { TooltipText="陰影品質（Shadow quality）。低：512 像素，鏡頭附近 40～64 格。中：2048 像素，96～256 格。高：4096 像素，160～384 格。鏡頭拉遠時陰影範圍跟著變大（但比較粗）。越高越清楚，也越慢、越佔記憶體。",FocusMode=Control.FocusModeEnum.None };
        foreach(var name in new[]{"低","中","高"})_shadowQuality.AddItem(name);
        qualityGroup.AddChild(_shadowQuality);
        _shadowQuality.ItemSelected+=index=>SetEffects(DayNight.Effects with { Quality=(ShadowQuality)(int)index });
        Effect("植物擺動","植物擺動（Waving plants）：樹葉、草、花、作物、藤蔓和海草隨風擺動；下雨、雷雨時擺得更大。",e=>e.Waving,(e,on)=>e with { Waving=on });
        Effect("水面","水面（Water）：水面有波紋，斜看時映出天空，看得到太陽的細碎反光；從上往下看仍然透明。",e=>e.Water,(e,on)=>e with { Water=on });
        Effect("泛光","泛光（Bloom）：太陽、岩漿、螢石、火把等發光的東西周圍有柔和的光暈。",e=>e.Bloom,(e,on)=>e with { Bloom=on });
        Effect("光束","光束（God rays，只在天空）：太陽低的時候，天空中從太陽散開的光芒；只畫在天空上，不會從樹葉縫隙照到地面。",e=>e.SunShafts,(e,on)=>e with { SunShafts=on });
        Effect("薄霧","薄霧（Haze／Fog）：遠處淡淡的霧，清晨和黃昏比較濃，朝太陽的方向偏暖。鏡頭正在看的地方保持清楚，只有更遠的地方變淡。",e=>e.Haze,(e,on)=>e with { Haze=on });
        // Under the switches, wrapping to the window's width (a narrow window must not get wider).
        _effectsNote=new Label { Modulate=new Color("c8d4e0"),AutowrapMode=TextServer.AutowrapMode.WordSmart,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,Visible=false };toolbar.AddChild(_effectsNote);
        // Where the day starts: said for a moment beside the time row, since opening at night can look like a fault.
        _timeHint=new Label { Modulate=new Color("ffe9a8"),AutowrapMode=TextServer.AutowrapMode.WordSmart };toolbar.AddChild(_timeHint);
        _timeHint.Text=_startFromSave
            ? $"你離開時是第 {(long)(DayNight.DayTime/DayCycle.DayLength)+1:N0} 天 {DayCycle.Clock(DayNight.Time)}，從那時開始；可以按「中午」等按鈕換時間。"
            : "讀不到存檔的時間，從中午開始。";
        _timeHint.Visible=contentsRoot is not null&&ShowStartHint;
        _timeHintUntil=Time.GetTicksMsec()+15000;
        _timeSlider.ValueChanged+=value=>DayNight.Time=SliderTicks(value);
        _timeFlow.Toggled+=on=>{DayNight.Flowing=on;UpdateTimeControls();};
        _speed.ItemSelected+=index=>DayNight.Speed=Speeds[index].Speed;
        _lightStyle.ItemSelected+=index=>SetLightStyle(_lightStyle.GetItemId((int)index));
        FocusEntered+=DayNight.Refresh;
        RestoreLightPreferences();
        UpdateTimeControls();
        UpdateEffectControls();
        _weatherKind.ItemSelected+=index=>Weather.Set((WeatherKind)index,(float)_weatherStrength.Value/100);
        _weatherStrength.ValueChanged+=value=>Weather.Set(Weather.Kind,(float)value/100);
        CloseRequested+=QueueFree;
        TreeExited+=()=>Callable.From(TrimMemory).CallDeferred();
        PopupCentered(); UpdateCamera();
        Callable.From(TrimMemory).CallDeferred();
    }
    /// <summary>
    /// Returns what building (or closing) a scene left behind to the system. Reading a world leaves several times
    /// the finished scene's size as garbage, and an idle viewer allocates too little for .NET to collect it by itself.
    /// </summary>
    internal static void TrimMemory()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode=System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration,GCCollectionMode.Aggressive,true,true);
    }
    public override void _Process(double delta)
    {
        if(_camera is null) return;
        // Nothing to see while minimised: no shadow map either.
        DayNight.Hidden=Mode==ModeEnum.Minimized||!Visible;
        DayNight.ViewDistance=_distance;
        if(DayNight.ShadowsReachView!=_shadowsReachView)UpdateEffectControls();
        Weather.Focus=_target;
        if(_weatherState is not null)
        {
            float wanted=Weather.Kind==WeatherKind.Clear?0:Weather.Strength;
            string text=Mathf.IsEqualApprox(Weather.Level,wanted)?"":Weather.Level<wanted?$"轉變中 {Weather.Level/Mathf.Max(wanted,.01f):P0}":"放晴中";
            if(_weatherState.Text!=text)_weatherState.Text=text;
        }
        if(_clock is not null)
        {
            string clock=DayCycle.Clock(DayNight.Time);
            if(_clock.Text!=clock)
            {
                _clock.Text=clock;
                if(DayNight.Flowing)_timeSlider.SetValueNoSignal(SliderValue(DayNight.Time));
            }
            if(_timeHint.Visible&&Time.GetTicksMsec()>_timeHintUntil)_timeHint.Visible=false;
        }
        if(_previewNotes is not null&&_previewNotes.Visible!=(_previewNotes.Text.Length>0))_previewNotes.Visible=_previewNotes.Text.Length>0;
        // Containers grow to fit but never shrink: after a wider window, a fold or a hidden line, fit the toolbar again.
        if(_toolbarPanel is not null&&_toolbarPanel.Size.Y>_toolbarPanel.GetCombinedMinimumSize().Y+.5f)
            _toolbarPanel.Size=new Vector2(_toolbarPanel.Size.X,0);
        foreach(var (machine,_,state) in _machines)
        {
            string text=Describe(machine);
            if(state.Text!=text)state.Text=text;
        }
        if(!HasFocus()) return;
        var move=Vector3.Zero;
        if(Input.IsPhysicalKeyPressed(Key.W))move.Z-=1;
        if(Input.IsPhysicalKeyPressed(Key.S))move.Z+=1;
        if(Input.IsPhysicalKeyPressed(Key.A))move.X-=1;
        if(Input.IsPhysicalKeyPressed(Key.D))move.X+=1;
        if(Input.IsPhysicalKeyPressed(Key.Q)||Input.IsPhysicalKeyPressed(Key.Shift))move.Y-=1;
        if(Input.IsPhysicalKeyPressed(Key.E)||Input.IsPhysicalKeyPressed(Key.Space))move.Y+=1;
        if (move != Vector3.Zero) { _followedVillager = null; FollowBot = false; }
        _target+=move.Rotated(Vector3.Up,_yaw)*(float)delta*Mathf.Max(5,_distance*0.4f);
        UpdateCamera();
    }
    public override void _Input(InputEvent input)
    {
        if(_camera is null||input is not InputEventKey key) return;
        if(key.PhysicalKeycode is Key.Tab or Key.F1)
        {
            if(key.Pressed&&!key.Echo)ToolbarCollapsed=!ToolbarCollapsed;
            GetViewport().SetInputAsHandled();
        }
        // Space flies up (read in _Process); keep it from also pressing whichever toolbar button has the focus.
        else if(key.PhysicalKeycode==Key.Space)GetViewport().SetInputAsHandled();
    }
    public override void _UnhandledInput(InputEvent input)
    {
        if(_camera is null) return;
        if(input is InputEventMouseMotion motion)
        {
            if((motion.ButtonMask&(MouseButtonMask.Left|MouseButtonMask.Right))!=0) { _yaw-=motion.Relative.X*0.006f; _pitch=Mathf.Clamp(_pitch+motion.Relative.Y*0.006f,-1.5f,1.55f); }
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
