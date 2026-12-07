using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

/// <summary>
/// Plays back bots recorded by the server-side recorder (capture/recorder-1.20.1, "method 3"). Each tick of the
/// recording holds Epic Fight's final skinning matrices for every joint, so playback only skins Epic Fight's own
/// biped mesh with them and attaches the held weapon to the tool joint; no animation or combat logic runs here.
/// The mesh, weapon model and textures come from the user's Epic Fight JAR and client JAR (never bundled).
/// </summary>
public partial class ActorReplay : Node3D
{
    private sealed record Frame(Vector3 Position, Transform3D Model, Transform3D[] Skin, Transform3D Tool, Transform3D ToolLeft,
        string Label, string Animation, bool Attacking, float Time, int Instance);

    /// <summary>
    /// One swing trail (Epic Fight TrailInfo): shown while the animation's elapsed time is within
    /// [Start, End]; points are in the tool joint's space (left hand when Left).
    /// </summary>
    private sealed record Trail(Vector3 Begin, Vector3 End, Color Color, float Lifetime, Material Material, float Start, float End2, bool Left);

    /// <summary>
    /// An Epic Fight skinned mesh (JSON "vertices" with per-vertex joint weights) in Minecraft model space: the biped
    /// body, or a weapon drawn by an item-skin renderer such as Avalon's mesh_item, which skins the weapon with the
    /// holder's own pose matrices.
    /// </summary>
    private sealed class Skinned
    {
        public Vector3[] Positions = [], Normals = [];
        public (int Joint, float Weight)[][] Weights = [];
        public (int Position, Vector2 Uv, int Normal)[] Corners = [];
        public Material Material = null!;

        /// <summary><paramref name="joints"/>: the biped's joint names, to map a weapon armature's joints onto them.</summary>
        public static Skinned Read(JsonObject mesh, Material material, IReadOnlyList<string>? joints = null)
        {
            var v = mesh["vertices"]!.AsObject();
            float[] Floats(string name) => v[name]!["array"]!.AsArray().Select(x => x!.GetValue<float>()).ToArray();
            int[] Ints(JsonNode node) => node["array"]!.AsArray().Select(x => x!.GetValue<int>()).ToArray();
            // Epic Fight rotates Blender coordinates by -90° around X when loading: (x, y, z) → (x, z, -y).
            Vector3[] Points(float[] p) => Enumerable.Range(0, p.Length / 3).Select(i => new Vector3(p[i * 3], p[i * 3 + 2], -p[i * 3 + 1])).ToArray();
            var result = new Skinned { Positions = Points(Floats("positions")), Normals = Points(Floats("normals")), Material = material };
            var map = JointMap(mesh, joints);
            var uvs = Floats("uvs");
            var weights = Floats("weights");
            var counts = Ints(v["vcounts"]!);
            var pairs = Ints(v["vindices"]!);
            result.Weights = new (int, float)[counts.Length][];
            for (int i = 0, k = 0; i < counts.Length; i++)
            {
                result.Weights[i] = new (int, float)[counts[i]];
                for (int j = 0; j < counts[i]; j++, k++) result.Weights[i][j] = (map(pairs[k * 2]), weights[pairs[k * 2 + 1]]);
            }
            var corners = new List<(int, Vector2, int)>();
            IEnumerable<JsonNode> parts = v["parts"] is JsonObject named ? named.Select(p => p.Value!) : v["indices"] is { } all ? [all] : [];
            foreach (var part in parts)
            {
                var p = Ints(part);
                for (int i = 0; i + 2 < p.Length; i += 3) corners.Add((p[i], new Vector2(uvs[p[i + 1] * 2], uvs[p[i + 1] * 2 + 1]), p[i + 2]));
            }
            result.Corners = corners.ToArray();
            return result;
        }

        /// <summary>
        /// Weapon meshes may carry their own armature with extra joints (moving parts animated by the item). Those
        /// follow their nearest ancestor that the biped has, so the part stays attached to the hand.
        /// </summary>
        private static Func<int, int> JointMap(JsonObject mesh, IReadOnlyList<string>? biped)
        {
            if (biped is null || mesh["armature"] is not JsonObject armature || armature["joints"] is not JsonArray names) return j => j;
            var parent = new Dictionary<string, string?>();
            void Walk(JsonNode? node, string? up)
            {
                if (node?["name"]?.GetValue<string>() is not string name) return;
                parent[name] = up;
                if (node["children"] is JsonArray children) foreach (var child in children) Walk(child, name);
            }
            if (armature["hierarchy"] is JsonArray roots) foreach (var root in roots) Walk(root, null);
            var index = biped.Select((n, i) => (n, i)).ToDictionary(p => p.n, p => p.i);
            var table = names.Select(n =>
            {
                string? name = n!.GetValue<string>();
                for (int depth = 0; name is not null && depth < 64; depth++)
                {
                    if (index.TryGetValue(name, out int i)) return i;
                    name = parent.GetValueOrDefault(name);
                }
                return index.GetValueOrDefault("Tool_R", 0);
            }).ToArray();
            return j => j >= 0 && j < table.Length ? table[j] : index.GetValueOrDefault("Tool_R", 0);
        }
    }

    private readonly List<Frame> _frames = [];
    private readonly List<Skinned> _skinned = [];
    private string[] _joints = [];
    private readonly MeshInstance3D _body = new() { Name = "Body" }, _weapon = new() { Name = "Weapon" }, _offWeapon = new() { Name = "OffhandWeapon" };
    private readonly ArrayMesh _bodyMesh = new();
    private JsonObject? _skinTrail;
    private readonly Dictionary<string, Trail[]> _animationTrails = new();
    private readonly Dictionary<(int Instance, Trail Trail), List<(Vector3 Start, Vector3 End, double Born)>> _ribbons = new();
    private readonly ImmediateMesh _trailMesh = new();
    private readonly MeshInstance3D _trailNode = new() { Name = "Trail" };
    private double _time;
    /// <summary>Draws Epic Fight's swing trails while the recorded entity state is "attacking".</summary>
    public bool ShowTrails { get; set; } = true;
    private Transform3D _itemDisplay = Transform3D.Identity, _offDisplay = Transform3D.Identity;
    private Vector3 _offset;
    /// <summary>Added to recorded world coordinates to place the bot in the scene.</summary>
    public Vector3 Offset { get => _offset; set { _offset = value; if (_frames.Count > 0) Pose(_frame, 0); } }
    private double _clock;
    private int _frame;

    public string Weapon { get; private set; } = "";
    public string Category { get; private set; } = "";
    public string? Offhand { get; private set; }
    /// <summary>How the weapon is drawn: "3D 網格（item skin）" or "平面物品圖".</summary>
    public string WeaponLook { get; private set; } = "";
    public string? Note { get; private set; }
    public bool Playing { get; set; }
    public bool Loop { get; set; } = true;
    public int FrameIndex => _frame;
    public int FrameCount => _frames.Count;
    public string Label => _frames.Count == 0 ? "" : _frames[_frame].Label;
    public string Animation => _frames.Count == 0 ? "" : _frames[_frame].Animation;
    /// <summary>Where the bot starts, in the recording's own world coordinates.</summary>
    public Vector3 RecordedStart { get; private set; }
    /// <summary>The bot's current position in scene coordinates (for following it with the camera).</summary>
    public Vector3 Current => _frames.Count == 0 ? Vector3.Zero : _frames[_frame].Position + _offset;

    /// <summary>
    /// Reads the recording and prepares the bot. <paramref name="offset"/> moves recorded world coordinates into
    /// the scene (recordings made on a test platform are placed into the selected area this way).
    /// </summary>
    public void Load(string recording, MinecraftAssets assets, Vector3 offset)
    {
        _offset = offset;
        foreach (var line in File.ReadLines(recording))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("actors", out var actors) || actors.GetArrayLength() == 0) continue;
            var a = actors[0];
            if (a.GetProperty("kind").GetString() != "epicfight_biped") continue;
            if (_frames.Count == 0)
            {
                Weapon = a.GetProperty("item").GetString() ?? "";
                Category = a.TryGetProperty("category", out var c) ? c.GetString() ?? "" : "";
                Offhand = a.TryGetProperty("offhand", out var off) ? off.GetString() : null;
                if (a.TryGetProperty("joints", out var names)) _joints = names.EnumerateArray().Select(n => n.GetString() ?? "").ToArray();
                Note = root.TryGetProperty("note", out var n) ? n.GetString() : null;
            }
            var skin = a.GetProperty("skin").EnumerateArray().Select(Matrix).ToArray();
            _frames.Add(new(new Vector3((float)a.GetProperty("x").GetDouble(), (float)a.GetProperty("y").GetDouble(),
                    (float)a.GetProperty("z").GetDouble()), Matrix(a.GetProperty("model")), skin,
                a.TryGetProperty("tool", out var tool) ? Matrix(tool) : Transform3D.Identity,
                a.TryGetProperty("tool_l", out var toolLeft) ? Matrix(toolLeft) : Transform3D.Identity,
                a.TryGetProperty("label", out var label) ? label.GetString() ?? "" : "",
                a.TryGetProperty("anim", out var anim) ? anim.GetString() ?? "" : "",
                a.TryGetProperty("atk", out var atk) && atk.ValueKind == JsonValueKind.True,
                a.TryGetProperty("time", out var time) ? (float)time.GetDouble() : 0, 0));
        }
        if (_frames.Count == 0) throw new InvalidDataException("記錄檔沒有 Epic Fight 假人（actors）。請用 Shadowbox Recorder 1.20.1 錄製。");
        RecordedStart = _frames[0].Position;
        LoadBiped(assets);
        LoadWeapon(assets);
        // Number each play of an animation, so a trail belongs to one swing.
        for (int i = 0, instance = 0; i < _frames.Count; i++)
        {
            if (i > 0 && (_frames[i].Animation != _frames[i - 1].Animation || _frames[i].Time < _frames[i - 1].Time)) instance++;
            _frames[i] = _frames[i] with { Instance = instance };
        }
        _skinTrail = SkinJson(assets, Weapon)?["trail"] as JsonObject;
        foreach (var animation in _frames.Select(f => f.Animation).Distinct()) _animationTrails[animation] = AnimationTrails(assets, animation);
        AddChild(_body);
        AddChild(_weapon);
        AddChild(_offWeapon);
        _trailNode.Mesh = _trailMesh;
        AddChild(_trailNode);
        _body.Mesh = _bodyMesh;
        Pose(0, 0);
    }

    /// <summary>Recorded positions of the bot relative to its start (to check that the place it is put in is clear).</summary>
    public IEnumerable<Vector3> Path() => _frames.Select(f => f.Position - RecordedStart);

    private static Transform3D Matrix(JsonElement m)
    {
        float F(int i) => (float)m[i].GetDouble();
        return new Transform3D(new Basis(new Vector3(F(0), F(1), F(2)), new Vector3(F(3), F(4), F(5)), new Vector3(F(6), F(7), F(8))),
            new Vector3(F(9), F(10), F(11)));
    }

    private static readonly string[] SteveSkins = ["minecraft:entity/player/wide/steve", "minecraft:entity/steve"];

    private void LoadBiped(MinecraftAssets assets)
    {
        JsonObject mesh;
        try { mesh = assets.Json("assets/epicfight/animmodels/entity/biped.json"); }
        catch (InvalidDataException) { throw new InvalidDataException("找不到 Epic Fight 的人物模型。請在主畫面「模組／資源包」加入 Epic Fight JAR（1.20.1 Forge 版）。"); }
        if (_joints.Length == 0 && mesh["armature"]?["joints"] is JsonArray names) _joints = names.Select(n => n!.GetValue<string>()).ToArray();
        TextureInfo? skin = null;
        foreach (var id in SteveSkins)
            try { skin = assets.Texture(id); break; } catch (InvalidDataException) { }
        _skinned.Add(Skinned.Read(mesh, EntityMeshBuilder.Skin(skin?.Texture, new Color("c69c6d"))));
    }

    private void LoadWeapon(MinecraftAssets assets)
    {
        if (ItemSkin(assets, Weapon) is { } itemSkin)
        {
            // Avalon "mesh_item" style: the weapon mesh is skinned with the holder's pose, like the body.
            WeaponLook = "3D 網格（item skin）";
            var (main, off) = itemSkin;
            _skinned.AddRange(main);
            if (Offhand is not null) _skinned.AddRange(off);
            return;
        }
        var (texture, display) = ItemModel(assets, Weapon, "thirdperson_righthand");
        if (texture is null) return;
        WeaponLook = "平面物品圖";
        _itemDisplay = display;
        var material = EntityMeshBuilder.Skin(texture.Texture);
        _weapon.Mesh = ExtrudedSprite(texture.Pixels, material);
        if (Offhand is not null && ItemModel(assets, Offhand, "thirdperson_lefthand") is ({ } left, var leftDisplay))
        {
            _offDisplay = leftDisplay;
            _offWeapon.Mesh = ExtrudedSprite(left.Pixels, EntityMeshBuilder.Skin(left.Texture));
        }
    }

    /// <summary>
    /// Item skins (assets/&lt;mod&gt;/item_skins/&lt;item&gt;.json, used by Epic Fight add-ons through Avalon and
    /// similar renderers) that draw an Epic Fight mesh instead of the flat item. Uses the default (first) look:
    /// "mesh_main" / "mesh" / "mesh1_main" plus a sheath, and "mesh_off" / "mesh1_off" when dual-wielding. Item
    /// variants without their own skin (for example "_e" forms) use the base item's skin.
    /// </summary>
    private static JsonObject? SkinJson(MinecraftAssets assets, string item)
    {
        var pair = item.Split(':', 2);
        if (pair.Length != 2) return null;
        foreach (var name in new[] { pair[1], pair[1].EndsWith("_e") ? pair[1][..^2] : null })
        {
            if (name is null) continue;
            try { return assets.Json($"assets/{pair[0]}/item_skins/{name}.json"); } catch (InvalidDataException) { }
        }
        return null;
    }

    /// <summary>"efn:textures/trail/cy.png" → texture id "efn:trail/cy".</summary>
    private static string TextureId(string path)
    {
        var tex = path.Split(':', 2);
        return tex.Length != 2 ? path : tex[0] + ":" + tex[1].Replace("textures/", "").Replace(".png", "");
    }

    /// <summary>
    /// Trails an animation declares in its client data file (animations/…/data/&lt;name&gt;.json, "trail_effects"),
    /// each layered over the weapon's item-skin trail like Epic Fight's TrailInfo.overwrite.
    /// </summary>
    private Trail[] AnimationTrails(MinecraftAssets assets, string animation)
    {
        var pair = animation.Split(':', 2);
        if (pair.Length != 2) return [];
        int slash = pair[1].LastIndexOf('/');
        var path = $"assets/{pair[0]}/animmodels/animations/{pair[1][..(slash + 1)]}data/{pair[1][(slash + 1)..]}.json";
        JsonArray effects;
        try { effects = assets.Json(path)["trail_effects"] as JsonArray ?? []; } catch (InvalidDataException) { return []; }
        var result = new List<Trail>();
        foreach (var effect in effects.OfType<JsonObject>())
        {
            JsonNode? Get(string key) => effect[key] ?? _skinTrail?[key];
            Vector3 V(string key, Vector3 fallback) => Get(key) is JsonArray a && a.Count == 3
                ? new Vector3(a[0]!.GetValue<float>(), a[1]!.GetValue<float>(), a[2]!.GetValue<float>()) : fallback;
            var joint = effect["joint"]?.GetValue<string>() ?? "Tool_R";
            if (joint is not ("Tool_R" or "Tool_L")) continue;
            var c = V("color", new Vector3(255, 255, 255)) / 255f;
            Texture2D? texture = null;
            if (Get("texture_path")?.GetValue<string>() is string texturePath)
                try { texture = assets.Texture(TextureId(texturePath)).Texture; } catch (InvalidDataException) { }
            var material = new StandardMaterial3D
            {
                AlbedoTexture = texture, VertexColorUseAsAlbedo = true, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled, DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.Linear, TextureRepeat = false
            };
            result.Add(new Trail(V("begin_pos", new Vector3(0, 0, -.2f)), V("end_pos", new Vector3(0, .2f, -1.5f)),
                new Color(c.X, c.Y, c.Z), (Get("lifetime")?.GetValue<int>() ?? 4) * .05f, material,
                effect["start_time"]?.GetValue<float>() ?? 0, effect["end_time"]?.GetValue<float>() ?? 0, joint == "Tool_L"));
        }
        return result.ToArray();
    }

    private (List<Skinned> Main, List<Skinned> Off)? ItemSkin(MinecraftAssets assets, string item)
    {
        var skin = SkinJson(assets, item);
        if (skin is null) return null;
        string? First(params string[] keys) => keys.Select(k => skin[k]?.GetValue<string>()).FirstOrDefault(v => v is not null);
        Skinned? Mesh(string? id, string? texture)
        {
            if (id is null || texture is null) return null;
            var mesh = id.Split(':', 2);
            var tex = texture.Split(':', 2);
            if (mesh.Length != 2 || tex.Length != 2) return null;
            try
            {
                var material = EntityMeshBuilder.Skin(assets.Texture(TextureId(texture)).Texture);
                return Skinned.Read(assets.Json($"assets/{mesh[0]}/animmodels/{mesh[1]}.json"), material, _joints);
            }
            catch (InvalidDataException) { return null; }
        }
        var texture = First("texture", "mesh1_texture");
        var main = new[] { Mesh(First("mesh_main", "mesh", "mesh1_main"), texture), Mesh(First("mesh1_sheath"), texture) }
            .OfType<Skinned>().ToList();
        if (main.Count == 0) return null;
        var off = new[] { Mesh(First("mesh_off", "mesh1_off"), First("texture_l", "mesh1_texture_l") ?? texture) }.OfType<Skinned>().ToList();
        return (main, off);
    }

    /// <summary>
    /// The item's layer0 texture and its third-person right-hand display transform, following the model's parents.
    /// Forge "separate_transforms" models (used by Epic Fight weapons) are read through their "base" model.
    /// </summary>
    private static (TextureInfo? Texture, Transform3D Display) ItemModel(MinecraftAssets assets, string item, string context)
    {
        try
        {
            // Walk the parents child-first; nearer models win. Generated item models end at "builtin/generated".
            var merged = new JsonObject { ["textures"] = new JsonObject(), ["display"] = new JsonObject() };
            string? id = item.Contains(':') ? item.Replace(":", ":item/") : "item/" + item;
            for (int depth = 0; id is not null && !id.Contains("builtin/") && depth < 16; depth++)
            {
                JsonObject own = assets.Json(MinecraftAssets.Asset(id, "models", ".json"));
                if (own["base"] is JsonObject b) own = b;
                foreach (var section in new[] { "textures", "display" })
                    if (own[section] is JsonObject values)
                        foreach (var (k, x) in values)
                            if (merged[section]![k] is null) merged[section]![k] = x?.DeepClone();
                id = own["parent"]?.GetValue<string>();
            }
            var layer = assets.TextureName(merged, "#layer0");
            var texture = assets.Texture(layer);
            var display = Transform3D.Identity;
            if (merged["display"]?[context] is JsonObject t)
            {
                float[] V(string name, float fallback) => t[name] is JsonArray a ? a.Select(x => x!.GetValue<float>()).ToArray() : [fallback, fallback, fallback];
                var r = V("rotation", 0).Select(Mathf.DegToRad).ToArray();
                var tr = V("translation", 0).Select(x => Mathf.Clamp(x, -80, 80) / 16f).ToArray();
                var s = V("scale", 1).Select(x => Mathf.Clamp(x, -4, 4)).ToArray();
                // ItemTransform.apply: translate, rotate (XYZ Euler as Rx·Ry·Rz), scale.
                var basis = new Basis(Vector3.Right, r[0]) * new Basis(Vector3.Up, r[1]) * new Basis(Vector3.Back, r[2]);
                display = new Transform3D(basis * Basis.FromScale(new Vector3(s[0], s[1], s[2])), new Vector3(tr[0], tr[1], tr[2]));
            }
            // ItemRenderer centres the 0..1 model before drawing.
            return (texture, display * new Transform3D(Basis.Identity, new Vector3(-.5f, -.5f, -.5f)));
        }
        catch (InvalidDataException) { return (null, Transform3D.Identity); }
    }

    /// <summary>Flat item from a sprite like vanilla's generated item models: 1/16 thick, edge faces per pixel.</summary>
    private static ArrayMesh ExtrudedSprite(Image image, Material material)
    {
        int w = image.GetWidth(), h = image.GetHeight();
        if (h > w) h = w;   // animated strips: first frame
        var vertices = new List<Vector3>();
        var uvs = new List<Vector2>();
        var normals = new List<Vector3>();
        float z0 = 7.5f / 16, z1 = 8.5f / 16;
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, Vector3 n)
        {
            Vector3[] p = [a, b, c, a, c, d];
            Vector2[] t = [ua, ub, uc, ua, uc, ud];
            for (int i = 0; i < 6; i++) { vertices.Add(p[i]); uvs.Add(t[i]); normals.Add(n); }
        }
        float vMax = h / (float)image.GetHeight();
        Quad(new(0, 0, z1), new(1, 0, z1), new(1, 1, z1), new(0, 1, z1), new(0, vMax), new(1, vMax), new(1, 0), new(0, 0), Vector3.Back);
        Quad(new(1, 0, z0), new(0, 0, z0), new(0, 1, z0), new(1, 1, z0), new(1, vMax), new(0, vMax), new(0, 0), new(1, 0), Vector3.Forward);
        bool Opaque(int x, int y) => x >= 0 && y >= 0 && x < w && y < h && image.GetPixel(x, y).A > .1f;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!Opaque(x, y)) continue;
                float x0 = x / (float)w, x1 = (x + 1) / (float)w, y0 = 1 - (y + 1) / (float)h, y1 = 1 - y / (float)h;
                var uv = new Vector2((x + .5f) / w, (y + .5f) / image.GetHeight());
                if (!Opaque(x - 1, y)) Quad(new(x0, y0, z0), new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0), uv, uv, uv, uv, Vector3.Left);
                if (!Opaque(x + 1, y)) Quad(new(x1, y0, z1), new(x1, y0, z0), new(x1, y1, z0), new(x1, y1, z1), uv, uv, uv, uv, Vector3.Right);
                if (!Opaque(x, y - 1)) Quad(new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0), new(x0, y1, z0), uv, uv, uv, uv, Vector3.Up);
                if (!Opaque(x, y + 1)) Quad(new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1), uv, uv, uv, uv, Vector3.Down);
            }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(0, material);
        return mesh;
    }

    public override void _Process(double delta)
    {
        if (_frames.Count == 0) return;
        if (Playing)
        {
            _clock += delta;
            while (_clock >= .05)
            {
                _clock -= .05;
                if (_frame + 1 < _frames.Count) _frame++;
                else if (Loop) _frame = 0;
                else { Playing = false; _clock = 0; break; }
            }
        }
        if (Playing) _time += delta;
        float t = Playing ? (float)(_clock / .05) : 0;
        Pose(_frame, t);
        var current = _frames[_frame];
        var next = _frame + 1 < _frames.Count ? _frames[_frame + 1] : current;
        float elapsed = next.Instance == current.Instance ? Mathf.Lerp(current.Time, next.Time, t) : current.Time;
        DrawTrail(current, elapsed);
    }

    private Transform3D _toolWorld, _toolLeftWorld;

    /// <summary>
    /// AbstractTrailParticle: while a trail's time window is open, each update adds an edge (trail start and end
    /// through the tool joint); edges live for the trail's lifetime and each strip fades toward its oldest edge.
    /// </summary>
    private void DrawTrail(Frame frame, float elapsed)
    {
        _trailMesh.ClearSurfaces();
        if (!ShowTrails) return;
        if (Playing && _animationTrails.GetValueOrDefault(frame.Animation) is { } trails)
            foreach (var trail in trails)
                if (elapsed >= trail.Start && elapsed <= trail.End2)
                {
                    var tool = trail.Left ? _toolLeftWorld : _toolWorld;
                    var key = (frame.Instance, trail);
                    if (!_ribbons.TryGetValue(key, out var edges)) _ribbons[key] = edges = [];
                    edges.Add((tool * trail.Begin, tool * trail.End, _time));
                }
        foreach (var key in _ribbons.Keys.ToList())
        {
            var edges = _ribbons[key];
            edges.RemoveAll(e => _time - e.Born > key.Trail.Lifetime);
            if (edges.Count == 0) { _ribbons.Remove(key); continue; }
            if (edges.Count < 2) continue;
            _trailMesh.SurfaceBegin(Mesh.PrimitiveType.Triangles, key.Trail.Material);
            for (int i = 0; i + 1 < edges.Count; i++)
            {
                var (a0, a1, aBorn) = edges[i];
                var (b0, b1, bBorn) = edges[i + 1];
                float ua = i / (float)(edges.Count - 1), ub = (i + 1) / (float)(edges.Count - 1);
                Color Col(float u, double born) => new(key.Trail.Color, Mathf.Clamp(u, 0, 1) * (float)Math.Clamp(1 - (_time - born) / key.Trail.Lifetime, 0, 1));
                void V(Vector3 p, float u, float v, double born) { _trailMesh.SurfaceSetColor(Col(u, born)); _trailMesh.SurfaceSetUV(new Vector2(u, v)); _trailMesh.SurfaceAddVertex(p); }
                V(a0, ua, 1, aBorn); V(a1, ua, 0, aBorn); V(b1, ub, 0, bBorn);
                V(a0, ua, 1, aBorn); V(b1, ub, 0, bBorn); V(b0, ub, 1, bBorn);
            }
            _trailMesh.SurfaceEnd();
        }
    }

    /// <summary>Restarts playback from the first recorded tick.</summary>
    public void Restart() { _frame = 0; _clock = 0; _ribbons.Clear(); }

    private static Transform3D Lerp(Transform3D a, Transform3D b, float t) =>
        new(new Basis(a.Basis.X.Lerp(b.Basis.X, t), a.Basis.Y.Lerp(b.Basis.Y, t), a.Basis.Z.Lerp(b.Basis.Z, t)), a.Origin.Lerp(b.Origin, t));

    private void Pose(int index, float t)
    {
        var a = _frames[index];
        var b = index + 1 < _frames.Count ? _frames[index + 1] : a;
        if ((b.Position - a.Position).LengthSquared() > 4) b = a;   // loop seam
        var position = a.Position.Lerp(b.Position, t) + _offset;
        // Epic Fight's renderer: entity position, then a 180° turn, then the patch's model matrix.
        var entity = new Transform3D(new Basis(Vector3.Up, Mathf.Pi), position) * Lerp(a.Model, b.Model, t);
        var skin = new Transform3D[a.Skin.Length];
        for (int i = 0; i < skin.Length; i++) skin[i] = Lerp(a.Skin[i], b.Skin[i], t);
        _bodyMesh.ClearSurfaces();
        foreach (var mesh in _skinned) AddSkinned(mesh, entity, skin);
        // RenderItemBase: tool joint · (translate 0,0,-0.13 · rotate -90° X) · item display transform.
        var correction = new Transform3D(Basis.Identity, new Vector3(0, 0, -.13f)) * new Transform3D(new Basis(Vector3.Right, -Mathf.Pi / 2), Vector3.Zero);
        _toolWorld = entity * Lerp(a.Tool, b.Tool, t);
        _weapon.Transform = _toolWorld * correction * _itemDisplay;
        _toolLeftWorld = entity * Lerp(a.ToolLeft, b.ToolLeft, t);
        _offWeapon.Transform = _toolLeftWorld * correction * _offDisplay;
    }

    /// <summary>SkinnedMesh.getVertexPosition: each vertex is the weighted sum of its joints' skinning matrices.</summary>
    private void AddSkinned(Skinned mesh, Transform3D entity, Transform3D[] skin)
    {
        if (mesh.Corners.Length == 0) return;
        Transform3D Joint(int j) => j >= 0 && j < skin.Length ? skin[j] : Transform3D.Identity;
        var points = new Vector3[mesh.Positions.Length];
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 p = Vector3.Zero;
            foreach (var (joint, weight) in mesh.Weights[i]) p += Joint(joint) * mesh.Positions[i] * weight;
            points[i] = entity * p;
        }
        var vertices = new Vector3[mesh.Corners.Length];
        var uv = new Vector2[mesh.Corners.Length];
        var normals = new Vector3[mesh.Corners.Length];
        for (int i = 0; i < mesh.Corners.Length; i++)
        {
            var (pi, u, ni) = mesh.Corners[i];
            vertices[i] = points[pi];
            uv[i] = u;
            var n = Vector3.Zero;
            foreach (var (joint, weight) in mesh.Weights[pi]) n += Joint(joint).Basis * mesh.Normals[ni] * weight;
            normals[i] = (entity.Basis * n).Normalized();
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Mesh.ArrayType.TexUV] = uv;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        _bodyMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _bodyMesh.SurfaceSetMaterial(_bodyMesh.GetSurfaceCount() - 1, mesh.Material);
    }

    /// <summary>
    /// Finds where to put a recording made elsewhere (for example on a flat test platform) inside the selected area:
    /// (the bot is assumed to start in the middle of a block) the nearest place to the area's centre where the ground under the bot's whole recorded path is level, firm and
    /// dry, with two free blocks above it. Returns the block the bot should stand on top of.
    /// </summary>
    public static Vector3I? FindStage(SavedTerrain terrain, AreaSelection selection, IEnumerable<Vector3> path,
        ISet<(int X, int Y, int Z)> fluids)
    {
        var cells = path.SelectMany(p => new[] { p, p + new Vector3(.35f, 0, .35f), p - new Vector3(.35f, 0, .35f) })
            .Select(p => new Vector2I(Mathf.FloorToInt(p.X + .5f), Mathf.FloorToInt(p.Z + .5f))).Distinct().ToArray();
        int cx = (selection.MinX + selection.MaxX) / 2, cz = (selection.MinZ + selection.MaxZ) / 2;
        int radius = Math.Max(selection.MaxX - selection.MinX, selection.MaxZ - selection.MinZ) / 2 + 1;
        int? Ground(int x, int z)
        {
            for (int y = selection.Height.Max - 2; y >= selection.Height.Min; y--)
                if (terrain.IsSolid(x, y, z) || fluids.Contains((x, y, z)))
                {
                    var block = terrain.Block(x, y, z);
                    if (block is null || fluids.Contains((x, y, z)) || block.Id.EndsWith("leaves") ||
                        BlockCollision.Top(block.Id, block.Properties) != BlockCollision.Full) return null;
                    for (int up = 1; up <= 2; up++)
                        if (terrain.IsSolid(x, y + up, z) || fluids.Contains((x, y + up, z))) return null;
                    return y;
                }
            return null;
        }
        for (int r = 0; r <= radius; r++)
            for (int dx = -r; dx <= r; dx++)
                for (int dz = -r; dz <= r; dz++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != r) continue;
                    int x = cx + dx, z = cz + dz;
                    if (Ground(x, z) is not int y) continue;
                    bool fits = true;
                    foreach (var c in cells)
                    {
                        int gx = x + c.X, gz = z + c.Y;
                        if (!selection.Contains(gx, gz) || Ground(gx, gz) != y) { fits = false; break; }
                    }
                    if (fits) return new Vector3I(x, y, z);
                }
        return null;
    }
}
