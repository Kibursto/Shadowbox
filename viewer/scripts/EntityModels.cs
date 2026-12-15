using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

/// <summary>
/// Builds meshes the way vanilla entity models do: cubes in model pixels with <c>texOffs</c> skin layout,
/// part poses (pivot + ZYX rotation) and a renderer transform. Follows <c>ModelPart.Cube</c> face and UV order
/// so the client's own entity textures land where the game puts them.
/// </summary>
internal sealed class EntityMeshBuilder(int textureWidth, int textureHeight)
{
    private readonly List<Vector3> _vertices = [];
    private readonly List<Vector2> _uv = [];
    private readonly List<Vector3> _normals = [];
    private readonly List<Color> _colors = [];

    /// <summary>Stored light (sky × 16 + block) baked into the cubes added from now on; for meshes that merge many blocks.</summary>
    public byte Light = BlockLighting.Daylight;

    /// <summary>Renderer transform applied after the part pose, in blocks (model pixels are divided by 16 first).</summary>
    public Transform3D Base = Transform3D.Identity;

    /// <summary>Applied after <see cref="Base"/>, for models placed inside another (a minecart's chest).</summary>
    public Transform3D Outer = Transform3D.Identity;

    public bool IsEmpty => _vertices.Count == 0;

    /// <summary>Part pose: offset in model pixels and rotation in radians, applied as Z·Y·X like <c>PartPose</c>.</summary>
    public static Transform3D Pose(float x = 0, float y = 0, float z = 0, float xRot = 0, float yRot = 0, float zRot = 0) =>
        new(new Basis(Vector3.Back, zRot) * new Basis(Vector3.Up, yRot) * new Basis(Vector3.Right, xRot), new Vector3(x, y, z));

    public void Cube(Transform3D pose, float x, float y, float z, float w, float h, float d, int u, int v,
        float inflate = 0, bool mirror = false)
    {
        float x0 = x - inflate, y0 = y - inflate, z0 = z - inflate;
        float x1 = x + w + inflate, y1 = y + h + inflate, z1 = z + d + inflate;
        if (mirror) (x0, x1) = (x1, x0);
        Vector3 V(float px, float py, float pz) => Outer * (Base * (pose * new Vector3(px, py, pz) / 16f));
        Vector3 v0 = V(x0, y0, z0), v1 = V(x1, y0, z0), v2 = V(x1, y1, z0), v3 = V(x0, y1, z0);
        Vector3 v4 = V(x0, y0, z1), v5 = V(x1, y0, z1), v6 = V(x1, y1, z1), v7 = V(x0, y1, z1);
        float f4 = u, f5 = u + d, f6 = u + d + w, f7 = u + d + w + w, f8 = u + d + w + d, f9 = u + d + w + d + w;
        float f10 = v, f11 = v + d, f12 = v + d + h;
        Face([v5, v4, v0, v1], f5, f10, f6, f11);   // down (model -y)
        Face([v2, v3, v7, v6], f6, f11, f7, f10);   // up (model +y)
        Face([v0, v4, v7, v3], f4, f11, f5, f12);   // west
        Face([v1, v0, v3, v2], f5, f11, f6, f12);   // north
        Face([v5, v1, v2, v6], f6, f11, f8, f12);   // east
        Face([v4, v5, v6, v7], f8, f11, f9, f12);   // south
    }

    private void Face(Vector3[] p, float u1, float v1, float u2, float v2)
    {
        Vector2[] uv = [new(u2, v1), new(u1, v1), new(u1, v2), new(u2, v2)];
        var normal = (p[1] - p[0]).Cross(p[2] - p[0]).Normalized();
        foreach (int i in new[] { 0, 1, 2, 0, 2, 3 })
        {
            _vertices.Add(p[i]);
            _uv.Add(new Vector2(uv[i].X / textureWidth, uv[i].Y / textureHeight));
            _normals.Add(normal);
            _colors.Add(LightingShader.Vertex(Light));
        }
    }

    public ArrayMesh Commit(Material material)
    {
        var mesh = new ArrayMesh();
        CommitInto(mesh, material);
        return mesh;
    }

    /// <summary>Adds the cubes as one more surface of <paramref name="mesh"/> (nothing when there are none).</summary>
    public void CommitInto(ArrayMesh mesh, Material material)
    {
        if (_vertices.Count == 0) return;
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = _vertices.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = _uv.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = _normals.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = _colors.ToArray();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, material);
    }

    private static readonly Shader?[] SkinShaders = new Shader?[4];

    /// <summary>
    /// The one entity shader (alpha-cut, or blended for see-through skins like the slime's shell), shared by every
    /// entity material. Light: MultiMesh custom data for materials marked per_instance (mobs, sampled where they
    /// stand; see <see cref="UseInstanceLight"/>), else the vertex colour (r sky, g = 1 − block; block entities),
    /// which is white, i.e. daylight, on meshes without colours. Darkens with the time of day like blocks.
    /// Unshaded, plus a lit variant used only while the sun casts shadows (see TexturedMeshBuilder.BlockShader).
    /// </summary>
    private static Shader SkinShader(bool blend, bool lit)
    {
        int index = (blend ? 1 : 0) | (lit ? 2 : 0);
        if (SkinShaders[index] is { } shader && GodotObject.IsInstanceValid(shader)) return shader;
        LightingShader.Ensure();
        return SkinShaders[index] = new Shader { Code = "shader_type spatial;\nrender_mode " +
            (lit ? "cull_disabled, ambient_light_disabled, specular_disabled" : "unshaded, cull_disabled") + (blend ? ", depth_draw_opaque" : "") + ";\n" +
            "uniform sampler2D tex : source_color, filter_nearest; uniform bool textured = true; uniform bool per_instance = false; uniform vec4 albedo : source_color = vec4(1.0);" +
            LightingShader.Code + """
            varying vec3 sb_base;
            """ + (lit ? """
            varying vec3 sb_extra;
            void vertex() {
                vec2 l = per_instance ? INSTANCE_CUSTOM.rg : vec2(COLOR.r, 1.0 - COLOR.g);
                vec3 base, extra;
                sb_sun_split(l.x, l.y, base, extra);
                sb_base = base;
                sb_extra = extra;
            }
            """ : """
            void vertex() {
                vec2 l = per_instance ? INSTANCE_CUSTOM.rg : vec2(COLOR.r, 1.0 - COLOR.g);
                sb_base = sb_lightmap(l.x, l.y);
            }
            """) + """
            void fragment() {
                vec4 t = textured ? texture(tex, UV) : vec4(1.0);
                t *= albedo;
            """ + (blend ? "    ALPHA = t.a;\n" : "    if (t.a < 0.1) discard;\n") +
            (lit ? "    EMISSION = t.rgb * sb_base;\n    ALBEDO = t.rgb;\n}\n" +
                "void light() {\n    DIFFUSE_LIGHT += sb_sun_light(ALBEDO, sb_base, sb_extra, ATTENUATION * clamp(dot(NORMAL, LIGHT) * 3.0, 0.0, 1.0));\n}\n"
                : "    ALBEDO = t.rgb * sb_base;\n}\n") };
    }

    /// <summary>Makes the entity materials of these meshes take their light from MultiMesh custom data.</summary>
    public static void UseInstanceLight(IEnumerable<Mesh> meshes)
    {
        foreach (var mesh in meshes)
            for (int i = 0; i < mesh.GetSurfaceCount(); i++)
                if (mesh.SurfaceGetMaterial(i) is ShaderMaterial material && material.Shader is { } shader && SkinShaders.Contains(shader))
                    material.SetShaderParameter("per_instance", true);
    }

    /// <summary>Unshaded, alpha-cut, double-sided material matching the block meshes' lighting.</summary>
    /// <param name="tint">Multiplies the texture (the sheep's wool colour); see-through when its alpha is below 1.</param>
    public static ShaderMaterial Skin(Texture2D? texture, Color? fallback = null, Color? tint = null)
    {
        bool blend = tint is { A: < 1 };
        var material = new ShaderMaterial();
        var plain = SkinShader(blend, false);
        LightingShader.Track(material, plain, plain, SkinShader(blend, true));
        if (texture is not null) material.SetShaderParameter("tex", texture);
        material.SetShaderParameter("textured", texture is not null);
        material.SetShaderParameter("albedo", texture is null ? tint ?? fallback ?? Colors.Gray : tint ?? Colors.White);
        return material;
    }
}

/// <summary>Vanilla villager model (body, head, nose, robe, folded arms, hat layers) plus layered skins.</summary>
internal static class VillagerModel
{
    // Living-entity renderer: scale(-1,-1,1) then translate(0,-1.501,0); feet at y = 0.
    private static readonly Transform3D Living = new(Basis.FromScale(new Vector3(-1, -1, 1)), new Vector3(0, 1.501f, 0));
    private static readonly Transform3D Flip = new(Basis.FromScale(new Vector3(-1, -1, 1)), Vector3.Zero);

    /// <summary>Torso, head, hat and arms in one mesh; legs separately so they can swing around their hip pivots.</summary>
    public static Mesh[] Parts(Material material)
    {
        var body = new EntityMeshBuilder(64, 64) { Base = Living };
        var zero = Transform3D.Identity;
        body.Cube(zero, -4, -10, -4, 8, 10, 8, 0, 0);                                     // head
        body.Cube(zero, -4, -10, -4, 8, 10, 8, 32, 0, .51f);                              // hat
        body.Cube(EntityMeshBuilder.Pose(xRot: -Mathf.Pi / 2), -8, -8, -6, 16, 16, 1, 30, 47); // hat rim
        body.Cube(EntityMeshBuilder.Pose(0, -2, 0), -1, -1, -6, 2, 4, 2, 24, 0);           // nose
        body.Cube(zero, -4, 0, -3, 8, 12, 6, 16, 20);                                     // body
        body.Cube(zero, -4, 0, -3, 8, 20, 6, 0, 38, .5f);                                 // robe
        var arms = EntityMeshBuilder.Pose(0, 3, -1, -.75f);
        body.Cube(arms, -8, -2, -2, 4, 8, 4, 44, 22);
        body.Cube(arms, 4, -2, -2, 4, 8, 4, 44, 22, mirror: true);
        body.Cube(arms, -4, 2, -2, 8, 4, 4, 40, 38);
        // Legs are built around their pivot; ObservedActors places them at (±2/16, 12/16) above the feet.
        var right = new EntityMeshBuilder(64, 64) { Base = Flip };
        right.Cube(Transform3D.Identity, -2, 0, -2, 4, 12, 4, 0, 22);
        var left = new EntityMeshBuilder(64, 64) { Base = Flip };
        left.Cube(Transform3D.Identity, -2, 0, -2, 4, 12, 4, 0, 22, mirror: true);
        return [body.Commit(material), right.Commit(material), left.Commit(material)];
    }

    /// <summary>Appearance key from saved <c>VillagerData</c>: biome type, profession and level.</summary>
    public static string Key(SceneEntity entity)
    {
        var data = entity.Data["VillagerData"] as System.Text.Json.Nodes.JsonObject;
        string Name(string field, string fallback) =>
            (data?[field]?.GetValue<string>() ?? fallback).Replace("minecraft:", "");
        int level = data?["level"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<int>(out var n) ? n : 1;
        return $"{Name("type", "plains")}|{Name("profession", "none")}|{Math.Clamp(level, 1, 5)}";
    }

    private static readonly string[] Levels = ["stone", "iron", "gold", "emerald", "diamond"];

    /// <summary>Composites base skin, biome outfit, profession outfit and level badge the way the render layers stack.</summary>
    public static Texture2D? Skin(string key, Func<string, Image?> load)
    {
        var parts = key.Split('|');
        if (load("minecraft:entity/villager/villager") is not { } baseImage) return null;
        var image = (Image)baseImage.Duplicate();
        image.Convert(Image.Format.Rgba8);
        void Layer(string id)
        {
            if (load(id) is not { } layer || layer.GetSize() != image.GetSize()) return;
            var copy = (Image)layer.Duplicate();
            copy.Convert(Image.Format.Rgba8);
            image.BlendRect(copy, new Rect2I(Vector2I.Zero, copy.GetSize()), Vector2I.Zero);
        }
        Layer($"minecraft:entity/villager/type/{parts[0]}");
        if (parts[1] != "none")
        {
            Layer($"minecraft:entity/villager/profession/{parts[1]}");
            if (parts[1] != "nitwit") Layer($"minecraft:entity/villager/profession_level/{Levels[int.Parse(parts[2]) - 1]}");
        }
        return ImageTexture.CreateFromImage(image);
    }
}

/// <summary>Blocks the game draws with block-entity renderers: chests, beds, signs, banners, heads, shulker boxes.</summary>
internal static class BlockEntityModels
{
    private static readonly string[] Dyes =
        ["white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray", "light_gray", "cyan", "purple",
         "blue", "brown", "green", "red", "black"];
    private static readonly string[] Colors16 =
        ["f9fffe", "f9801d", "c74ebd", "3ab3da", "fed83d", "80c71f", "f38baa", "474f52", "9d9d97", "169c9c", "8932b8",
         "3c44aa", "835432", "5e7c16", "b02e26", "1d1d21"];

    private static float YRot(Voxel block) => block.Properties?.GetValueOrDefault("facing") switch
    {
        "west" => 90, "north" => 180, "east" => 270, _ => 0
    };

    private static string Name(string id) => id.StartsWith("minecraft:", StringComparison.Ordinal) ? id[10..] : id;

    /// <summary>Entity texture each block uses (null when it is drawn with a flat colour).</summary>
    public static string? Texture(Voxel block)
    {
        var name = Name(block.Id);
        var type = block.Properties?.GetValueOrDefault("type");
        string side = type is "left" or "right" ? "_" + type : "";
        if (name == "chest") return "minecraft:entity/chest/normal" + side;
        if (name == "trapped_chest") return "minecraft:entity/chest/trapped" + side;
        if (name == "ender_chest") return "minecraft:entity/chest/ender";
        if (name.EndsWith("_bed")) return "minecraft:entity/bed/" + name[..^4];
        if (name.EndsWith("_hanging_sign")) return null;
        if (name.EndsWith("_wall_sign")) return "minecraft:entity/signs/" + name[..^10];
        if (name.EndsWith("_sign")) return "minecraft:entity/signs/" + name[..^5];
        return null;
    }

    /// <summary>
    /// Adds the block's model, in coordinates relative to the selection origin, to the builder for its texture.
    /// Builders are keyed by texture id, or by "#rrggbb" for flat-coloured shapes.
    /// </summary>
    public static void Add(Voxel block, Vector3 cell, Func<string, int, int, EntityMeshBuilder> builder)
    {
        var name = Name(block.Id);
        var texture = Texture(block);
        var at = new Transform3D(Basis.Identity, cell);
        // Block-entity renderers rotate around the block centre.
        Transform3D Facing(float degrees) => at * new Transform3D(Basis.Identity, new Vector3(.5f, 0, .5f)) *
            new Transform3D(new Basis(Vector3.Up, Mathf.DegToRad(degrees)), Vector3.Zero) *
            new Transform3D(Basis.Identity, new Vector3(-.5f, 0, -.5f));

        if (name is "chest" or "trapped_chest" or "ender_chest")
        {
            var b = builder(texture!, 64, 64);
            b.Base = Facing(-YRot(block));
            var lid = EntityMeshBuilder.Pose(0, 9, 1);
            switch (block.Properties?.GetValueOrDefault("type"))
            {
                // "left" has its partner clockwise of the facing (west when facing south): it reaches x = 0.
                case "left":
                    b.Cube(Transform3D.Identity, 0, 0, 1, 15, 10, 14, 0, 19);
                    b.Cube(lid, 0, 0, 0, 15, 5, 14, 0, 0);
                    b.Cube(lid, 0, -2, 14, 1, 4, 1, 0, 0);
                    break;
                case "right":
                    b.Cube(Transform3D.Identity, 1, 0, 1, 15, 10, 14, 0, 19);
                    b.Cube(lid, 1, 0, 0, 15, 5, 14, 0, 0);
                    b.Cube(lid, 15, -2, 14, 1, 4, 1, 0, 0);
                    break;
                default:
                    b.Cube(Transform3D.Identity, 1, 0, 1, 14, 10, 14, 0, 19);
                    b.Cube(lid, 1, 0, 0, 14, 5, 14, 0, 0);
                    b.Cube(lid, 7, -2, 14, 2, 4, 1, 0, 0);
                    break;
            }
            return;
        }
        if (name.EndsWith("_bed"))
        {
            // BedRenderer.renderPiece: translate(0, 9/16, 0) · rotX(90) · about centre rotZ(180 + facing).
            var b = builder(texture!, 64, 64);
            b.Base = at * new Transform3D(Basis.Identity, new Vector3(0, .5625f, 0)) *
                new Transform3D(new Basis(Vector3.Right, Mathf.Pi / 2), Vector3.Zero) *
                new Transform3D(Basis.Identity, new Vector3(.5f, .5f, .5f)) *
                new Transform3D(new Basis(Vector3.Back, Mathf.DegToRad(180 + YRot(block))), Vector3.Zero) *
                new Transform3D(Basis.Identity, new Vector3(-.5f, -.5f, -.5f));
            if (block.Properties?.GetValueOrDefault("part") == "foot")
            {
                b.Cube(Transform3D.Identity, 0, 0, 0, 16, 16, 6, 0, 22);
                b.Cube(EntityMeshBuilder.Pose(xRot: Mathf.Pi / 2), 0, 6, 0, 3, 3, 3, 50, 0);
                b.Cube(EntityMeshBuilder.Pose(xRot: Mathf.Pi / 2, zRot: 3 * Mathf.Pi / 2), -16, 6, 0, 3, 3, 3, 50, 12);
            }
            else
            {
                b.Cube(Transform3D.Identity, 0, 0, 0, 16, 16, 6, 0, 0);
                b.Cube(EntityMeshBuilder.Pose(xRot: Mathf.Pi / 2, zRot: Mathf.Pi / 2), 0, 6, 0, 3, 3, 3, 50, 6);
                b.Cube(EntityMeshBuilder.Pose(xRot: Mathf.Pi / 2, zRot: Mathf.Pi), -16, 6, 0, 3, 3, 3, 50, 18);
            }
            return;
        }
        if (texture is not null && name.EndsWith("_sign"))
        {
            // SignRenderer: centre, rotate, wall offset, scale(2/3, -2/3, -2/3).
            bool wall = name.EndsWith("_wall_sign");
            float degrees = wall ? -YRot(block) :
                -(int.TryParse(block.Properties?.GetValueOrDefault("rotation"), out var r) ? r : 0) * 22.5f;
            var b = builder(texture, 64, 32);
            b.Base = at * new Transform3D(Basis.Identity, new Vector3(.5f, .5f, .5f)) *
                new Transform3D(new Basis(Vector3.Up, Mathf.DegToRad(degrees)), Vector3.Zero) *
                new Transform3D(Basis.Identity, wall ? new Vector3(0, -.3125f, -.4375f) : Vector3.Zero) *
                new Transform3D(Basis.FromScale(new Vector3(2 / 3f, -2 / 3f, -2 / 3f)), Vector3.Zero);
            b.Cube(Transform3D.Identity, -12, -14, -1, 24, 12, 2, 0, 0);
            if (!wall) b.Cube(Transform3D.Identity, -1, -2, -1, 2, 14, 2, 0, 14);
            return;
        }
        // Flat-coloured approximations at vanilla size for the remaining renderers.
        string colour = Colour(name);
        var flat = builder(colour, 16, 16);
        flat.Base = Facing(-YRot(block));
        if (name.EndsWith("_hanging_sign"))
        {
            flat.Cube(Transform3D.Identity, 1, 0, 7, 14, 10, 2, 0, 0);
            flat.Cube(Transform3D.Identity, 3, 10, 8, 1, 6, 0.01f, 0, 0);
            flat.Cube(Transform3D.Identity, 12, 10, 8, 1, 6, 0.01f, 0, 0);
        }
        else if (name.EndsWith("_wall_banner"))
            flat.Cube(Transform3D.Identity, -2, -14, 0, 20, 30, 1, 0, 0);
        else if (name.EndsWith("_banner"))
        {
            flat.Cube(Transform3D.Identity, 7, 0, 7, 2, 28, 2, 0, 0);
            flat.Cube(Transform3D.Identity, -2, 2, 6, 20, 26, 1, 0, 0);
        }
        else if (name.Contains("_wall_"))
            flat.Cube(Transform3D.Identity, 4, 4, 0, 8, 8, 8, 0, 0);
        else if (name.EndsWith("_skull") || name.EndsWith("_head"))
            flat.Cube(Transform3D.Identity, 4, 0, 4, 8, 8, 8, 0, 0);
        else if (name == "decorated_pot")
            flat.Cube(Transform3D.Identity, 1, 0, 1, 14, 16, 14, 0, 0);
        else
            flat.Cube(Transform3D.Identity, 0, 0, 0, 16, 16, 16, 0, 0);
    }

    private static string Colour(string name)
    {
        for (int i = 0; i < Dyes.Length; i++)
            if (name.StartsWith(Dyes[i] + "_", StringComparison.Ordinal)) return "#" + Colors16[i];
        return name switch
        {
            _ when name.StartsWith("skeleton") => "#d8d8d0",
            _ when name.StartsWith("wither_skeleton") => "#2a2a2a",
            _ when name.StartsWith("zombie") => "#4d7a3a",
            _ when name.StartsWith("creeper") => "#5fb04a",
            _ when name.StartsWith("piglin") => "#e0a08a",
            _ when name.StartsWith("dragon") => "#1e1b24",
            _ when name.StartsWith("player") => "#6b4a2f",
            _ when name.Contains("shulker_box") => "#8e5f8e",
            _ when name.EndsWith("hanging_sign") => "#a07c4f",
            "decorated_pot" => "#9a5b3f",
            _ => "#8d8d8d"
        };
    }
}
