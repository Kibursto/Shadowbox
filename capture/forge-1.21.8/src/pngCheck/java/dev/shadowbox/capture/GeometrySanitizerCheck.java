package dev.shadowbox.capture;
import java.util.*;
final class GeometrySanitizerCheck {
    static float[] vertex(float x){return new float[]{x,2,3,1,1,1,1,.25f,.75f,0,1,0};}
    static void run() {
        var vertices=new ArrayList<float[]>();for(int i=0;i<12;i++)vertices.add(vertex(i));
        vertices.get(5)[0]=Float.NaN;var last=vertices.get(11);
        var result=GeometrySanitizer.sanitize(vertices,0,4);
        if(result.invalidPrimitives()!=1||vertices.size()!=8||vertices.get(4)[0]!=8||vertices.get(7)!=last)throw new AssertionError("Quad removal corrupted adjacent geometry");
        // A failed renderer leaves two vertices; these must not join the next renderer's quad.
        vertices.add(vertex(20));vertices.add(vertex(21));result=GeometrySanitizer.sanitize(vertices,8,4);
        if(result.trailingVertices()!=2||vertices.size()!=8)throw new AssertionError("Partial source crossed a primitive boundary");
        for(int i=0;i<4;i++)vertices.add(vertex(30+i));GeometrySanitizer.sanitize(vertices,8,4);
        if(vertices.size()!=12||vertices.get(8)[0]!=30)throw new AssertionError("Next renderer lost geometry");
        for(int component:new int[]{0,1,2,3,6,7,8}) {
            var tri=new ArrayList<float[]>();for(int i=0;i<6;i++)tri.add(vertex(i));tri.get(1)[component]=Float.POSITIVE_INFINITY;
            if(GeometrySanitizer.sanitize(tri,0,3).invalidPrimitives()!=1||tri.size()!=3||tri.get(0)[0]!=3)throw new AssertionError("Non-finite exported attribute survived");
        }
        var normalOnly=new ArrayList<float[]>();for(int i=0;i<4;i++){var v=vertex(i);v[9]=Float.NaN;normalOnly.add(v);}
        if(GeometrySanitizer.sanitize(normalOnly,0,4).invalidPrimitives()!=0||normalOnly.size()!=4)throw new AssertionError("Unused normals discarded valid exported geometry");
        var allBad=new ArrayList<float[]>();for(int i=0;i<4;i++)allBad.add(vertex(Float.NEGATIVE_INFINITY));GeometrySanitizer.sanitize(allBad,0,4);
        if(!allBad.isEmpty())throw new AssertionError("All-invalid primitive survived");
        for(var v:vertices)for(int i=0;i<9;i++)if(!Float.isFinite(v[i]))throw new AssertionError("Export would still fail");
        System.out.println("PASS: NaN/Infinity primitive isolation, UV/color validation, source boundaries, preserved valid neighbors");
    }
}
