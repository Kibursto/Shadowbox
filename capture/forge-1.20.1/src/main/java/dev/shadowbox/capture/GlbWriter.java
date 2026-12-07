package dev.shadowbox.capture;

import com.google.gson.*;
import com.mojang.blaze3d.platform.NativeImage;
import com.mojang.blaze3d.systems.RenderSystem;
import net.minecraft.client.Minecraft;
import net.minecraft.resources.ResourceLocation;
import net.minecraftforge.fml.ModList;
import org.lwjgl.opengl.GL11;
import java.io.*;
import java.nio.*;
import java.nio.file.*;
import java.lang.reflect.*;
import java.util.*;
import java.util.zip.*;

/** Self-contained glTF 2.0. Textures are snapshots of the actual loaded GPU textures. */
final class GlbWriter {
    final ByteArrayOutputStream binary=new ByteArrayOutputStream();
    final JsonArray views=new JsonArray(),accessors=new JsonArray(),materials=new JsonArray(),images=new JsonArray(),textures=new JsonArray(),meshes=new JsonArray(),nodes=new JsonArray();
    final List<Integer> frameRoots=new ArrayList<>();
    final Map<ResourceLocation,Integer> textureIndices=new HashMap<>();
    final Map<String,Integer> textureHashes=new HashMap<>();
    final Map<String,Long> contributions=new TreeMap<>();
    final Set<String> warnings;
    GlbWriter(Set<String> warnings){this.warnings=warnings;}
    static JsonObject object(Object... pairs){var o=new JsonObject();for(int i=0;i<pairs.length;i+=2){Object v=pairs[i+1];o.add((String)pairs[i],new Gson().toJsonTree(v));}return o;}
    int view(byte[] data){while(binary.size()%4!=0)binary.write(0);int start=binary.size();binary.writeBytes(data);views.add(object("buffer",0,"byteOffset",start,"byteLength",data.length));return views.size()-1;}
    int floats(List<float[]> vertices,int start,int width,boolean bounds){var b=ByteBuffer.allocate(vertices.size()*width*4).order(ByteOrder.LITTLE_ENDIAN);float[] min=new float[width],max=new float[width];Arrays.fill(min,Float.POSITIVE_INFINITY);Arrays.fill(max,Float.NEGATIVE_INFINITY);for(var v:vertices)for(int i=0;i<width;i++){float f=v[start+i];if(!Float.isFinite(f))throw new IllegalArgumentException("Renderer emitted non-finite vertex");b.putFloat(f);min[i]=Math.min(min[i],f);max[i]=Math.max(max[i],f);}var a=object("bufferView",view(b.array()),"componentType",5126,"count",vertices.size(),"type","VEC"+width);if(bounds){a.add("min",new Gson().toJsonTree(min));a.add("max",new Gson().toJsonTree(max));}accessors.add(a);return accessors.size()-1;}
    int indices(int[] values){var b=ByteBuffer.allocate(values.length*4).order(ByteOrder.LITTLE_ENDIAN);for(int i:values)b.putInt(i);accessors.add(object("bufferView",view(b.array()),"componentType",5125,"count",values.length,"type","SCALAR"));return accessors.size()-1;}
    // Type-based reflection works with production obfuscation; unknown/custom states are reported.
    static ResourceLocation texture(Object value,int depth,Set<Object> seen) throws IllegalAccessException {
        if(value instanceof ResourceLocation r)return r;
        if(value instanceof Optional<?> o)return o.isPresent()?texture(o.get(),depth,seen):null;
        if(value==null||depth==0||!seen.add(value)||!value.getClass().getName().startsWith("net.minecraft.client.renderer."))return null;
        for(Class<?> c=value.getClass();c!=null&&c!=Object.class;c=c.getSuperclass())for(Field f:c.getDeclaredFields()){
            if(Modifier.isStatic(f.getModifiers())||f.getType().isPrimitive())continue;
            f.setAccessible(true);var r=texture(f.get(value),depth-1,seen);if(r!=null)return r;
        }
        return null;
    }
    int textureIndex(ResourceLocation id) throws Exception {
        if(textureIndices.containsKey(id))return textureIndices.get(id);
        int previous=GL11.glGetInteger(GL11.GL_TEXTURE_BINDING_2D);
        try {
            var texture=Minecraft.getInstance().getTextureManager().getTexture(id);RenderSystem.bindTexture(texture.getId());
            int w=GL11.glGetTexLevelParameteri(GL11.GL_TEXTURE_2D,0,GL11.GL_TEXTURE_WIDTH),h=GL11.glGetTexLevelParameteri(GL11.GL_TEXTURE_2D,0,GL11.GL_TEXTURE_HEIGHT);
            if(w<=0||h<=0)throw new IOException("Texture unavailable: "+id);
            try(var image=new NativeImage(w,h,false)) {
                image.downloadTexture(0,false);byte[] png=image.asByteArray();
                String hash=HexFormat.of().formatHex(java.security.MessageDigest.getInstance("SHA-256").digest(png));
                if(textureHashes.containsKey(hash)){int existing=textureHashes.get(hash);textureIndices.put(id,existing);return existing;}
                images.add(object("bufferView",view(png),"mimeType","image/png"));textureHashes.put(hash,textures.size());
            }
        }finally{RenderSystem.bindTexture(previous);}
        textures.add(object("source",images.size()-1,"sampler",0));int index=textures.size()-1;textureIndices.put(id,index);return index;
    }
    void appendFrame(SceneBuffer source) throws Exception {
        textureIndices.clear();var primitives=new JsonArray();
        source.contributions.forEach((k,v)->contributions.merge(k,v,Long::sum));
        for(var sink:source.batches.values()) {
            int[] ix=sink.indices();if(ix.length==0)continue;
            var pbr=object("metallicFactor",0,"roughnessFactor",1);
            try{var id=texture(sink.type,4,Collections.newSetFromMap(new IdentityHashMap<>()));if(id!=null)pbr.add("baseColorTexture",object("index",textureIndex(id)));else warnings.add("Texture state not captured: "+sink.type);}
            catch(Exception e){warnings.add("Texture capture failed: "+e.getMessage());}
            String type=sink.type.toString();String alpha=type.contains("translucent")||type.contains("entity_translucent")?"BLEND":"MASK";
            materials.add(object("name",type,"pbrMetallicRoughness",pbr,"alphaMode",alpha,"alphaCutoff",0.1,"doubleSided",true));
            var attrs=object("POSITION",floats(sink.vertices,0,3,true),"COLOR_0",floats(sink.vertices,3,4,false),"TEXCOORD_0",floats(sink.vertices,7,2,false));
            primitives.add(object("attributes",attrs,"indices",indices(ix),"material",materials.size()-1,"mode",4));
        }
        if(primitives.isEmpty())throw new IOException("No capturable geometry in selected loaded area.");
        int frame=frameRoots.size(),parent=nodes.size();var children=new ArrayList<Integer>();
        var frameNode=object("name","Frame_"+frame,"scale",frame==0?new float[]{1,1,1}:new float[]{0.000001f,0.000001f,0.000001f});nodes.add(frameNode);frameRoots.add(parent);
        for(int start=0;start<primitives.size();start+=240){
            var partition=new JsonArray();for(int i=start;i<Math.min(start+240,primitives.size());i++)partition.add(primitives.get(i));
            int mesh=meshes.size();meshes.add(object("primitives",partition));children.add(nodes.size());nodes.add(object("mesh",mesh));
        }
        frameNode.add("children",new Gson().toJsonTree(children));
    }
    byte[] build(float interval) throws Exception {
        var animationSamplers=new JsonArray();var channels=new JsonArray();
        if(frameRoots.size()>1){
            int n=frameRoots.size();var times=ByteBuffer.allocate((n+1)*4).order(ByteOrder.LITTLE_ENDIAN);for(int i=0;i<=n;i++)times.putFloat(i*interval);
            int timeAccessor=accessors.size();accessors.add(object("bufferView",view(times.array()),"componentType",5126,"count",n+1,"type","SCALAR","min",List.of(0),"max",List.of(n*interval)));
            for(int frame=0;frame<n;frame++){
                var scales=new ArrayList<float[]>();for(int i=0;i<=n;i++){float scale=i%n==frame?1:0.000001f;scales.add(new float[]{scale,scale,scale});}
                int values=floats(scales,0,3,false);animationSamplers.add(object("input",timeAccessor,"output",values,"interpolation","STEP"));channels.add(object("sampler",frame,"target",object("node",frameRoots.get(frame),"path","scale")));
            }
        }
        var sceneNodes=frameRoots;
        var root=object("asset",object("version","2.0","generator","Shadowbox Capture 0.1.0 prototype"),"scene",0,"scenes",List.of(object("nodes",sceneNodes)),"nodes",nodes,"meshes",meshes,"buffers",List.of(object("byteLength",binary.size())),"bufferViews",views,"accessors",accessors,"materials",materials);
        if(frameRoots.size()>1)root.add("animations",new Gson().toJsonTree(List.of(object("name","Captured_motion","samplers",animationSamplers,"channels",channels))));
        if(!images.isEmpty()){root.add("images",images);root.add("textures",textures);root.add("samplers",new Gson().toJsonTree(List.of(object("magFilter",9728,"minFilter",9728,"wrapS",10497,"wrapT",10497))));}
        byte[] json=new Gson().toJson(root).getBytes(java.nio.charset.StandardCharsets.UTF_8);int jl=(json.length+3)&~3,bl=(binary.size()+3)&~3;
        var output=ByteBuffer.allocate(12+8+jl+8+bl).order(ByteOrder.LITTLE_ENDIAN);output.putInt(0x46546c67).putInt(2).putInt(output.capacity()).putInt(jl).putInt(0x4e4f534a).put(json);while(output.position()<20+jl)output.put((byte)32);output.putInt(bl).putInt(0x004e4942).put(binary.toByteArray());return output.array();
    }
    static void write(Path path,GlbWriter writer,String dimension,int[][] corners,int lo,int hi,Set<String> warnings,float interval)throws Exception {
        byte[] glb=writer.build(interval);
        var mods=new TreeMap<String,String>();ModList.get().getMods().forEach(m->mods.put(m.getModId(),m.getVersion().toString()));
        var points=new ArrayList<JsonObject>();for(var p:corners)points.add(object("x",p[0],"z",p[1]));
        String dim=switch(dimension){case "minecraft:the_nether"->"nether";case "minecraft:the_end"->"end";default->"overworld";};
        var manifest=object("schemaVersion",1,"source",object("minecraftVersion","1.20.1","loader","Forge","mods",mods),"selection",object("dimension",dim,"corners",points,"fullHeight",false,"minY",lo,"maxY",hi),"scene","scene.glb","frameCount",writer.frameRoots.size(),"frameIntervalSeconds",interval,"vertexContributions",writer.contributions,"coverage",object("complete",false,"warnings",warnings));
        Path temporary=Files.createTempFile(path.getParent(),"capture-",".tmp");
        try{try(var zip=new ZipOutputStream(Files.newOutputStream(temporary))){zip.putNextEntry(new ZipEntry("manifest.json"));zip.write(new GsonBuilder().setPrettyPrinting().create().toJson(manifest).getBytes(java.nio.charset.StandardCharsets.UTF_8));zip.closeEntry();zip.putNextEntry(new ZipEntry("scene.glb"));zip.write(glb);zip.closeEntry();}Files.move(temporary,path);}finally{Files.deleteIfExists(temporary);}
    }
}
