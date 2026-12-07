package dev.shadowbox.capture;
import com.mojang.blaze3d.vertex.VertexConsumer;
import org.joml.Matrix4f;
final class OffsetConsumer implements VertexConsumer {
    final VertexConsumer target;final Matrix4f matrix;
    OffsetConsumer(VertexConsumer target,Matrix4f matrix){this.target=target;this.matrix=matrix;}
    public VertexConsumer addVertex(float x,float y,float z){target.addVertex(matrix,(float)x,(float)y,(float)z);return this;}
    public VertexConsumer setColor(int r,int g,int b,int a){target.setColor(r,g,b,a);return this;}
    public VertexConsumer setUv(float u,float v){target.setUv(u,v);return this;}
    public VertexConsumer setUv1(int u,int v){target.setUv1(u,v);return this;}
    public VertexConsumer setUv2(int u,int v){target.setUv2(u,v);return this;}
    public VertexConsumer setNormal(float x,float y,float z){target.setNormal(x,y,z);return this;}
}
