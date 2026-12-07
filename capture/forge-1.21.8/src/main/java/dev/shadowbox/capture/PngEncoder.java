package dev.shadowbox.capture;

import java.io.*;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.zip.*;

/** Lossless RGBA PNG with local compression settings; does not alter Minecraft's STB globals. */
final class PngEncoder {
    static byte[] encode(ByteBuffer rgba,int width,int height) throws IOException {
        if(width<=0||height<=0||rgba.remaining()!=Math.multiplyExact(Math.multiplyExact(width,height),4))throw new IllegalArgumentException("Invalid RGBA image dimensions");
        var output=new ByteArrayOutputStream();var png=new DataOutputStream(output);
        png.writeLong(0x89504e470d0a1a0aL);
        var header=new ByteArrayOutputStream();var h=new DataOutputStream(header);
        h.writeInt(width);h.writeInt(height);h.writeByte(8);h.writeByte(6);h.writeByte(0);h.writeByte(0);h.writeByte(0);
        chunk(png,"IHDR",header.toByteArray());
        var compressed=new ByteArrayOutputStream();var deflater=new Deflater(Deflater.BEST_SPEED);
        try(var stream=new DeflaterOutputStream(compressed,deflater,32768)) {
            byte[] row=new byte[width*4];
            for(int y=0;y<height;y++){rgba.get(row);stream.write(0);stream.write(row);}
        } finally {deflater.end();}
        chunk(png,"IDAT",compressed.toByteArray());chunk(png,"IEND",new byte[0]);return output.toByteArray();
    }
    private static void chunk(DataOutputStream output,String name,byte[] bytes)throws IOException {
        byte[] type=name.getBytes(StandardCharsets.US_ASCII);var crc=new CRC32();crc.update(type);crc.update(bytes);
        output.writeInt(bytes.length);output.write(type);output.write(bytes);output.writeInt((int)crc.getValue());
    }
}
