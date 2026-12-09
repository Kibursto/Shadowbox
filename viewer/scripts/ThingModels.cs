using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

/// <summary>
/// Entities that are not mobs: dropped items, experience orbs, item frames, minecarts, boats, lead knots and falling
/// blocks. Each is one mesh (a surface per texture) around the entity position, facing local −Z like the mob models,
/// skinned with the client JAR's own item, block and entity textures. What an entity carries (the item, the block,
/// an orb's value) comes from the save or from the server recording.
/// </summary>
internal static class ThingModels
{
    public static readonly string[] Ids =
    [
        "minecraft:item", "minecraft:experience_orb", "minecraft:item_frame", "minecraft:glow_item_frame", "minecraft:minecart",
        "minecraft:hopper_minecart", "minecraft:chest_minecart", "minecraft:furnace_minecart", "minecraft:tnt_minecart",
        "minecraft:spawner_minecart", "minecraft:command_block_minecart", "minecraft:leash_knot", "minecraft:falling_block"
    ];

    private static readonly string[] Woods =
        ["oak", "spruce", "birch", "jungle", "acacia", "cherry", "dark_oak", "pale_oak", "mangrove", "bamboo"];

    public static bool Handles(string id) => Ids.Contains(id) || Boat(id) is not null;

    // "oak_boat" → (oak, false), "birch_chest_boat" → (birch, true), "bamboo_raft" / "bamboo_chest_raft" → bamboo.
    private static (string Wood, bool Chest)? Boat(string id)
    {
        string name = id.Replace("minecraft:", "");
        foreach (var wood in Woods)
            if (name == wood + "_boat" || name == wood + "_raft") return (wood, false);
            else if (name == wood + "_chest_boat" || name == wood + "_chest_raft") return (wood, true);
        return null;
    }

    private static string Name(string id) => id.Contains(':') ? id[(id.IndexOf(':') + 1)..] : id;

    // Textures an item or block may be drawn with, most fitting first: the flat item sprite, then block faces.
    private static IEnumerable<string> Candidates(string item)
    {
        string n = Name(item);
        yield return "minecraft:item/" + n;
        yield return "minecraft:item/" + n + "_00";        // clocks and compasses show their first frame
        yield return "minecraft:item/" + n + "_standby";   // a crossbow not drawn
        yield return "minecraft:block/" + n;
        yield return "minecraft:block/" + n + "_side";
        yield return "minecraft:block/" + n + "_top";
        yield return "minecraft:block/" + n + "_front";
        if (n.EndsWith("_carpet")) yield return "minecraft:block/" + n[..^7] + "_wool";
        foreach (var suffix in new[] { "_slab", "_stairs", "_wall", "_fence_gate", "_fence", "_pressure_plate", "_button" })
            if (n.EndsWith(suffix))
            {
                string b = n[..^suffix.Length];
                yield return "minecraft:block/" + b;
                yield return "minecraft:block/" + b + "_planks";
                yield return "minecraft:block/" + b + "s";
            }
    }

    private static string? Text(System.Text.Json.Nodes.JsonNode? node) =>
        node is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>
    /// Appearance key: "#content" first (item or block id, or an orb's value), then every texture it may need.
    /// <paramref name="kind"/> is what the server recording says the entity carries; else the save is read.
    /// </summary>
    public static string Look(string id, SceneEntity? saved, string? kind)
    {
        var data = saved?.Data;
        string Join(string content, IEnumerable<string> textures) => string.Join('|', textures.Prepend("#" + content));
        if (Boat(id) is { } boat)
            return Join(boat.Wood, [boat.Chest ? $"minecraft:entity/chest_boat/{boat.Wood}" : $"minecraft:entity/boat/{boat.Wood}"]);
        switch (id)
        {
            case "minecraft:item":
            {
                string item = kind ?? Text(data?["Item"]?["id"]) ?? "minecraft:stone";
                return Join(item, Candidates(item));
            }
            case "minecraft:item_frame" or "minecraft:glow_item_frame":
            {
                string item = kind ?? Text(data?["Item"]?["id"]) ?? "minecraft:air";
                string frame = id == "minecraft:glow_item_frame" ? "glow_item_frame" : "item_frame";
                return Join(item, new[] { "minecraft:block/birch_planks", "minecraft:block/" + frame }
                    .Concat(item == "minecraft:air" ? [] : Candidates(item)));
            }
            case "minecraft:experience_orb":
            {
                string value = kind ?? (data?["Value"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out var n) ? n.ToString() : "1");
                return Join(value, ["minecraft:entity/experience_orb"]);
            }
            case "minecraft:falling_block":
            {
                string block = kind ?? Text(data?["BlockState"]?["Name"]) ?? "minecraft:sand";
                return Join(block, Candidates(block));
            }
            case "minecraft:leash_knot":
                return Join("", ["minecraft:entity/lead_knot"]);
        }
        if (id.EndsWith("minecart"))
        {
            string block = kind ?? Text(data?["DisplayState"]?["Name"]) ?? Name(id) switch
            {
                "hopper_minecart" => "minecraft:hopper", "chest_minecart" => "minecraft:chest", "furnace_minecart" => "minecraft:furnace",
                "tnt_minecart" => "minecraft:tnt", "spawner_minecart" => "minecraft:spawner",
                "command_block_minecart" => "minecraft:command_block", _ => "minecraft:air"
            };
            var textures = new List<string> { "minecraft:entity/minecart" };
            if (block == "minecraft:chest") textures.Add("minecraft:entity/chest/normal");
            else if (block == "minecraft:hopper") textures.AddRange(["minecraft:block/hopper_outside", "minecraft:block/hopper_inside", "minecraft:block/hopper_top"]);
            else if (block != "minecraft:air") textures.AddRange(Candidates(block).Skip(1));
            return Join(block, textures);
        }
        return "";
    }

    /// <summary>Flat-coloured quads and boxes, one surface per texture.</summary>
    private sealed class Mesher
    {
        private readonly Dictionary<(Texture2D?, Color), (List<Vector3> V, List<Vector2> UV)> _surfaces = new();

        private static readonly Vector3[][] Faces =
        [
            // Corners top-left, top-right, bottom-right, bottom-left as seen from outside; x/y/z pick min (0) or max (1).
            [new(1, 1, 0), new(0, 1, 0), new(0, 0, 0), new(1, 0, 0)],   // −Z (front)
            [new(0, 1, 1), new(1, 1, 1), new(1, 0, 1), new(0, 0, 1)],   // +Z
            [new(0, 1, 0), new(0, 1, 1), new(0, 0, 1), new(0, 0, 0)],   // −X
            [new(1, 1, 1), new(1, 1, 0), new(1, 0, 0), new(1, 0, 1)],   // +X
            [new(0, 1, 0), new(1, 1, 0), new(1, 1, 1), new(0, 1, 1)],   // +Y
            [new(0, 0, 1), new(1, 0, 1), new(1, 0, 0), new(0, 0, 0)],   // −Y
        ];

        /// <summary>A box from <paramref name="a"/> to <paramref name="b"/> (blocks); <paramref name="faces"/> bit i = face i above.</summary>
        public void Box(Transform3D at, Vector3 a, Vector3 b, Texture2D? texture, Rect2 uv, Color tint, int faces = 0b111111,
            Texture2D? topTexture = null)
        {
            // Animated textures are frames stacked downward: use the first.
            Rect2 Frame(Texture2D? t, Rect2 r) => t is not null && t.GetHeight() > t.GetWidth()
                ? new Rect2(r.Position.X, r.Position.Y * t.GetWidth() / t.GetHeight(), r.Size.X, r.Size.Y * t.GetWidth() / t.GetHeight()) : r;
            for (int f = 0; f < 6; f++)
            {
                if ((faces & (1 << f)) == 0) continue;
                var tex = f >= 4 && topTexture is not null ? topTexture : texture;
                var r = Frame(tex, uv);
                if (!_surfaces.TryGetValue((tex, tint), out var s)) _surfaces[(tex, tint)] = s = ([], []);
                var p = Faces[f].Select(c => at * new Vector3(c.X > 0 ? b.X : a.X, c.Y > 0 ? b.Y : a.Y, c.Z > 0 ? b.Z : a.Z)).ToArray();
                Vector2[] t = [r.Position, new(r.End.X, r.Position.Y), r.End, new(r.Position.X, r.End.Y)];
                foreach (int i in new[] { 0, 1, 2, 0, 2, 3 }) { s.V.Add(p[i]); s.UV.Add(t[i]); }
            }
        }

        public void CommitInto(ArrayMesh mesh)
        {
            foreach (var ((texture, tint), (v, uv)) in _surfaces)
            {
                var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = v.ToArray();
                arrays[(int)Mesh.ArrayType.TexUV] = uv.ToArray();
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                var material = (StandardMaterial3D)EntityMeshBuilder.Skin(texture, tint);
                if (texture is not null) material.AlbedoColor = tint;
                mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, material);
            }
        }
    }

    private static readonly Rect2 Whole = new(0, 0, 1, 1);

    /// <summary>
    /// An item as the game shows it: a flat sprite <paramref name="size"/> wide, or a small block with its faces.
    /// It stands on <paramref name="at"/>, or is centred on it; returns false when no texture was found.
    /// </summary>
    private static bool Item(Mesher m, Transform3D at, string[] textures, Func<string, Texture2D?> texture, float size, float blockSize,
        bool centred = false)
    {
        if (textures.Where(t => t.Contains(":item/")).Select(texture).FirstOrDefault(t => t is not null) is { } sprite)
        {
            float h = size / 2;
            // A flat item in a frame lies close to the back; a block item stands out by half its depth.
            if (centred) at = at.Translated(new Vector3(0, -h, blockSize / 2 - .005f));
            m.Box(at, new Vector3(-h, 0, 0), new Vector3(h, size, 0), sprite, Whole, Colors.White, 0b11);
            return true;
        }
        var faces = textures.Where(t => t.Contains(":block/")).Select(t => (t, texture(t))).Where(p => p.Item2 is not null).ToArray();
        if (faces.Length == 0) return false;
        var side = faces.FirstOrDefault(p => !p.t.EndsWith("_top")).Item2 ?? faces[0].Item2;
        var top = faces.FirstOrDefault(p => p.t.EndsWith("_top")).Item2 ?? side;
        float b = blockSize / 2;
        if (centred) at = at.Translated(new Vector3(0, -b, 0));
        m.Box(at, new Vector3(-b, 0, -b), new Vector3(b, blockSize, b), side, Whole, Colors.White, 0b111111, top);
        return true;
    }

    // An orb's icon (0–10) grows with its value, as in ExperienceOrb.getIcon.
    private static int OrbIcon(int value) => value switch
    {
        >= 2477 => 10, >= 1237 => 9, >= 617 => 8, >= 307 => 7, >= 149 => 6, >= 73 => 5, >= 37 => 4, >= 17 => 3, >= 7 => 2, >= 3 => 1, _ => 0
    };

    /// <summary>The mesh for a non-mob entity, or null when the type is not one of these.</summary>
    public static Mesh? Build(string id, string look, Func<string, Texture2D?> texture)
    {
        if (!Handles(id) || look.Length == 0) return null;
        var fields = look.Split('|');
        string content = fields[0].TrimStart('#');
        var textures = fields.Skip(1).ToArray();
        Texture2D? T(int i) => i < textures.Length ? texture(textures[i]) : null;
        var m = new Mesher();
        var mesh = new ArrayMesh();
        var at = Transform3D.Identity;

        if (id == "minecraft:item")
        {
            // Dropped items hover a little: a sprite half a block wide, a block a quarter block.
            if (!Item(m, at.Translated(new Vector3(0, .06f, 0)), textures, texture, .5f, .25f))
                m.Box(at, new Vector3(-.125f, 0, -.125f), new Vector3(.125f, .25f, .125f), null, Whole, new Color("ecca61"));
        }
        else if (id == "minecraft:experience_orb")
        {
            int icon = OrbIcon(int.TryParse(content, out var value) ? value : 1);
            var uv = new Rect2(icon % 4 * .25f, icon / 4 * .25f, .25f, .25f);
            var tint = new Color(.75f, 1, .2f);
            // Two crossed sprites, so the orb shows from every side (the game turns one toward the camera).
            m.Box(at, new Vector3(-.15f, .05f, 0), new Vector3(.15f, .35f, 0), T(0), uv, tint, 0b11);
            m.Box(at, new Vector3(0, .05f, -.15f), new Vector3(0, .35f, .15f), T(0), uv, tint, 0b1100);
        }
        else if (id is "minecraft:item_frame" or "minecraft:glow_item_frame")
        {
            // The item_frame block model: a 12×12 birch border one pixel deep and a 10×10 back half a pixel deep.
            // The entity sits 1/32 out from the wall, which is behind (+Z); the frame is centred on it.
            const float p = 1 / 16f;
            float wall = p / 2;
            var planks = T(0);
            void Strip(float x0, float y0, float x1, float y1) =>
                m.Box(at, new Vector3(x0 * p, y0 * p, wall - p), new Vector3(x1 * p, y1 * p, wall), planks,
                    new Rect2((8 + x0) / 16, (8 - y1) / 16, (x1 - x0) / 16, (y1 - y0) / 16), Colors.White);
            Strip(-6, -6, 6, -5);
            Strip(-6, 5, 6, 6);
            Strip(-6, -5, -5, 5);
            Strip(5, -5, 6, 5);
            m.Box(at, new Vector3(-5 * p, -5 * p, wall - p / 2), new Vector3(5 * p, 5 * p, wall), T(1),
                new Rect2(3 / 16f, 3 / 16f, 10 / 16f, 10 / 16f), Colors.White);
            if (content != "minecraft:air")
                Item(m, at.Translated(new Vector3(0, 0, wall - p / 2 - .13f)), textures.Skip(2).ToArray(), texture, .5f, .25f, true);
        }
        else if (id == "minecraft:falling_block")
        {
            if (!Item(m, at, textures.Where(t => t.Contains(":block/")).ToArray(), texture, 1, 1))
                m.Box(at, new Vector3(-.5f, 0, -.5f), new Vector3(.5f, 1, .5f), null, Whole, new Color("d8c88c"));
        }
        else if (id == "minecraft:leash_knot")
        {
            // LeashKnotModel, under the entity renderer's scale(-1,-1,1); the knot hangs from the fence post.
            var b = new EntityMeshBuilder(32, 32) { Base = new Transform3D(Basis.FromScale(new Vector3(-1, -1, 1)), Vector3.Zero) };
            b.Cube(Transform3D.Identity, -3, -8, -3, 6, 8, 6, 0, 0);
            b.CommitInto(mesh, EntityMeshBuilder.Skin(T(0), new Color("8a6a43")));
        }
        else if (id.EndsWith("minecart"))
        {
            // MinecartRenderer: translate(0, 0.375, 0), then the contents at 3/4 scale, then scale(-1,-1,1) and the cart.
            var flip = new Transform3D(Basis.FromScale(new Vector3(-1, -1, 1)), new Vector3(0, .375f, 0));
            var cart = new EntityMeshBuilder(64, 32) { Base = flip };
            cart.Cube(EntityMeshBuilder.Pose(0, 4, 0, Mathf.Pi / 2), -10, -8, -1, 20, 16, 2, 0, 10);
            cart.Cube(EntityMeshBuilder.Pose(-9, 4, 0, 0, 3 * Mathf.Pi / 2), -8, -9, -1, 16, 8, 2, 0, 0);
            cart.Cube(EntityMeshBuilder.Pose(9, 4, 0, 0, Mathf.Pi / 2), -8, -9, -1, 16, 8, 2, 0, 0);
            cart.Cube(EntityMeshBuilder.Pose(0, 4, -7, 0, Mathf.Pi), -8, -9, -1, 16, 8, 2, 0, 0);
            cart.Cube(EntityMeshBuilder.Pose(0, 4, 7), -8, -9, -1, 16, 8, 2, 0, 0);
            cart.CommitInto(mesh, EntityMeshBuilder.Skin(T(0), new Color("6b6b6b")));
            // Contents: a block 3/4 the size, its bottom at 0.28 (display offset 6).
            const float s = .75f, low = .28f;
            if (content == "minecraft:chest" && T(1) is { } chest)
            {
                var b = new EntityMeshBuilder(64, 64) { Outer = new Transform3D(Basis.FromScale(Vector3.One * s), new Vector3(0, low, 0)) };
                BlockEntityModels.Add(new Voxel(0, 0, 0, "minecraft:chest"), new Vector3(-.5f, 0, -.5f), (_, _, _) => b);
                b.CommitInto(mesh, EntityMeshBuilder.Skin(chest));
            }
            else if (content == "minecraft:hopper")
            {
                // The hopper's funnel: a rim, a bowl and a spout, with its outside and top textures.
                var outside = T(1);
                var top = T(3) ?? outside;
                float u = s / 16;
                m.Box(at, new Vector3(-8 * u, low + 10 * u, -8 * u), new Vector3(8 * u, low + 16 * u, 8 * u), outside,
                    new Rect2(0, 0, 1, 6 / 16f), Colors.White, 0b111111, top);
                m.Box(at, new Vector3(-6 * u, low + 4 * u, -6 * u), new Vector3(6 * u, low + 10 * u, 6 * u), outside,
                    new Rect2(2 / 16f, 6 / 16f, 12 / 16f, 6 / 16f), Colors.White);
                m.Box(at, new Vector3(-2 * u, low, -2 * u), new Vector3(2 * u, low + 4 * u, 2 * u), outside,
                    new Rect2(6 / 16f, 12 / 16f, 4 / 16f, 4 / 16f), Colors.White);
            }
            else if (content != "minecraft:air")
            {
                var faces = textures.Skip(1).Select(t => (t, texture(t))).Where(p => p.Item2 is not null).ToArray();
                if (faces.Length > 0)
                {
                    var side = faces.FirstOrDefault(f => !f.t.EndsWith("_top")).Item2 ?? faces[0].Item2;
                    var top = faces.FirstOrDefault(f => f.t.EndsWith("_top")).Item2 ?? side;
                    m.Box(at, new Vector3(-s / 2, low, -s / 2), new Vector3(s / 2, low + s, s / 2), side, Whole, Colors.White, 0b111111, top);
                }
            }
        }
        else if (Boat(id) is { } boat)
        {
            // BoatRenderer: translate(0, 0.375, 0), scale(-1,-1,1), rotate 90° about Y; BoatModel's hull and paddles.
            var skin = T(0);
            var b = new EntityMeshBuilder(128, skin?.GetHeight() ?? (boat.Chest ? 128 : 64))
            {
                Base = new Transform3D(Basis.FromScale(new Vector3(-1, -1, 1)) * new Basis(Vector3.Up, Mathf.Pi / 2), new Vector3(0, .375f, 0))
            };
            b.Cube(EntityMeshBuilder.Pose(0, 3, 1, Mathf.Pi / 2), -14, -9, -3, 28, 16, 3, 0, 0);
            b.Cube(EntityMeshBuilder.Pose(-15, 4, 4, 0, 3 * Mathf.Pi / 2), -13, -7, -1, 18, 6, 2, 0, 19);
            b.Cube(EntityMeshBuilder.Pose(15, 4, 0, 0, Mathf.Pi / 2), -8, -7, -1, 16, 6, 2, 0, 27);
            b.Cube(EntityMeshBuilder.Pose(0, 4, -9, 0, Mathf.Pi), -14, -7, -1, 28, 6, 2, 0, 35);
            b.Cube(EntityMeshBuilder.Pose(0, 4, 9), -14, -7, -1, 28, 6, 2, 0, 43);
            var left = EntityMeshBuilder.Pose(3, -5, 9, 0, 0, Mathf.Pi / 16);
            b.Cube(left, -1, 0, -5, 2, 2, 18, 62, 0);
            b.Cube(left, -1.001f, -3, 8, 1, 6, 7, 62, 0);
            var right = EntityMeshBuilder.Pose(3, -5, -9, 0, Mathf.Pi, Mathf.Pi / 16);
            b.Cube(right, -1, 0, -5, 2, 2, 18, 62, 20);
            b.Cube(right, -1.001f, -3, 8, 1, 6, 7, 62, 20);
            if (boat.Chest)
            {
                // ChestBoatModel adds a small chest behind the seat.
                var chest = EntityMeshBuilder.Pose(-2, -5, -6, 0, -Mathf.Pi / 2);
                b.Cube(chest, 0, 0, 0, 12, 8, 12, 0, 76);
                b.Cube(EntityMeshBuilder.Pose(-2, -9, -6, 0, -Mathf.Pi / 2), 0, 0, 0, 12, 4, 12, 0, 59);
                b.Cube(EntityMeshBuilder.Pose(-1, -6, -1, 0, -Mathf.Pi / 2), 0, 0, 0, 2, 4, 1, 0, 59);
            }
            b.CommitInto(mesh, EntityMeshBuilder.Skin(skin, new Color("9c7a4a")));
        }
        m.CommitInto(mesh);
        return mesh.GetSurfaceCount() > 0 ? mesh : null;
    }
}
