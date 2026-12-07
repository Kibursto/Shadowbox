package dev.shadowbox.capture;

/** Leave headroom for the game; fail the capture before a large transient allocation. */
final class CaptureMemory {
    static final class Limit extends RuntimeException {
        Limit(){super("Capture stopped: insufficient free Java memory. Reduce selection/height or increase launcher memory.");}
    }
    static void rethrowIfLimit(Throwable error) {
        for(int i=0;error!=null&&i<32;i++,error=error.getCause())if(error instanceof Limit limit)throw limit;
    }
    static void require(long additional) {
        var runtime=Runtime.getRuntime();
        check(additional,runtime.maxMemory(),()->runtime.maxMemory()-runtime.totalMemory()+runtime.freeMemory(),System::gc);
    }
    static void check(long additional,long maximum,java.util.function.LongSupplier available,Runnable reclaim) {
        long reserve=Math.min(128L*1024*1024,maximum/4);
        if(additional<0||additional>maximum-reserve)throw new Limit();
        long needed=additional+reserve;
        if(available.getAsLong()>=needed)return;
        // Unreachable previous-frame arrays may still be counted as used by the JVM.
        // Request collection only under pressure, then check again; never assume it succeeded.
        reclaim.run();
        if(available.getAsLong()<needed)throw new Limit();
    }
}
