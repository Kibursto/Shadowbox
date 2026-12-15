using Godot;
using Shadowbox.Core;
using System.Text.Json.Nodes;
namespace Shadowbox.Viewer;

public sealed record TexturedResult(ArrayMesh Mesh,int Faces,int FallbackBlocks,IReadOnlyList<string> Warnings,IReadOnlyList<ArrayMesh>? AdditionalMeshes=null);
public static class TexturedMeshBuilder
{
    // Split materials across mesh instances instead of imposing a selection limit.
    internal static void AppendSurface(List<ArrayMesh> meshes,Godot.Collections.Array arrays,Material material)
    {
        if(meshes.Count==0 || meshes[^1].GetSurfaceCount()>=240)meshes.Add(new ArrayMesh());
        var mesh=meshes[^1];mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        mesh.SurfaceSetMaterial(mesh.GetSurfaceCount()-1,material);
    }
    /// <summary>The fixed variants of each block shader (see <see cref="LightingShader.SetVariant"/>).</summary>
    internal enum BlockVariant { Plain, Effects, Lit }
    private static readonly Shader?[] BlockShaders=new Shader?[12];
    /// <summary>
    /// One shader per combination of animated/still and blended/opaque, shared by every block texture. A shader of
    /// its own for each texture made the graphics driver compile and keep hundreds of identical programs.
    /// Each of the four comes in three fixed variants: plain (exactly the shader of before), unshaded with wind and
    /// glow, and lit, used only while the sun casts shadows. The lit one writes the colour as EMISSION with ambient
    /// light off, so it gives the same colour, and the sun adds its light in <c>light()</c>. Materials switch with
    /// <see cref="LightingShader.SetVariant"/>; nothing is compiled per material or rebuild.
    /// </summary>
    internal static Shader BlockShader(bool animated,bool blend,BlockVariant variant)
    {
        int index=(animated?1:0)|(blend?2:0)|((int)variant<<2);
        if(BlockShaders[index] is {} shader && GodotObject.IsInstanceValid(shader))return shader;
        LightingShader.Ensure();
        bool lit=variant==BlockVariant.Lit;
        // The light levels ride in the integer part of UV (see LightUV) and are taken out again per vertex; the face
        // axis, wind and glow flags ride in the vertex colour's alpha (see VertexFlags).
        string header="shader_type spatial;\nrender_mode "+(lit?"cull_disabled, ambient_light_disabled, specular_disabled":"unshaded, cull_disabled")+";\n"+
            "uniform sampler2D tex : source_color, "+(animated?"filter_nearest":"filter_nearest_mipmap")+", repeat_disable; uniform float frames=1.0; uniform float frame_time=1.0; uniform float opacity=1.0;";
        if(variant==BlockVariant.Plain)
            return BlockShaders[index]=new Shader { Code=header+LightingShader.Code+"varying vec3 light;\nvoid vertex(){ vec2 level=floor(UV/4.0); UV-=level*4.0+1.0; light=sb_lightmap(level.x/60.0,level.y/60.0); }\nvoid fragment(){ float frame=mod(floor(TIME/frame_time),frames); vec2 uv=vec2(UV.x,(clamp(UV.y,0.00001,0.99999)+frame)/frames); vec4 t=texture(tex,uv); if(t.a<0.1)discard; ALBEDO=t.rgb*COLOR.rgb*light;"+(blend?" ALPHA=t.a*opacity;":"")+" }" };
        return BlockShaders[index]=new Shader { Code=header+
            LightingShader.Code+(lit?"""
            varying vec3 sb_base;
            varying vec3 sb_extra;
            varying float sb_slanted;
            varying flat float sb_emissive;
            void vertex() {
                vec2 level = floor(UV / 4.0);
                UV -= level * 4.0 + 1.0;
                float code = floor((1.0 - COLOR.a) * 255.0 + 0.5);
                float axis = mod(code, 8.0);
                float wave = mod(floor(code / 8.0), 16.0);
                sb_emissive = step(127.5, code);
                sb_slanted = axis < 0.5 ? 1.0 : 0.0;
                NORMAL = sb_axis(axis);
                if (wave > 0.5) VERTEX += sb_wave_offset(wave, (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz, TIME);
                vec3 base, extra;
                sb_sun_split(level.x / 60.0, level.y / 60.0, base, extra);
                sb_base = base;
                sb_extra = extra;
                // Water casts no shadow (the sea floor stays sunlit): the sun's shadow pass is the only orthographic
                // projection here (the preview cameras are perspective), so water faces collapse to nothing in it.
                if (opacity < 0.99 && PROJECTION_MATRIX[3][3] > 0.5) VERTEX = vec3(0.0);
            }
            void fragment() {
                float frame = mod(floor(TIME / frame_time), frames);
                vec2 uv = vec2(UV.x, (clamp(UV.y, 0.00001, 0.99999) + frame) / frames);
                vec4 t = texture(tex, uv);
                if (t.a < 0.1) discard;
                vec3 c = t.rgb * COLOR.rgb;
                float glow = sb_emissive * sb_glow * 1.5 * smoothstep(0.7, 0.95, dot(t.rgb, vec3(0.2126, 0.7152, 0.0722)));
                EMISSION = c * sb_base * (1.0 + glow);
                ALBEDO = c;
                // The face as seen (no normals in the vertex buffer): from screen-space derivatives, toward the camera.
                vec3 n = normalize(cross(dFdx(VERTEX), dFdy(VERTEX)));
                NORMAL = dot(n, VERTEX) > 0.0 ? -n : n;
            """:"""
            varying vec3 sb_base;
            varying flat float sb_emissive;
            void vertex() {
                vec2 level = floor(UV / 4.0);
                UV -= level * 4.0 + 1.0;
                sb_base = sb_lightmap(level.x / 60.0, level.y / 60.0);
                // Shadows are off in this variant (the sun split is then the plain lightmap); flags only for wind and glow.
                float code = floor((1.0 - COLOR.a) * 255.0 + 0.5);
                float wave = mod(floor(code / 8.0), 16.0);
                sb_emissive = step(127.5, code);
                if (wave > 0.5) VERTEX += sb_wave_offset(wave, (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz, TIME);
            }
            void fragment() {
                float frame = mod(floor(TIME / frame_time), frames);
                vec2 uv = vec2(UV.x, (clamp(UV.y, 0.00001, 0.99999) + frame) / frames);
                vec4 t = texture(tex, uv);
                if (t.a < 0.1) discard;
                ALBEDO = t.rgb * COLOR.rgb * sb_base;
                // Only the hottest texels (by luminance) go past white and feed the glow; the rest keeps its colour.
                ALBEDO *= 1.0 + sb_emissive * sb_glow * 1.5 * smoothstep(0.7, 0.95, dot(t.rgb, vec3(0.2126, 0.7152, 0.0722)));
            """)+(blend?"    ALPHA = t.a * opacity;\n":"")+"""
            }
            """+(lit?"""
            void light() {
                float facing = sb_slanted > 0.5 ? 1.0 : clamp(dot(NORMAL, LIGHT) * 3.0, 0.0, 1.0);
                DIFFUSE_LIGHT += sb_sun_light(ALBEDO, sb_base, sb_extra, ATTENUATION * facing);
            }
            """:"") };
    }

    /// <summary>
    /// Texture coordinates carrying the light: u + 1 + 4 × (sky × 4) and v + 1 + 4 × (block × 4). Model UVs stay within
    /// 0–1 and smoothed levels are quarter steps, so the block shader recovers both exactly per vertex. This costs no
    /// vertex memory (a separate channel would add 4–8 bytes per vertex, 20–40 MB on a large selection; and the
    /// Compatibility renderer did not pass CUSTOM0 data through in testing).
    /// </summary>
    internal static Vector2 LightUV(Vector2 uv,float sky,float block)=>
        new(uv.X+1+4*Mathf.Round(Mathf.Clamp(sky,0,15)*4),uv.Y+1+4*Mathf.Round(Mathf.Clamp(block,0,15)*4));
    private sealed record Quad(Vector3[] Points,Vector2[] UV,Vector3 Normal,Vector3I? Cull,string Texture,bool Tint,bool Shade,bool AO,bool Overlay=false);
    private sealed record Shape(List<Quad> Faces,bool Occludes,bool Fallback=false);
    private sealed class Batch
    {
        public List<Vector3> Vertices=new();public List<Vector2> UV=new();public List<Color> Colors=new();public List<int> Indices=new();
    }
    private static readonly Dictionary<string,Vector3I> Directions=new() { ["east"]=new(1,0,0),["west"]=new(-1,0,0),["up"]=new(0,1,0),["down"]=new(0,-1,0),["south"]=new(0,0,1),["north"]=new(0,0,-1) };
    private static Vector3 Vector(JsonNode? node)=>node is JsonArray a?new(a[0]!.GetValue<float>(),a[1]!.GetValue<float>(),a[2]!.GetValue<float>()):Vector3.Zero;
    private static Vector3I Round(Vector3 v)=>new((int)Mathf.Round(v.X),(int)Mathf.Round(v.Y),(int)Mathf.Round(v.Z));
    private static Vector3 Rotate(Vector3 p,int x,int y)=>p.Rotated(Vector3.Right,Mathf.DegToRad(-x)).Rotated(Vector3.Up,Mathf.DegToRad(-y));
    private static string Direction(Vector3 n)=>Directions.OrderByDescending(p=>((Vector3)p.Value).Dot(n)).First().Key;
    private static Vector3[] Face(string direction,Vector3 a,Vector3 b)=>direction switch
    {
        "up"=>[new(a.X,b.Y,b.Z),new(b.X,b.Y,b.Z),new(b.X,b.Y,a.Z),new(a.X,b.Y,a.Z)],
        "down"=>[new(a.X,a.Y,a.Z),new(b.X,a.Y,a.Z),new(b.X,a.Y,b.Z),new(a.X,a.Y,b.Z)],
        "north"=>[new(b.X,a.Y,a.Z),new(a.X,a.Y,a.Z),new(a.X,b.Y,a.Z),new(b.X,b.Y,a.Z)],
        "south"=>[new(a.X,a.Y,b.Z),new(b.X,a.Y,b.Z),new(b.X,b.Y,b.Z),new(a.X,b.Y,b.Z)],
        "west"=>[new(a.X,a.Y,a.Z),new(a.X,a.Y,b.Z),new(a.X,b.Y,b.Z),new(a.X,b.Y,a.Z)],
        _=>[new(b.X,a.Y,b.Z),new(b.X,a.Y,a.Z),new(b.X,b.Y,a.Z),new(b.X,b.Y,b.Z)]
    };
    private static float[] DefaultUV(string direction,Vector3 a,Vector3 b)=>direction switch
    {
        "up"=>[a.X,a.Z,b.X,b.Z], "down"=>[a.X,16-b.Z,b.X,16-a.Z],
        "north"=>[16-b.X,16-b.Y,16-a.X,16-a.Y], "south"=>[a.X,16-b.Y,b.X,16-a.Y],
        "west"=>[a.Z,16-b.Y,b.Z,16-a.Y], _=>[16-b.Z,16-b.Y,16-a.Z,16-a.Y]
    };
    private static Shape Bake(List<ModelInstance> instances,MinecraftAssets assets)
    {
        var quads=new List<Quad>();bool full=false;
        foreach(var instance in instances)
        {
            var model=instance.Model;
            if(model["elements"] is not JsonArray elements)throw new InvalidDataException("此方塊需要特殊實體繪製，未提供 elements。");
            bool ao=model["ambientocclusion"]?.GetValue<bool>()??true;
            int elementNumber=0;
            foreach(var element in elements.OfType<JsonObject>())
            {
                var a=Vector(element["from"]);var b=Vector(element["to"]);var rotation=element["rotation"] as JsonObject;
                var faces=element["faces"] as JsonObject??new(); bool opaqueCube=a==Vector3.Zero && b==Vector3.One*16 && rotation is null && faces.Count==6;
                foreach(var (direction,node) in faces)
                {
                    if(!Directions.ContainsKey(direction)||node is not JsonObject face)continue;
                    var texture=assets.TextureName(model,face["texture"]!.GetValue<string>());var info=assets.Texture(texture);
                    opaqueCube&=!info.HasAlpha;
                    var points=Face(direction,a,b);var normal=(Vector3)Directions[direction];
                    var values=face["uv"] is JsonArray explicitUV?explicitUV.Select(v=>v!.GetValue<float>()).ToArray():DefaultUV(direction,a,b);
                    if(values.Length!=4)throw new InvalidDataException("UV 必須有四個數值。");
                    Vector2[] uvs=[new(values[0]/16,values[3]/16),new(values[2]/16,values[3]/16),new(values[2]/16,values[1]/16),new(values[0]/16,values[1]/16)];
                    int turns=(face["rotation"]?.GetValue<int>()??0)/90;
                    uvs=Enumerable.Range(0,4).Select(i=>uvs[(i+turns)%4]).ToArray();
                    if(rotation is not null)
                    {
                        var origin=Vector(rotation["origin"]);var axis=rotation["axis"]!.GetValue<string>() switch {"x"=>Vector3.Right,"y"=>Vector3.Up,_=>Vector3.Back};
                        float angle=Mathf.DegToRad(rotation["angle"]!.GetValue<float>());bool rescale=rotation["rescale"]?.GetValue<bool>()??false;
                        for(int i=0;i<4;i++)
                        {
                            var local=points[i]-origin;
                            if(rescale)local=local*axis.Abs()+(local-local*axis.Abs())/Mathf.Cos(angle);
                            points[i]=origin+local.Rotated(axis,angle);
                        }
                        normal=normal.Rotated(axis,angle);
                    }
                    var unrotatedTangent=(points[1]-points[0]).Normalized();
                    for(int i=0;i<4;i++)points[i]=(Rotate(points[i]-Vector3.One*8,instance.X,instance.Y)+Vector3.One*8)/16;
                    normal=Rotate(normal,instance.X,instance.Y).Normalized();
                    if(instance.UvLock && rotation is null && (instance.X!=0||instance.Y!=0))
                    {
                        // Counter the orientation change around the face normal; preserve custom UV cropping.
                        var canonical=Face(Direction(normal),Vector3.Zero,Vector3.One);
                        var right=(canonical[1]-canonical[0]).Normalized();var up=(canonical[3]-canonical[0]).Normalized();
                        var tangent=Rotate(unrotatedTangent,instance.X,instance.Y);
                        int shift=(int)Mathf.Round(Mathf.Atan2(tangent.Dot(up),tangent.Dot(right))/(Mathf.Pi/2));
                        var old=uvs;uvs=Enumerable.Range(0,4).Select(i=>old[(i-shift+8)%4]).ToArray();
                    }
                    Vector3I? cull=face["cullface"] is JsonValue cf?Round(Rotate(Directions[cf.GetValue<string>()],instance.X,instance.Y)):null;
                    bool overlay=elementNumber>0 && a==Vector3.Zero && b==Vector3.One*16 && face["tintindex"] is not null;
                    quads.Add(new(points,uvs,normal,cull,texture,face["tintindex"] is not null,element["shade"]?.GetValue<bool>()??true,ao,overlay));
                }
                full|=opaqueCube;elementNumber++;
            }
        }
        return new(quads,full);
    }
    private static Shape Cube(string texture,float height=1,bool tint=false)
    {
        var faces=new List<Quad>();foreach(var (direction,normal) in Directions)
            faces.Add(new(Face(direction,Vector3.Zero,new(1,height,1)),[new(0,1),new(1,1),new(1,0),new(0,0)],normal,normal,texture,tint,true,true));
        return new(faces,height==1);
    }
    /// <summary>Per-state test of whether a block's baked model is an opaque full cube that hides its neighbours' faces.</summary>
    internal static Func<Voxel,bool> OcclusionTest(MinecraftAssets assets)
    {
        var baked=new Dictionary<List<ModelInstance>,bool>();
        return voxel=>
        {
            if(voxel.Id is "minecraft:water" or "minecraft:lava" || SavedWorldContents.DrawnByEntityRenderer(voxel.Id))return false;
            try
            {
                var instances=assets.Resolve(voxel);
                if(!baked.TryGetValue(instances,out var full))baked[instances]=full=Bake(instances,assets).Occludes;
                return full;
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
            { return SavedTerrain.LikelyOccludes(voxel); }
        };
    }
    public static TexturedResult Build(VoxelScene scene,string resourcePath,IEnumerable<string>? overlays=null)
    {
        using var assets=new MinecraftAssets(resourcePath,overlays);
        return Build(scene, assets);
    }

    /// <param name="occludes">Occlusion for cells outside <paramref name="scene"/>; defaults to the terrain's.</param>
    /// <param name="materials">Shared material cache, so repeated rebuilds (machine replays) reuse compiled shaders.</param>
    /// <param name="light">Stored light of any cell (sky × 16 + block); defaults to the terrain's, else the blocks' own.</param>
    internal static TexturedResult Build(VoxelScene scene, MinecraftAssets assets, SavedTerrain? terrain = null,
        Func<int,int,int,bool>? occludes = null, Dictionary<string,Material>? materials = null, Func<int,int,int,byte>? light = null)
    {
        if(scene.Blocks.Count==0)throw new InvalidOperationException("選區沒有可顯示的方塊。");
        var shapes=new Dictionary<List<ModelInstance>,Shape>();var missing=new Dictionary<string,Shape>();var fluids=new Dictionary<string,Shape>();
        var occupied=new Dictionary<Vector3I,(Voxel Block,Shape Shape)>();int fallback=0;
        foreach(var voxel in scene.Blocks)
        {
            Shape shape;
            try
            {
                if(voxel.Id is "minecraft:water" or "minecraft:lava")
                {
                    var level=voxel.Properties?.GetValueOrDefault("level")??"0";string key=voxel.Id+level;
                    if(!fluids.TryGetValue(key,out shape!))
                    {
                        int.TryParse(level,out int amount);float height=amount>=8?1:(8-Math.Min(amount,7))/9f;
                        shape=Cube(voxel.Id=="minecraft:water"?"minecraft:block/water_still":"minecraft:block/lava_still",height,voxel.Id=="minecraft:water") with { Occludes=false };
                        fluids[key]=shape;
                    }
                }
                else if(missing.TryGetValue(voxel.Id,out shape!)) { fallback++; }
                else
                {
                    var instances=assets.Resolve(voxel);
                    if(!shapes.TryGetValue(instances,out shape!))shapes[instances]=shape=Bake(instances,assets);
                }
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
            {
                assets.Warnings.Add(voxel.Id+"："+ex.Message);shape=Cube("__missing") with {Fallback=true};missing[voxel.Id]=shape;fallback++;
            }
            occupied[new(voxel.X,voxel.Y,voxel.Z)]=(voxel,shape);
        }
        bool Solid(Vector3I p)=>occupied.TryGetValue(p,out var other)?other.Shape.Occludes:occludes?.Invoke(p.X,p.Y,p.Z)??terrain?.Occludes(p.X,p.Y,p.Z)==true;
        // Light comes from the save (never recomputed). Without a terrain, blocks carry their own cell's light and
        // empty cells count as daylight.
        light??=terrain is not null?terrain.Light:(x,y,z)=>occupied.TryGetValue(new(x,y,z),out var cell)?BlockLighting.Pack(cell.Block.SkyLight,cell.Block.BlockLight):BlockLighting.Daylight;
        byte L(Vector3I p)=>light(p.X,p.Y,p.Z);
        var batches=new Dictionary<string,Batch>();var origin=new Vector3I(scene.Report.Selection.MinX,0,scene.Report.Selection.MinZ);int count=0;
        foreach(var (position,pair) in occupied)
        {
            var (voxel,shape)=pair;bool liquid=voxel.Id is "minecraft:water" or "minecraft:lava";
            int emission=BlockLighting.Emission(voxel.Id,voxel.Properties);byte own=L(position);
            var wave=VertexFlags.Kind(voxel.Id,voxel.Properties);
            foreach(var quad in shape.Faces)
            {
                if(quad.Cull is Vector3I direction)
                {
                    var next = position + direction;
                    if (Solid(next)) continue;
                    if (occupied.TryGetValue(next, out var adjacent) && adjacent.Block.Id == voxel.Id &&
                        (liquid || voxel.Id.Contains("glass"))) continue;
                }
                count++;
                string materialKey=quad.Texture+(voxel.Id=="minecraft:water"?"|water":voxel.Id.Contains("glass")||voxel.Id=="minecraft:ice"?"|blend":"");
                if(!batches.TryGetValue(materialKey,out var batch))batches[materialKey]=batch=new();
                int start=batch.Vertices.Count;
                var tint=quad.Tint?assets.Tint(voxel,quad.Texture):Colors.White;
                float shade=quad.Shade?0.6f+0.4f*Mathf.Max(quad.Normal.Y,0)-0.1f*Mathf.Max(-quad.Normal.Y,0)+0.2f*Mathf.Abs(quad.Normal.Z):1;
                if(voxel.Id is "minecraft:lava" or "minecraft:nether_portal" or "minecraft:glow_lichen")shade=1;
                bool insideFluid=liquid&&occupied.TryGetValue(position+Vector3I.Up,out var above)&&above.Block.Id==voxel.Id;
                // Faces on the block's boundary take the light of the cell they look into (smoothed per corner below);
                // the others take the block's own cell.
                int axis=VertexFlags.Axis(quad.Normal.X,quad.Normal.Y,quad.Normal.Z);
                byte flat;
                if(quad.Cull is Vector3I front)flat=BlockLighting.Flat(L(position+front),own);
                else{var along=position+Round(quad.Normal);flat=BlockLighting.Inner(own,L(along),!Solid(along));}
                for(int i=0;i<4;i++)
                {
                    var point=quad.Points[i];if(insideFluid && point.Y>0)point.Y=1;
                    var normal=quad.Normal;float ao=1;float sky=BlockLighting.Sky(flat),blockLight=BlockLighting.Block(flat);
                    if(quad.AO && quad.Cull is Vector3I n && !liquid)
                    {
                        Vector3I u=n.Y!=0?Vector3I.Right: n.X!=0?Vector3I.Back:Vector3I.Right;
                        Vector3I v=n.Y!=0?Vector3I.Back:Vector3I.Up;
                        int su=((point-Vector3.One*0.5f).Dot(u)>=0)?1:-1,sv=((point-Vector3.One*0.5f).Dot(v)>=0)?1:-1;
                        int a=Solid(position+n+u*su)?1:0,b=Solid(position+n+v*sv)?1:0,c=Solid(position+n+u*su+v*sv)?1:0;
                        ao=1-(a==1&&b==1?3:a+b+c)*0.16f;
                        var smooth=BlockLighting.Corner(flat,L(position+n+u*su),L(position+n+v*sv),L(position+n+u*su+v*sv),a==0,b==0);
                        sky=smooth.Sky;blockLight=smooth.Block;
                    }
                    blockLight=BlockLighting.WithEmission(blockLight,emission);

                    // Small face offset prevents grass overlay z-fighting.
                    batch.Vertices.Add((Vector3)(position-origin)+point+(quad.Overlay?normal*0.0008f:Vector3.Zero));
                    batch.UV.Add(LightUV(quad.UV[i],sky,blockLight));
                    // Alpha: face axis, wind and glow for the 「光影效果」 (1 = none; see VertexFlags).
                    var color=tint*(shade*ao);color.A=VertexFlags.Alpha(VertexFlags.Pack(axis,VertexFlags.Wave(wave,quad.Points[i].Y),emission>0));batch.Colors.Add(color);
                }
                batch.Indices.AddRange([start,start+1,start+2,start,start+2,start+3]);
            }
        }
        var meshes=new List<ArrayMesh>();
        foreach(var (key,batch) in batches)
        {
            var textureId=key.Split('|')[0];TextureInfo texture;
            if(textureId=="__missing")
            {
                var image=Image.CreateEmpty(2,2,false,Image.Format.Rgba8);image.Fill(Colors.Magenta);image.SetPixel(0,0,Colors.Black);image.SetPixel(1,1,Colors.Black);
                texture=new(ImageTexture.CreateFromImage(image),false,1,1,image);
            }
            else texture=assets.Texture(textureId);
            var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
            // No normals: the block shader is unshaded, they would only take room in the vertex buffer.
            arrays[(int)Mesh.ArrayType.Vertex]=batch.Vertices.ToArray();arrays[(int)Mesh.ArrayType.TexUV]=batch.UV.ToArray();arrays[(int)Mesh.ArrayType.Color]=batch.Colors.ToArray();arrays[(int)Mesh.ArrayType.Index]=batch.Indices.ToArray();
            bool blend=key.Contains('|')||texture.HasTranslucency;
            Material? material=null;
            if(materials is null || !materials.TryGetValue(key,out material))
            {
                bool animated=texture.Frames>1;
                var created=new ShaderMaterial();
                LightingShader.Track(created,BlockShader(animated,blend,BlockVariant.Plain),BlockShader(animated,blend,BlockVariant.Effects),BlockShader(animated,blend,BlockVariant.Lit));created.SetShaderParameter("tex",texture.Texture);created.SetShaderParameter("frames",texture.Frames);created.SetShaderParameter("frame_time",texture.FrameTime);created.SetShaderParameter("opacity",key.EndsWith("|water")?0.72f:1f);
                material=created;
                if(materials is not null)materials[key]=created;
            }
            AppendSurface(meshes,arrays,material!);
        }
        if(fluids.Count>0)assets.Warnings.Add("流體支援高度、透明與材質動畫；流向和相鄰液面斜坡仍為簡化模型。");
        if(meshes.Count==0)meshes.Add(new ArrayMesh());
        return new(meshes[0],count,fallback,assets.Warnings.Order().ToArray(),meshes.Skip(1).ToArray());
    }
}
