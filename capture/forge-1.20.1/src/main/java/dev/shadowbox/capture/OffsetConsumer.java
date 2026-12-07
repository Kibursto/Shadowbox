package dev.shadowbox.capture;
import com.mojang.blaze3d.vertex.VertexConsumer;
import org.joml.Matrix4f;
final class OffsetConsumer implements VertexConsumer {
    final VertexConsumer target;final Matrix4f matrix;
    OffsetConsumer(VertexConsumer target,Matrix4f matrix){this.target=target;this.matrix=matrix;}
    public VertexConsumer vertex(double x,double y,double z){target.vertex(matrix,(float)x,(float)y,(float)z);return this;}
    public VertexConsumer color(int r,int g,int b,int a){target.color(r,g,b,a);return this;}
    public VertexConsumer uv(float u,float v){target.uv(u,v);return this;}
    public VertexConsumer overlayCoords(int u,int v){target.overlayCoords(u,v);return this;}
    public VertexConsumer uv2(int u,int v){target.uv2(u,v);return this;}
    public VertexConsumer normal(float x,float y,float z){target.normal(x,y,z);return this;}
    public void endVertex(){target.endVertex();}
    public void defaultColor(int r,int g,int b,int a){target.defaultColor(r,g,b,a);}
    public void unsetDefaultColor(){target.unsetDefaultColor();}
}
