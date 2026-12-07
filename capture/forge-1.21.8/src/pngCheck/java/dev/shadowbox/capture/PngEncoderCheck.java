package dev.shadowbox.capture;
import java.io.*;
import java.nio.*;
import javax.imageio.ImageIO;

public final class PngEncoderCheck {
    public static void main(String[] args)throws Exception {
        GeometrySanitizerCheck.run();
        int w=127,h=65;byte[] rgba=new byte[w*h*4];new java.util.Random(42).nextBytes(rgba);
        byte[] png=PngEncoder.encode(ByteBuffer.wrap(rgba),w,h);
        var image=ImageIO.read(new ByteArrayInputStream(png));
        if(image.getWidth()!=w||image.getHeight()!=h)throw new AssertionError("PNG size changed");
        for(int y=0;y<h;y++)for(int x=0;x<w;x++) {
            int i=(y*w+x)*4,expected=(rgba[i+3]&255)<<24|(rgba[i]&255)<<16|(rgba[i+1]&255)<<8|(rgba[i+2]&255);
            if(image.getRGB(x,y)!=expected)throw new AssertionError("RGBA or row orientation changed at "+x+","+y);
        }
        try{PngEncoder.encode(ByteBuffer.wrap(rgba),1,1);throw new AssertionError("Invalid dimensions accepted");}catch(IllegalArgumentException expected){}
        System.out.println("PASS: PNG decoded by ImageIO; all colors, transparency, dimensions and row orientation preserved");
    }
}
