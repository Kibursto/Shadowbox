package dev.shadowbox.capture;

import java.io.*;
import java.nio.*;
import java.nio.file.*;
import java.security.*;
import java.util.*;

public final class BinarySpoolCheck {
    public static void main(String[] args) throws Exception {
        Path directory=Files.createTempDirectory("shadowbox-spool-check-");
        System.setProperty("java.io.tmpdir",directory.toString());
        Path glb=directory.resolve("output.glb");
        byte[] chunk=new byte[1024*1024];new Random(123).nextBytes(chunk);
        var expected=MessageDigest.getInstance("SHA-256");
        long payload=128L*chunk.length+1;
        try {
            try(var spool=new BinarySpool()) {
                for(int i=0;i<128;i++){spool.writeBytes(chunk);expected.update(chunk);}
                spool.writeBytes(new byte[]{7,99},1);expected.update((byte)7);
                if(spool.size()!=payload)throw new AssertionError("Incorrect payload length");
                try(var out=new BufferedOutputStream(Files.newOutputStream(glb))){spool.writeGlb(out,"{}".getBytes());}
            }
            try(var in=new DataInputStream(new BufferedInputStream(Files.newInputStream(glb)))) {
                if(Integer.reverseBytes(in.readInt())!=0x46546c67||Integer.reverseBytes(in.readInt())!=2)throw new AssertionError("Invalid GLB header");
                if(Integer.reverseBytes(in.readInt())!=Files.size(glb))throw new AssertionError("Invalid total length");
                if(Integer.reverseBytes(in.readInt())!=4||Integer.reverseBytes(in.readInt())!=0x4e4f534a)throw new AssertionError("Invalid JSON chunk");
                if(!Arrays.equals(in.readNBytes(4),new byte[]{123,125,32,32}))throw new AssertionError("JSON padding");
                if(Integer.reverseBytes(in.readInt())!=payload+3||Integer.reverseBytes(in.readInt())!=0x004e4942)throw new AssertionError("Invalid BIN header");
                var actual=MessageDigest.getInstance("SHA-256");long remaining=payload;
                while(remaining>0){int n=in.read(chunk,0,(int)Math.min(remaining,chunk.length));if(n<0)throw new EOFException();actual.update(chunk,0,n);remaining-=n;}
                if(!Arrays.equals(actual.digest(),expected.digest()))throw new AssertionError("Payload corruption");
                if(in.read()!=0||in.read()!=0||in.read()!=0||in.read()!=-1)throw new AssertionError("BIN padding");
            }
            // Cancellation / exception path must also delete its temporary payload.
            try(var spool=new BinarySpool()){spool.writeBytes(chunk);throw new IOException("injected failure");}
            catch(IOException expectedFailure){}
            try(var entries=Files.list(directory)){if(entries.anyMatch(p->!p.equals(glb)))throw new AssertionError("Temporary payload leaked");}
            try{CaptureMemory.require(Runtime.getRuntime().maxMemory());throw new AssertionError("Memory guard did not stop allocation");}
            catch(CaptureMemory.Limit expectedLimit){}
            try{CaptureMemory.rethrowIfLimit(new RuntimeException(new CaptureMemory.Limit()));throw new AssertionError("Wrapped memory limit was swallowed");}
            catch(CaptureMemory.Limit expectedLimit){}
            var calls=new java.util.concurrent.atomic.AtomicInteger();
            CaptureMemory.check(1,1024,()->1024,()->{throw new AssertionError("Unnecessary collection");});
            CaptureMemory.check(1,1024,()->calls.get()==0?100:1024,()->calls.incrementAndGet());
            if(calls.get()!=1)throw new AssertionError("Did not recheck after collection");
            calls.set(0);
            try{CaptureMemory.check(1,1024,()->100,()->calls.incrementAndGet());throw new AssertionError("Persistent pressure accepted");}
            catch(CaptureMemory.Limit expectedLimit){}
            if(calls.get()!=1)throw new AssertionError("Unbounded collection retries");
            System.out.println("PASS: 128 MiB GLB streamed with 32 MiB heap; SHA256, chunk lengths/padding, failure cleanup and memory guard verified");
        } finally {Files.deleteIfExists(glb);Files.deleteIfExists(directory);}
    }
}
