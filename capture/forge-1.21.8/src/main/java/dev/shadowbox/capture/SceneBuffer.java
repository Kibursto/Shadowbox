package dev.shadowbox.capture;

import com.mojang.blaze3d.vertex.VertexConsumer;
import com.mojang.blaze3d.vertex.VertexFormat;
import net.minecraft.client.renderer.MultiBufferSource;
import net.minecraft.client.renderer.RenderType;
import java.util.*;

/** Records vertices emitted by normal Minecraft renderers, before GPU upload. */
final class SceneBuffer implements MultiBufferSource {
    final Map<RenderType, Sink> batches = new LinkedHashMap<>();
    final Set<String> warnings;
    long vertexCount;
    final Map<String,Long> contributions=new TreeMap<>();
    void contribution(String key,long before){finishSource(key);contributions.merge(key,vertexCount-before,Long::sum);}
    void finishSource(String source) {
        for(var sink:batches.values()) {
            int arity=sink.type.mode()==VertexFormat.Mode.QUADS?4:sink.type.mode()==VertexFormat.Mode.TRIANGLES?3:0;
            if(arity==0)continue;
            var result=GeometrySanitizer.sanitize(sink.vertices,sink.checkedVertices,arity);
            sink.checkedVertices=sink.vertices.size();
            if(result.invalidPrimitives()>0)warnings.add("Skipped "+result.invalidPrimitives()+" invalid primitives (NaN/Infinity) from "+source+" ["+sink.type.mode()+"]. Other geometry was preserved.");
            if(result.trailingVertices()>0)warnings.add("Skipped "+result.trailingVertices()+" incomplete vertices from "+source+" ["+sink.type.mode()+"].");
        }
    }
    SceneBuffer(Set<String> warnings) { this.warnings=warnings; }
    public VertexConsumer getBuffer(RenderType type) { return batches.computeIfAbsent(type, Sink::new); }
    final class Sink implements VertexConsumer {
        final RenderType type;
        int checkedVertices;
        final List<float[]> vertices=new ArrayList<>();
        float[] vertex=new float[]{0,0,0,1,1,1,1,0,0,0,1,0};
        boolean defaultColor;
        float[] tint={1,1,1,1};
        Sink(RenderType type) {this.type=type;}
        public VertexConsumer addVertex(float x,float y,float z) {if((vertexCount&4095)==0)CaptureMemory.require(4L*1024*1024);vertex=new float[]{x,y,z,1,1,1,1,0,0,0,1,0};vertices.add(vertex);vertexCount++;return this;}
        public VertexConsumer setColor(int r,int g,int b,int a) {vertex[3]=r/255f;vertex[4]=g/255f;vertex[5]=b/255f;vertex[6]=a/255f;return this;}
        public VertexConsumer setUv(float u,float v) {vertex[7]=u;vertex[8]=v;return this;}
        public VertexConsumer setUv1(int u,int v) {return this;}
        public VertexConsumer setUv2(int u,int v) {return this;}
        public VertexConsumer setNormal(float x,float y,float z) {vertex[9]=x;vertex[10]=y;vertex[11]=z;return this;}
        
        public void defaultColor(int r,int g,int b,int a) {defaultColor=true;tint=new float[]{r/255f,g/255f,b/255f,a/255f};System.arraycopy(tint,0,vertex,3,4);}
        public void unsetDefaultColor() {defaultColor=false;}
        int[] indices() {
            int n=vertices.size();
            if(type.mode()==VertexFormat.Mode.QUADS) {
                int count=Math.multiplyExact(n/4,6);CaptureMemory.require((long)count*4);
                int[] result=new int[count];int k=0;
                for(int i=0;i+3<n;i+=4){result[k++]=i;result[k++]=i+1;result[k++]=i+2;result[k++]=i;result[k++]=i+2;result[k++]=i+3;}
                return result;
            }
            if(type.mode()==VertexFormat.Mode.TRIANGLES){int count=n-n%3;CaptureMemory.require((long)count*4);int[] result=new int[count];for(int i=0;i<count;i++)result[i]=i;return result;}
            warnings.add("Unsupported primitive: "+type.mode());return new int[0];
        }
    }
}
