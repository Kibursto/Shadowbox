package dev.shadowbox.capture;

import java.io.*;
import java.nio.*;
import java.nio.file.*;

/** Disk-backed GLB payload: no growing heap buffer or final whole-scene copy. */
final class BinarySpool implements AutoCloseable {
    private final Path path;
    private final OutputStream output;
    private long size;
    private boolean closed;
    BinarySpool() throws IOException {
        path=Files.createTempFile(Path.of(System.getProperty("java.io.tmpdir")),"shadowbox-binary-", ".tmp");
        try {output=new BufferedOutputStream(Files.newOutputStream(path),64*1024);}
        catch(IOException e){Files.deleteIfExists(path);throw e;}
    }
    long size(){return size;}
    void write(int value) throws IOException {output.write(value);size++;}
    void writeBytes(byte[] bytes,int length) throws IOException {output.write(bytes,0,length);size+=length;}
    void writeBytes(byte[] bytes) throws IOException {output.write(bytes);size+=bytes.length;}
    void writeGlb(OutputStream destination,byte[] json) throws IOException {
        output.flush();
        long jl=(json.length+3L)&~3L,bl=(size+3L)&~3L,total=28+jl+bl;
        // The current desktop importer uses signed 32-bit lengths.
        if(total>Integer.MAX_VALUE)throw new IOException("Capture exceeds the desktop GLB size limit (2 GiB). Use fewer frames or a smaller selection.");
        var header=ByteBuffer.allocate(20).order(ByteOrder.LITTLE_ENDIAN);
        header.putInt(0x46546c67).putInt(2).putInt((int)total).putInt((int)jl).putInt(0x4e4f534a);
        destination.write(header.array());destination.write(json);
        for(long i=json.length;i<jl;i++)destination.write(32);
        var binHeader=ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN).putInt((int)bl).putInt(0x004e4942);
        destination.write(binHeader.array());
        try(var input=Files.newInputStream(path)){input.transferTo(destination);}
        for(long i=size;i<bl;i++)destination.write(0);
    }
    public void close() throws IOException {
        if(closed)return;closed=true;
        try{output.close();}finally{Files.deleteIfExists(path);}
    }
}
