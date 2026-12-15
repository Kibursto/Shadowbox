using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

internal static class SavedContentsPreview
{
    public static Node3D Build(SavedWorldContents contents, int originX, int originZ, bool includeFluids = true, bool includeEntities = true,
        IReadOnlyDictionary<string, TextureInfo>? fluidSkins = null, IReadOnlyDictionary<string, Texture2D>? blockTextures = null)
    {
        var result = new Node3D { Name = "SavedContents" };
        var entities = includeEntities ? contents.Scene.Entities ?? [] : [];
        var blockEntities = contents.Scene.BlockEntities ?? [];

        foreach (var group in entities.GroupBy(e => e.Id))
        {
            var (size, color) = group.Key switch
            {
                "minecraft:villager" or "minecraft:wandering_trader" => (new Vector3(.52f, 1.7f, .42f), new Color("b88b61")),
                "minecraft:cow" or "minecraft:mooshroom" => (new Vector3(.7f, 1.2f, 1.12f), new Color("694c3d")),
                "minecraft:sheep" => (new Vector3(.65f, 1.1f, 1f), new Color("ede6d3")),
                "minecraft:pig" => (new Vector3(.65f, .85f, .95f), new Color("e6979d")),
                "minecraft:item" or "minecraft:experience_orb" => (Vector3.One * .24f, new Color("ecca61")),
                _ => (Vector3.One * .55f, new Color("8ca7a5"))
            };
            AddInstances(group.Key, size, color, group.Select(entity =>
            {
                float width = entity.Data["Width"]?.GetValue<float>() ?? size.X;
                float height = entity.Data["Height"]?.GetValue<float>() ?? size.Y;
                var scale = new Vector3(width / size.X, height / size.Y, width / size.X);
                return new Transform3D(new Basis(Vector3.Up, -Mathf.DegToRad(entity.Yaw)).Scaled(scale),
                    At(entity.X, entity.Y + height / 2, entity.Z));
            }));
        }

        // Blocks drawn by block-entity renderers (chests, beds, signs…) use vanilla model geometry and the client's
        // entity textures; everything else with a block entity (hoppers, furnaces…) is part of the terrain mesh.
        var builders = new Dictionary<string, EntityMeshBuilder>();
        var drawn = new Dictionary<string, int>();
        foreach (var entity in blockEntities)
        {
            if (contents.Terrain.Block((int)entity.X, (int)entity.Y, (int)entity.Z) is not { } state ||
                !SavedWorldContents.DrawnByEntityRenderer(state.Id)) continue;
            // Chests, beds and signs share a mesh per texture, so each one's stored light goes into its vertices.
            byte light = contents.Terrain.Light((int)entity.X, (int)entity.Y, (int)entity.Z);
            BlockEntityModels.Add(state, At((int)entity.X, (int)entity.Y, (int)entity.Z), (texture, width, height) =>
            {
                if (texture[0] != '#' && blockTextures?.ContainsKey(texture) != true) texture = "#a77b46";
                if (!builders.TryGetValue(texture, out var builder))
                    builders[texture] = builder = new EntityMeshBuilder(width, height);
                builder.Light = light;
                return builder;
            });
            drawn[entity.Id] = drawn.GetValueOrDefault(entity.Id) + 1;
        }
        foreach (var (texture, builder) in builders)
        {
            if (builder.IsEmpty) continue;
            var material = texture[0] == '#'
                ? EntityMeshBuilder.Skin(null, new Color(texture))
                : EntityMeshBuilder.Skin(blockTextures![texture]);
            result.AddChild(new MeshInstance3D { Name = "BlockEntity " + texture.Replace(':', '_').Replace('/', '_'),
                Mesh = builder.Commit(material) });
        }
        result.SetMeta("block_entities_drawn", drawn.Values.Sum());

        if (!includeFluids) return result;
        var liquids = new Node3D { Name = "SavedFluids" };
        result.AddChild(liquids);
        var index = contents.Fluids.ToDictionary(f => (f.Block.X, f.Block.Y, f.Block.Z));
        foreach (var group in contents.Fluids.GroupBy(f => f.Kind))
        {
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            var arrows = new List<Vector3>();
            var uv = new List<Vector2>();
            var lights = new List<Color>();
            var arrowLights = new List<Color>();
            Color fluidLight = default;
            foreach (var fluid in group)
            {
                var b = fluid.Block;
                // The liquid's own stored light, or the cell above it where that is brighter (the surface faces up);
                // lava gives off full light.
                byte up = contents.Terrain.Light(b.X, b.Y + 1, b.Z);
                fluidLight = LightingShader.Vertex(BlockLighting.Pack(Math.Max(b.SkyLight, BlockLighting.Sky(up)),
                    fluid.Kind == "minecraft:lava" ? 15 : Math.Max(b.BlockLight, BlockLighting.Block(up))));
                bool covered = index.TryGetValue((b.X, b.Y + 1, b.Z), out var above) && above.Kind == fluid.Kind;
                float height = covered ? 1f : (float)fluid.Height;
                var corner = At(b.X, b.Y + height, b.Z);
                if (!covered)
                {
                    AddQuad(corner, corner + Vector3.Right, corner + Vector3.Right + Vector3.Back,
                        corner + Vector3.Back);
                    AddArrow(corner + new Vector3(.5f, .025f, .5f),
                        new Vector3((float)fluid.FlowX, 0, (float)fluid.FlowZ), Vector3.Up);
                }

                foreach (var (dx, dz, offset, span) in FluidSides)
                {
                    int x = b.X + dx, z = b.Z + dz;
                    if (contents.Terrain.Occludes(x, b.Y, z)) continue;
                    float bottom = 0;
                    if (index.TryGetValue((x, b.Y, z), out var neighbor) && neighbor.Kind == fluid.Kind)
                    {
                        bool neighborCovered = index.TryGetValue((x, b.Y + 1, z), out var upper) &&
                            upper.Kind == fluid.Kind;
                        bottom = neighborCovered ? 1f : (float)neighbor.Height;
                    }
                    if (bottom >= height) continue;
                    var top = corner + offset;
                    var drop = Vector3.Down * (height - bottom);
                    AddQuad(top, top + span, top + span + drop, top + drop);
                    if (fluid.FlowY < -.05 && height - bottom > .5f)
                    {
                        var normal = new Vector3(dx, 0, dz);
                        AddArrow(top + (span + drop) * .5f + normal * .025f, Vector3.Down, normal);
                    }
                }
            }
            var color = group.Key == "minecraft:water" ? new Color(.21f, .49f, .75f, .76f) : new Color("db5b24");
            AddGeometry(liquids, vertices, indices, Mesh.PrimitiveType.Triangles, color, uv,
                fluidSkins?.GetValueOrDefault(group.Key), lights);
            AddGeometry(liquids, arrows, [], Mesh.PrimitiveType.Lines, new Color("e7f6fa"), lights: arrowLights);

            void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                int start = vertices.Count;
                vertices.AddRange([a, b, c, d]);
                lights.AddRange([fluidLight, fluidLight, fluidLight, fluidLight]);
                uv.AddRange([new(0, 0), new(1, 0), new(1, 1), new(0, 1)]);
                indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
            }

            void AddArrow(Vector3 midpoint, Vector3 flow, Vector3 normal)
            {
                if (flow.LengthSquared() < .001f) return;
                var direction = flow.Normalized();
                var tip = midpoint + direction * .32f;
                arrows.AddRange([midpoint - direction * .24f, tip,
                    tip, tip - direction.Rotated(normal, .6f) * .13f,
                    tip, tip - direction.Rotated(normal, -.6f) * .13f]);
                for (int i = 0; i < 6; i++) arrowLights.Add(fluidLight);
            }
        }
        return result;

        Vector3 At(double x, double y, double z) => new((float)(x - originX), (float)y, (float)(z - originZ));
        void AddInstances(string id, Vector3 size, Color color, IEnumerable<Transform3D> transforms)
        {
            var moves = transforms.ToArray();
            var mesh = new BoxMesh { Size = size, Material = Material(color) };
            var instances = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = moves.Length
            };
            for (int i = 0; i < moves.Length; i++) instances.SetInstanceTransform(i, moves[i]);
            result.AddChild(new MultiMeshInstance3D { Name = id.Replace(':', '_').Replace('/', '_'), Multimesh = instances });
        }
    }

    private static readonly (int X, int Z, Vector3 Offset, Vector3 Span)[] FluidSides =
    [
        (-1, 0, Vector3.Zero, Vector3.Back), (1, 0, Vector3.Right, Vector3.Back),
        (0, -1, Vector3.Zero, Vector3.Right), (0, 1, Vector3.Back, Vector3.Right)
    ];

    public static bool IsChest(string id) => id is "minecraft:chest" or "minecraft:trapped_chest" or "minecraft:ender_chest";

    private static void AddGeometry(Node3D parent, List<Vector3> vertices, List<int> indices, Mesh.PrimitiveType type, Color color, List<Vector2>? uv = null, TextureInfo? skin = null,
        List<Color>? lights = null)
    {
        if (vertices.Count == 0) return;
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        if (indices.Count > 0) arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        if (uv is not null) arrays[(int)Mesh.ArrayType.TexUV] = uv.ToArray();
        if (lights is not null && (skin is not null || type == Mesh.PrimitiveType.Lines)) arrays[(int)Mesh.ArrayType.Color] = lights.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(type, arrays);
        // Flow arrows take the light of their liquid through the shared entity shader (vertex colour).
        // Liquids cast no shadow (the sun lights the bed under shallow water, and it saves the shadow pass a large mesh).
        parent.AddChild(new MeshInstance3D { Mesh = mesh, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = skin is not null ? FluidMaterial(skin, color) : lights is not null ? EntityMeshBuilder.Skin(null, color) : Material(color) });
    }

    private static Shader? _fluidShader;

    private static ShaderMaterial FluidMaterial(TextureInfo image, Color color)
    {
        // Shared: the liquid surface is rebuilt whenever liquids move, and each rebuild must not compile a shader.
        // Vertex colour: r = sky light, g = 1 − block light (see LightingShader.Vertex).
        LightingShader.Ensure();
        if (_fluidShader is null || !GodotObject.IsInstanceValid(_fluidShader)) _fluidShader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled;
            uniform sampler2D tex : source_color, filter_nearest;
            uniform float frames = 1.0;
            uniform float frame_time = 0.05;
            uniform vec4 tint : source_color;
            """ + LightingShader.Code + """
            varying vec3 light;
            varying vec3 world;
            varying float open_sky;
            void vertex() {
                light = sb_lightmap(COLOR.r, 1.0 - COLOR.g);
                world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
                open_sky = COLOR.r;
            }
            // Slope of a few travelling ripples (no texture): x and z of the surface's gradient.
            vec2 ripples(vec2 p, float t) {
                vec2 g = vec2(0.0);
                g += vec2(0.8, 0.6) * cos(dot(p, vec2(0.8, 0.6)) * 1.9 + t * 1.6) * 0.045;
                g += vec2(-0.5, 0.86) * cos(dot(p, vec2(-0.5, 0.86)) * 3.1 + t * 2.3) * 0.03;
                g += vec2(0.2, -0.98) * cos(dot(p, vec2(0.2, -0.98)) * 5.3 + t * 3.1) * 0.018;
                g += vec2(-0.93, -0.37) * cos(dot(p, vec2(-0.93, -0.37)) * 8.7 + t * 4.2) * 0.01;
                // Fine ripples break the sun's reflection into small sparkles.
                g += vec2(0.62, -0.78) * cos(dot(p, vec2(0.62, -0.78)) * 17.3 + t * 5.9) * 0.008;
                g += vec2(-0.28, 0.96) * cos(dot(p, vec2(-0.28, 0.96)) * 29.1 + t * 7.7) * 0.006;
                return g;
            }
            void fragment() {
                float frame = mod(floor(TIME / frame_time), frames);
                vec4 texel = texture(tex, vec2(UV.x, (clamp(UV.y, 0.0001, 0.9999) + frame) / frames));
                vec3 color = texel.rgb * tint.rgb * light;
                float alpha = texel.a * tint.a;
                if (tint.a < 0.999 && sb_water > 0.5) {
                    // 「水面」: a slightly deeper colour, a rippled surface reflecting the sky (fresnel) and the sun.
                    vec3 n = normalize(cross(dFdx(world), dFdy(world)));
                    vec3 eye = normalize(CAMERA_POSITION_WORLD - world);
                    if (dot(n, eye) < 0.0) n = -n;
                    if (n.y > 0.7) n = normalize(vec3(-ripples(world.xz, TIME), 1.0).xzy);
                    float facing = max(dot(n, eye), 0.0);
                    float fresnel = 0.02 + 0.98 * pow(1.0 - facing, 5.0);
                    vec3 r = reflect(-eye, n);
                    vec3 sky = mix(sb_sky_horizon, sb_sky_zenith, smoothstep(0.0, 0.6, max(r.y, 0.0)));
                    // Only open water reflects the sky; in caves and under roofs the stored sky light is low.
                    float outside = smoothstep(0.3, 0.95, open_sky);
                    color *= vec3(0.9, 0.95, 1.0);
                    color = mix(color, sky * max(light, vec3(0.25)), clamp(fresnel * 0.8 * outside, 0.0, 1.0));
                    float glint = pow(max(dot(r, sb_sun_dir), 0.0), 1400.0) * sb_glint * outside;
                    color += sb_sun_color * glint * 2.0;
                    // Seen from above the water keeps its own transparency; only grazing views turn more opaque.
                    alpha = clamp(mix(alpha, 1.0, smoothstep(0.1, 0.6, fresnel) * 0.6) + glint * 0.5, 0.0, 1.0);
                } else if (tint.a >= 0.999) {
                    // Lava glows with 「泛光」 on.
                    // Only the hottest texels (by luminance) go past white and feed the glow, so lava stays orange.
                    color *= 1.0 + sb_glow * 1.5 * smoothstep(0.7, 0.95, dot(texel.rgb, vec3(0.2126, 0.7152, 0.0722)));
                }
                ALBEDO = color;
                ALPHA = alpha;
            }
            """ };
        var material = new ShaderMaterial { Shader = _fluidShader };
        material.SetShaderParameter("tex", image.Texture);
        material.SetShaderParameter("frames", (float)image.Frames);
        material.SetShaderParameter("frame_time", image.FrameTime);
        material.SetShaderParameter("tint", color.A < 1f ? new Color(.42f, .66f, 1f, color.A) : Colors.White);
        return material;
    }

    private static StandardMaterial3D Material(Color color) => new()
    {
        AlbedoColor = color, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        Transparency = color.A < 1 ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled
    };

    private static Vector3 Facing(Voxel? block) =>
        block?.Properties?.GetValueOrDefault("facing") switch
        {
            "east" => Vector3.Right, "west" => Vector3.Left, "north" => Vector3.Forward, _ => Vector3.Back
        };
}
