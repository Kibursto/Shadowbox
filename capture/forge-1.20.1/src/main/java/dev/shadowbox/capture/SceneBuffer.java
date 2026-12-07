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
    void contribution(String key,long before){contributions.merge(key,vertexCount-before,Long::sum);}
    SceneBuffer(Set<String> warnings) { this.warnings=warnings; }
    public VertexConsumer getBuffer(RenderType type) { return batches.computeIfAbsent(type, Sink::new); }
    final class Sink implements VertexConsumer {
        final RenderType type;
        final List<float[]> vertices=new ArrayList<>();
        float[] vertex=new float[]{0,0,0,1,1,1,1,0,0,0,1,0};
        boolean defaultColor;
        float[] tint={1,1,1,1};
        Sink(RenderType type) {this.type=type;}
        public VertexConsumer vertex(double x,double y,double z) {vertex[0]=(float)x;vertex[1]=(float)y;vertex[2]=(float)z;return this;}
        public VertexConsumer color(int r,int g,int b,int a) {vertex[3]=r/255f;vertex[4]=g/255f;vertex[5]=b/255f;vertex[6]=a/255f;return this;}
        public VertexConsumer uv(float u,float v) {vertex[7]=u;vertex[8]=v;return this;}
        public VertexConsumer overlayCoords(int u,int v) {return this;}
        public VertexConsumer uv2(int u,int v) {return this;}
        public VertexConsumer normal(float x,float y,float z) {vertex[9]=x;vertex[10]=y;vertex[11]=z;return this;}
        public void endVertex() { vertices.add(vertex.clone()); vertexCount++; if(defaultColor)System.arraycopy(tint,0,vertex,3,4); }
        public void defaultColor(int r,int g,int b,int a) {defaultColor=true;tint=new float[]{r/255f,g/255f,b/255f,a/255f};System.arraycopy(tint,0,vertex,3,4);}
        public void unsetDefaultColor() {defaultColor=false;}
        int[] indices() {
            int n=vertices.size(); var result=new ArrayList<Integer>();
            if(type.mode()==VertexFormat.Mode.QUADS) {for(int i=0;i+3<n;i+=4)for(int j:new int[]{0,1,2,0,2,3})result.add(i+j);if(n%4!=0)warnings.add("Incomplete quad: "+type);}
            else if(type.mode()==VertexFormat.Mode.TRIANGLES) {for(int i=0;i<n-n%3;i++)result.add(i);}
            else {warnings.add("Unsupported primitive: "+type.mode());}
            return result.stream().mapToInt(Integer::intValue).toArray();
        }
    }
}
