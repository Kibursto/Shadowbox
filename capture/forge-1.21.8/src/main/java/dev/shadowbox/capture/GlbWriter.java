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
final class GlbWriter implements AutoCloseable {
    private static final Gson JSON=new Gson();
    final BinarySpool binary;
    final JsonArray views=new JsonArray(),accessors=new JsonArray(),materials=new JsonArray(),images=new JsonArray(),textures=new JsonArray(),meshes=new JsonArray(),nodes=new JsonArray();
    final List<Float> sampleTimes=new ArrayList<>();
    final List<Integer> frameRoots=new ArrayList<>();
    final Map<ResourceLocation,Integer> textureIndices=new HashMap<>();
    final Map<String,Integer> textureHashes=new HashMap<>();
    final Map<String,Long> contributions=new TreeMap<>();
    final Set<String> warnings;
    GlbWriter(Set<String> warnings) throws IOException {this.warnings=warnings;binary=new BinarySpool();}
    public void close() throws IOException {binary.close();}
    static JsonObject object(Object... pairs){var o=new JsonObject();for(int i=0;i<pairs.length;i+=2){Object v=pairs[i+1];o.add((String)pairs[i],JSON.toJsonTree(v));}return o;}
    int view(byte[] data) throws IOException {while(binary.size()%4!=0)binary.write(0);long start=binary.size();binary.writeBytes(data);views.add(object("buffer",0,"byteOffset",start,"byteLength",data.length));return views.size()-1;}
    long alignBinary() throws IOException {while(binary.size()%4!=0)binary.write(0);return binary.size();}
    int finishView(long offset) {views.add(object("buffer",0,"byteOffset",offset,"byteLength",binary.size()-offset));return views.size()-1;}
    void flush(ByteBuffer buffer) throws IOException {binary.writeBytes(buffer.array(),buffer.position());buffer.clear();}
    int floats(List<float[]> vertices,int start,int width,boolean bounds) throws IOException {
        CaptureMemory.require(65536);long offset=alignBinary();
        var buffer=ByteBuffer.allocate(65536).order(ByteOrder.LITTLE_ENDIAN);
        float[] min=new float[width],max=new float[width];Arrays.fill(min,Float.POSITIVE_INFINITY);Arrays.fill(max,Float.NEGATIVE_INFINITY);
        for(var vertex:vertices)for(int i=0;i<width;i++){
            float value=vertex[start+i];if(!Float.isFinite(value))throw new IllegalArgumentException("Renderer emitted non-finite vertex");
            if(buffer.remaining()<4)flush(buffer);buffer.putFloat(value);min[i]=Math.min(min[i],value);max[i]=Math.max(max[i],value);
        }
        flush(buffer);var accessor=object("bufferView",finishView(offset),"componentType",5126,"count",vertices.size(),"type","VEC"+width);
        if(bounds){accessor.add("min",JSON.toJsonTree(min));accessor.add("max",JSON.toJsonTree(max));}
        accessors.add(accessor);return accessors.size()-1;
    }
    int indices(int[] values) throws IOException {
        CaptureMemory.require(65536);long offset=alignBinary();var buffer=ByteBuffer.allocate(65536).order(ByteOrder.LITTLE_ENDIAN);
        for(int value:values){if(buffer.remaining()<4)flush(buffer);buffer.putInt(value);}flush(buffer);
        accessors.add(object("bufferView",finishView(offset),"componentType",5125,"count",values.length,"type","SCALAR"));return accessors.size()-1;
    }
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
            var texture=Minecraft.getInstance().getTextureManager().getTexture(id);if(!(texture.getTexture() instanceof com.mojang.blaze3d.opengl.GlTexture gl))throw new IOException("Capture requires the OpenGL renderer");com.mojang.blaze3d.opengl.GlStateManager._bindTexture(gl.glId());
            int w=GL11.glGetTexLevelParameteri(GL11.GL_TEXTURE_2D,0,GL11.GL_TEXTURE_WIDTH),h=GL11.glGetTexLevelParameteri(GL11.GL_TEXTURE_2D,0,GL11.GL_TEXTURE_HEIGHT);
            if(w<=0||h<=0)throw new IOException("Texture unavailable: "+id);
            CaptureMemory.require((long)w*h*12);
            var image=new NativeImage(w,h,false);
            try {
                int pack=GL11.glGetInteger(org.lwjgl.opengl.GL21.GL_PIXEL_PACK_BUFFER_BINDING);
                int alignment=GL11.glGetInteger(GL11.GL_PACK_ALIGNMENT),row=GL11.glGetInteger(GL11.GL_PACK_ROW_LENGTH),skipRows=GL11.glGetInteger(GL11.GL_PACK_SKIP_ROWS),skipPixels=GL11.glGetInteger(GL11.GL_PACK_SKIP_PIXELS);
                try{org.lwjgl.opengl.GL15.glBindBuffer(org.lwjgl.opengl.GL21.GL_PIXEL_PACK_BUFFER,0);GL11.glPixelStorei(GL11.GL_PACK_ALIGNMENT,1);GL11.glPixelStorei(GL11.GL_PACK_ROW_LENGTH,0);GL11.glPixelStorei(GL11.GL_PACK_SKIP_ROWS,0);GL11.glPixelStorei(GL11.GL_PACK_SKIP_PIXELS,0);GL11.glGetTexImage(GL11.GL_TEXTURE_2D,0,GL11.GL_RGBA,GL11.GL_UNSIGNED_BYTE,image.getPointer());}
                finally{org.lwjgl.opengl.GL15.glBindBuffer(org.lwjgl.opengl.GL21.GL_PIXEL_PACK_BUFFER,pack);GL11.glPixelStorei(GL11.GL_PACK_ALIGNMENT,alignment);GL11.glPixelStorei(GL11.GL_PACK_ROW_LENGTH,row);GL11.glPixelStorei(GL11.GL_PACK_SKIP_ROWS,skipRows);GL11.glPixelStorei(GL11.GL_PACK_SKIP_PIXELS,skipPixels);}
                var digest=java.security.MessageDigest.getInstance("SHA-256");digest.update(org.lwjgl.system.MemoryUtil.memByteBuffer(image.getPointer(),w*h*4));
                String hash=id.getPath().equals("textures/misc/shadow.png")+":"+w+"x"+h+":"+HexFormat.of().formatHex(digest.digest());
                if(textureHashes.containsKey(hash)){int existing=textureHashes.get(hash);textureIndices.put(id,existing);return existing;}
                byte[] png=PngEncoder.encode(org.lwjgl.system.MemoryUtil.memByteBuffer(image.getPointer(),Math.multiplyExact(Math.multiplyExact(w,h),4)),w,h);
                int imageView=view(png);
                images.add(object("mimeType","image/png","bufferView",imageView));textureHashes.put(hash,textures.size());
            }finally{image.close();}
        }finally{com.mojang.blaze3d.opengl.GlStateManager._bindTexture(previous);}
        textures.add(object("source",images.size()-1,"sampler",id.getPath().equals("textures/misc/shadow.png")?1:0));int index=textures.size()-1;textureIndices.put(id,index);return index;
    }
    void appendFrame(SceneBuffer source) throws Exception {
        source.finishSource("end of frame");
        textureIndices.clear();var primitives=new JsonArray();
        source.contributions.forEach((k,v)->contributions.merge(k,v,Long::sum));
        for(var sink:source.batches.values()) {
            int[] ix=sink.indices();if(ix.length==0)continue;
            var pbr=object("metallicFactor",0,"roughnessFactor",1);
            try{var id=texture(sink.type,4,Collections.newSetFromMap(new IdentityHashMap<>()));if(id!=null)pbr.add("baseColorTexture",object("index",textureIndex(id)));else warnings.add("Texture state not captured: "+sink.type);}
            catch(CaptureMemory.Limit e){throw e;}
            catch(Exception e){warnings.add("Texture capture failed: "+e.getMessage());}
            String type=sink.type.toString();String alpha=type.contains("translucent")||type.contains("entity_translucent")||type.contains("entity_shadow")?"BLEND":"MASK";
            materials.add(object("name",type,"pbrMetallicRoughness",pbr,"alphaMode",alpha,"alphaCutoff",0.1,"doubleSided",true));
            var attrs=object("POSITION",floats(sink.vertices,0,3,true),"COLOR_0",floats(sink.vertices,3,4,false),"TEXCOORD_0",floats(sink.vertices,7,2,false));
            primitives.add(object("attributes",attrs,"indices",indices(ix),"material",materials.size()-1,"mode",4));
            sink.vertices.clear();
        }
        if(primitives.isEmpty())throw new IOException("No capturable geometry in selected loaded area.");
        int frame=frameRoots.size(),parent=nodes.size();var children=new ArrayList<Integer>();
        var frameNode=object("name","Frame_"+frame,"scale",frame==0?new float[]{1,1,1}:new float[]{0.000001f,0.000001f,0.000001f});nodes.add(frameNode);frameRoots.add(parent);
        for(int start=0;start<primitives.size();start+=240){
            var partition=new JsonArray();for(int i=start;i<Math.min(start+240,primitives.size());i++)partition.add(primitives.get(i));
            int mesh=meshes.size();meshes.add(object("primitives",partition));children.add(nodes.size());nodes.add(object("mesh",mesh));
        }
        frameNode.add("children",JSON.toJsonTree(children));
    }
    byte[] buildJson(float interval) throws Exception {
        var animationSamplers=new JsonArray();var channels=new JsonArray();
        if(frameRoots.size()>1){
            int n=frameRoots.size();var times=ByteBuffer.allocate((n+1)*4).order(ByteOrder.LITTLE_ENDIAN);for(int i=0;i<=n;i++)times.putFloat(i==n?sampleTimes.get(n-1)+interval:sampleTimes.get(i));
            int timeAccessor=accessors.size();accessors.add(object("bufferView",view(times.array()),"componentType",5126,"count",n+1,"type","SCALAR","min",List.of(0),"max",List.of(sampleTimes.get(n-1)+interval)));
            for(int frame=0;frame<n;frame++){
                var scales=new ArrayList<float[]>();for(int i=0;i<=n;i++){float scale=i%n==frame?1:0.000001f;scales.add(new float[]{scale,scale,scale});}
                int values=floats(scales,0,3,false);animationSamplers.add(object("input",timeAccessor,"output",values,"interpolation","STEP"));channels.add(object("sampler",frame,"target",object("node",frameRoots.get(frame),"path","scale")));
            }
        }
        var sceneNodes=frameRoots;
        var root=object("asset",object("version","2.0","generator","Shadowbox Capture 0.2.3 prototype"),"scene",0,"scenes",List.of(object("nodes",sceneNodes)),"nodes",nodes,"meshes",meshes,"buffers",List.of(object("byteLength",binary.size())),"bufferViews",views,"accessors",accessors,"materials",materials);
        if(frameRoots.size()>1)root.add("animations",JSON.toJsonTree(List.of(object("name","Captured_motion","samplers",animationSamplers,"channels",channels))));
        if(!images.isEmpty()){root.add("images",images);root.add("textures",textures);root.add("samplers",JSON.toJsonTree(List.of(object("magFilter",9728,"minFilter",9728,"wrapS",10497,"wrapT",10497),object("magFilter",9729,"minFilter",9729,"wrapS",33071,"wrapT",33071))));}
        return JSON.toJson(root).getBytes(java.nio.charset.StandardCharsets.UTF_8);
    }
    static void write(Path path,GlbWriter writer,String dimension,int[][] corners,int lo,int hi,Set<String> warnings,float interval)throws Exception {
        byte[] json=writer.buildJson(interval);
        var mods=new TreeMap<String,String>();ModList.get().getMods().forEach(m->mods.put(m.getModId(),m.getVersion().toString()));
        var points=new ArrayList<JsonObject>();for(var p:corners)points.add(object("x",p[0],"z",p[1]));
        String dim=switch(dimension){case "minecraft:the_nether"->"nether";case "minecraft:the_end"->"end";default->"overworld";};
        var manifest=object("schemaVersion",1,"source",object("minecraftVersion","1.21.8","loader","Forge","mods",mods),"selection",object("dimension",dim,"corners",points,"fullHeight",false,"minY",lo,"maxY",hi),"scene","scene.glb","frameCount",writer.frameRoots.size(),"frameIntervalSeconds",interval,"sampleTimesSeconds",writer.sampleTimes,"actualSamplesPerSecond",writer.sampleTimes.size()>1?(writer.sampleTimes.size()-1)/writer.sampleTimes.getLast():0,"requestedFps",1f/interval,"vertexContributions",writer.contributions,"coverage",object("complete",false,"warnings",warnings));
        Path temporary=Files.createTempFile(path.getParent(),"capture-",".tmp");
        try{try(var zip=new ZipOutputStream(new BufferedOutputStream(Files.newOutputStream(temporary),1024*1024))){zip.putNextEntry(new ZipEntry("manifest.json"));zip.write(new GsonBuilder().setPrettyPrinting().create().toJson(manifest).getBytes(java.nio.charset.StandardCharsets.UTF_8));zip.closeEntry();zip.putNextEntry(new ZipEntry("scene.glb"));writer.binary.writeGlb(zip,json);zip.closeEntry();}Files.move(temporary,path);}finally{Files.deleteIfExists(temporary);}
    }
}
