package dev.shadowbox.capture;

import java.util.List;

/** Drops whole primitives, never individual vertices, so UVs and triangle grouping stay aligned. */
final class GeometrySanitizer {
    record Result(int invalidPrimitives,int trailingVertices) { }
    static Result sanitize(List<float[]> vertices,int start,int arity) {
        if(start<0||start>vertices.size()||(arity!=3&&arity!=4))throw new IllegalArgumentException("Invalid primitive boundary");
        int end=vertices.size(),complete=start+(end-start)/arity*arity,write=start,invalid=0;
        for(int base=start;base<complete;base+=arity) {
            boolean valid=true;
            for(int i=0;i<arity;i++) {
                var vertex=vertices.get(base+i);
                if(vertex==null||vertex.length<9){valid=false;continue;}
                // Only POSITION, COLOR_0 and TEXCOORD_0 are exported. Unused normals may be undefined.
                for(int component=0;component<9;component++)if(!Float.isFinite(vertex[component]))valid=false;
            }
            if(!valid){invalid++;continue;}
            for(int i=0;i<arity;i++)vertices.set(write++,vertices.get(base+i));
        }
        vertices.subList(write,end).clear();
        return new Result(invalid,end-complete);
    }
}
