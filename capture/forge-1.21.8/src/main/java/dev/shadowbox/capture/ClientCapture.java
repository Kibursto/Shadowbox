package dev.shadowbox.capture;

import com.mojang.blaze3d.vertex.PoseStack;
import com.mojang.brigadier.arguments.IntegerArgumentType;
import net.minecraft.client.Minecraft;
import net.minecraft.client.renderer.ItemBlockRenderTypes;
import net.minecraft.commands.Commands;
import net.minecraft.core.BlockPos;
import net.minecraft.network.chat.Component;
import net.minecraft.util.RandomSource;
import net.minecraft.world.level.block.RenderShape;
import net.minecraft.world.phys.AABB;
import net.minecraftforge.api.distmarker.Dist;
import net.minecraftforge.client.event.RegisterClientCommandsEvent;
import net.minecraftforge.event.TickEvent;

import net.minecraftforge.eventbus.api.listener.SubscribeEvent;
import net.minecraftforge.fml.common.Mod;
import java.nio.file.*;
import java.util.*;

@Mod.EventBusSubscriber(modid="shadowbox_capture", value=Dist.CLIENT)
public final class ClientCapture {
    static final int[][] corners=new int[4][];
    static Integer minY,maxY;
    static boolean pending;
    static int requestedFrames=1,intervalTicks=2,recordedFrames;
    static long nextCaptureTick,nextCaptureNanos,captureStartNanos;
    static boolean fpsMode;
    static int requestedFps=60;
    static GlbWriter recording;
    static Set<String> recordingWarnings;
    static net.minecraft.client.multiplayer.ClientLevel recordingLevel;
    static void releaseRecording(){
        if(recording!=null)try{recording.close();}catch(java.io.IOException e){e.printStackTrace();}
        recording=null;recordingLevel=null;recordingWarnings=null;
    }
    static int queueFps(int frames,int fps){int result=queue(frames,1);if(result==1){fpsMode=true;requestedFps=fps;}return result;}
    static int queue(int frames,int interval){
        if(pending){message("A capture is already running.");return 0;}
        if(!valid()){message("Set four distinct corners in perimeter order first.");return 0;}
        fpsMode=false;nextCaptureNanos=0;captureStartNanos=0;requestedFrames=frames;intervalTicks=interval;recordedFrames=0;nextCaptureTick=0;releaseRecording();pending=true;
        message("Capture queued: "+frames+" frame(s). Large selections may pause the game.");return 1;
    }
    static void message(String text) {Minecraft.getInstance().gui.getChat().addMessage(Component.literal("[Shadowbox] "+text));}
    @SubscribeEvent public static void commands(RegisterClientCommandsEvent event) {
        event.getDispatcher().register(Commands.literal("shadowbox")
            .then(Commands.literal("corner").then(Commands.argument("number",IntegerArgumentType.integer(1,4))
                .executes(c->{if(pending)return 0;var p=Minecraft.getInstance().player.blockPosition();int i=IntegerArgumentType.getInteger(c,"number")-1;corners[i]=new int[]{p.getX(),p.getZ()};message("Corner "+(i+1)+": "+p.getX()+", "+p.getZ());return 1;})
                .then(Commands.argument("x",IntegerArgumentType.integer(-30000000,30000000)).then(Commands.argument("z",IntegerArgumentType.integer(-30000000,30000000))
                    .executes(c->{if(pending)return 0;int i=IntegerArgumentType.getInteger(c,"number")-1;corners[i]=new int[]{IntegerArgumentType.getInteger(c,"x"),IntegerArgumentType.getInteger(c,"z")};message("Corner "+(i+1)+" set.");return 1;})))))
            .then(Commands.literal("height").then(Commands.literal("all").executes(c->{if(pending)return 0;minY=maxY=null;message("Full height.");return 1;}))
                .then(Commands.argument("min",IntegerArgumentType.integer(-2048,2047)).then(Commands.argument("max",IntegerArgumentType.integer(-2048,2047)).executes(c->{if(pending)return 0;int lo=IntegerArgumentType.getInteger(c,"min"),hi=IntegerArgumentType.getInteger(c,"max");if(lo>hi){message("Min must not exceed max.");return 0;}minY=lo;maxY=hi;message("Height set.");return 1;}))))
            .then(Commands.literal("capture").executes(c->queue(1,2)))
            .then(Commands.literal("animate").executes(c->queueFps(120,60)).then(Commands.argument("frames",IntegerArgumentType.integer(2,120)).then(Commands.argument("intervalTicks",IntegerArgumentType.integer(1,200)).executes(c->queue(IntegerArgumentType.getInteger(c,"frames"),IntegerArgumentType.getInteger(c,"intervalTicks"))))))
            .then(Commands.literal("animatefps").then(Commands.argument("frames",IntegerArgumentType.integer(2,120)).then(Commands.argument("fps",IntegerArgumentType.integer(1,60)).executes(c->queueFps(IntegerArgumentType.getInteger(c,"frames"),IntegerArgumentType.getInteger(c,"fps"))))))
            .then(Commands.literal("cancel").executes(c->{pending=false;releaseRecording();message("Capture cancelled.");return 1;})));
    }
    static long cross(int[] a,int[] b,int[] c){return ((long)b[0]-a[0])*(c[1]-a[1])-((long)b[1]-a[1])*(c[0]-a[0]);}
    static boolean on(int[] a,int[] b,int[] p){return cross(a,b,p)==0&&p[0]>=Math.min(a[0],b[0])&&p[0]<=Math.max(a[0],b[0])&&p[1]>=Math.min(a[1],b[1])&&p[1]<=Math.max(a[1],b[1]);}
    static boolean intersects(int[] a,int[] b,int[] c,int[] d){return on(a,b,c)||on(a,b,d)||on(c,d,a)||on(c,d,b)||(Long.signum(cross(a,b,c))!=Long.signum(cross(a,b,d))&&Long.signum(cross(c,d,a))!=Long.signum(cross(c,d,b)));}
    static boolean valid(){for(int i=0;i<4;i++){if(corners[i]==null)return false;for(int j=0;j<i;j++)if(Arrays.equals(corners[i],corners[j]))return false;}long area=0;for(int i=0;i<4;i++)area+=(long)corners[i][0]*corners[(i+1)%4][1]-(long)corners[i][1]*corners[(i+1)%4][0];return area!=0&&!intersects(corners[0],corners[1],corners[2],corners[3])&&!intersects(corners[1],corners[2],corners[3],corners[0]);}
    static boolean contains(int x,int z){boolean inside=false;int[] p={x,z};for(int i=0,j=3;i<4;j=i++){int[] a=corners[j],b=corners[i];if(on(a,b,p))return true;if((a[1]>z)!=(b[1]>z)&&x<(double)(b[0]-a[0])*(z-a[1])/(b[1]-a[1])+a[0])inside=!inside;}return inside;}
    @SubscribeEvent public static void render(TickEvent.RenderTickEvent.Post event) {
        if(!pending)return;
        var mc=Minecraft.getInstance();if(mc.level==null){pending=false;releaseRecording();return;}
        if(recordingLevel!=null&&recordingLevel!=mc.level){pending=false;releaseRecording();message("World changed; capture cancelled.");return;}
        if(fpsMode?System.nanoTime()+1_000_000L<nextCaptureNanos:mc.level.getGameTime()<nextCaptureTick)return;
        try {capture(mc);}catch(Exception e){pending=false;releaseRecording();message("Capture failed: "+e.getMessage());e.printStackTrace();}
    }
    static void capture(Minecraft mc) throws Exception {
        CaptureMemory.require(0);
        var level=mc.level;long sampleNanos=System.nanoTime();if(captureStartNanos==0)captureStartNanos=sampleNanos;
        if(recording==null){recordingWarnings=new LinkedHashSet<>();recording=new GlbWriter(recordingWarnings);recordingLevel=level;}
        var warnings=recordingWarnings;
        warnings.add(requestedFrames==1?"Static snapshot: use /shadowbox animate for sampled motion.":"Sampled animation loop; this is a recording, not a world simulation. Large captures may skip game motion between samples.");
        warnings.add("Particles, custom shaders and direct GPU renderers are not preserved; block-entity renderers may apply distance limits.");
        int x0=Arrays.stream(corners).mapToInt(p->p[0]).min().getAsInt(),x1=Arrays.stream(corners).mapToInt(p->p[0]).max().getAsInt();
        int z0=Arrays.stream(corners).mapToInt(p->p[1]).min().getAsInt(),z1=Arrays.stream(corners).mapToInt(p->p[1]).max().getAsInt();
        int lo=minY==null?level.getMinY():minY,hi=maxY==null?(level.getMaxY()+1)-1:maxY;
        var dimension=level.dimension().location().toString();
        if(!Set.of("minecraft:overworld","minecraft:the_nether","minecraft:the_end").contains(dimension))throw new IllegalArgumentException("This prototype currently imports vanilla dimensions only.");
        var buffers=new SceneBuffer(warnings);var dispatcher=mc.getBlockRenderer();var random=RandomSource.create();
        // Renderers in Create intentionally skip geometry while Flywheel is active. Require its documented off backend.
        if(net.minecraftforge.fml.ModList.get().isLoaded("flywheel")) {
            Class<?> backend=Class.forName("dev.engine_room.flywheel.api.backend.BackendManager");
            if((boolean)backend.getMethod("isBackendOn").invoke(null))throw new IllegalStateException("Disable Flywheel first with /flywheel backend flywheel:off, then retry.");
        }
        int blocks=0,entities=0,missing=0;
        for(int cx=Math.floorDiv(x0,16);cx<=Math.floorDiv(x1,16);cx++)for(int cz=Math.floorDiv(z0,16);cz<=Math.floorDiv(z1,16);cz++) {
            boolean intersects=false;for(int x=Math.max(x0,cx*16);x<=Math.min(x1,cx*16+15)&&!intersects;x++)for(int z=Math.max(z0,cz*16);z<=Math.min(z1,cz*16+15);z++)if(contains(x,z)){intersects=true;break;}
            if(!intersects)continue;
            if(!level.hasChunk(cx,cz)){missing++;continue;}
            for(int x=Math.max(x0,cx*16);x<=Math.min(x1,cx*16+15);x++)for(int z=Math.max(z0,cz*16);z<=Math.min(z1,cz*16+15);z++) {
                if(!contains(x,z))continue;
                for(int y=Math.max(lo,level.getMinY());y<=Math.min(hi,(level.getMaxY()+1)-1);y++) {
                    var pos=new BlockPos(x,y,z);var state=level.getBlockState(pos);if(state.isAir())continue;
                    var pose=new PoseStack();pose.translate(x-x0,y-lo,z-z0);
                    try {
                        long before=buffers.vertexCount;
                        if(state.getRenderShape()==RenderShape.MODEL){var model=dispatcher.getBlockModel(state);random.setSeed(state.getSeed(pos));dispatcher.renderBatched(state,pos,level,pose,buffers.getBuffer(ItemBlockRenderTypes.getMovingBlockRenderType(state)),true,model.collectParts(random));}
                        buffers.contribution("block:"+net.minecraftforge.registries.ForgeRegistries.BLOCKS.getKey(state.getBlock()),before);
                        before=buffers.vertexCount;
                        var fluid=state.getFluidState();if(!fluid.isEmpty()) {
                            var sink=buffers.getBuffer(net.minecraft.client.renderer.RenderType.translucentMovingBlock());
                            var fluidPose=new PoseStack();fluidPose.translate((x&~15)-x0,(y&~15)-lo,(z&~15)-z0);
                            dispatcher.renderLiquid(pos,level,new OffsetConsumer(sink,fluidPose.last().pose()),state,fluid);
                        }
                        buffers.contribution("fluid:"+net.minecraftforge.registries.ForgeRegistries.FLUIDS.getKey(fluid.getType()),before);
                        before=buffers.vertexCount;
                        var be=level.getBlockEntity(pos);if(be!=null){var renderer=mc.getBlockEntityRenderDispatcher().getRenderer(be);if(renderer!=null)renderer.render(be,mc.getDeltaTracker().getGameTimeDeltaPartialTick(false),pose,buffers,net.minecraft.client.renderer.LevelRenderer.getLightColor(level,pos),net.minecraft.client.renderer.texture.OverlayTexture.NO_OVERLAY,mc.gameRenderer.getMainCamera().getPosition());buffers.contribution("block_entity:"+net.minecraftforge.registries.ForgeRegistries.BLOCK_ENTITY_TYPES.getKey(be.getType()),before);}
                        blocks++;
                    }catch(CaptureMemory.Limit e){throw e;}catch(Exception e){CaptureMemory.rethrowIfLimit(e);buffers.finishSource("block "+state.getBlock()+" at "+pos);warnings.add("Block "+state.getBlock()+": "+e.getClass().getSimpleName());}
                }
            }
        }
        for(var entity:level.entitiesForRendering()) {
            var p=entity.getPosition(mc.getDeltaTracker().getGameTimeDeltaPartialTick(false));if(p.y<lo||p.y>=hi+1||!contains((int)Math.floor(p.x),(int)Math.floor(p.z)))continue;
            try{long before=buffers.vertexCount;mc.getEntityRenderDispatcher().render(entity,p.x-x0,p.y-lo,p.z-z0,mc.getDeltaTracker().getGameTimeDeltaPartialTick(false),new PoseStack(),buffers,mc.getEntityRenderDispatcher().getPackedLightCoords(entity,mc.getDeltaTracker().getGameTimeDeltaPartialTick(false)));buffers.contribution("entity:"+net.minecraftforge.registries.ForgeRegistries.ENTITY_TYPES.getKey(entity.getType()),before);entities++;}
            catch(CaptureMemory.Limit e){throw e;}
            catch(Exception e){CaptureMemory.rethrowIfLimit(e);buffers.finishSource("entity "+entity.getType()+" #"+entity.getId());warnings.add("Entity "+entity.getType()+": "+e.getClass().getSimpleName());}
        }
        if(missing>0)warnings.add("Unloaded selected chunks: "+missing+". Move closer or increase render distance, then recapture.");
        recording.appendFrame(buffers);recording.sampleTimes.add(fpsMode?(sampleNanos-captureStartNanos)/1_000_000_000f:recordedFrames*intervalTicks/20f);recordedFrames++;
        if(recordedFrames<requestedFrames){nextCaptureTick=level.getGameTime()+intervalTicks;nextCaptureNanos=nextCaptureNanos==0?sampleNanos+1_000_000_000L/requestedFps:Math.max(nextCaptureNanos+1_000_000_000L/requestedFps,sampleNanos);if(recordedFrames%10==0)message("Captured frame "+recordedFrames+"/"+requestedFrames);return;}
        if(fpsMode&&recordedFrames>1){float actual=(recordedFrames-1)/recording.sampleTimes.getLast();warnings.add(String.format(java.util.Locale.ROOT,"Target %d FPS; measured %.2f samples/s. Playback preserves actual sample timing.",requestedFps,actual));}
        var dir=mc.gameDirectory.toPath().resolve("shadowbox-captures");Files.createDirectories(dir);
        var file=dir.resolve("capture-"+java.time.LocalDateTime.now().format(java.time.format.DateTimeFormatter.ofPattern("yyyyMMdd-HHmmss-SSS"))+".shadowbox");
        GlbWriter.write(file,recording,dimension,corners,lo,hi,warnings,fpsMode?1f/requestedFps:intervalTicks/20f);
        pending=false;releaseRecording();
        message("Saved "+file.getFileName()+" ("+blocks+" blocks, "+entities+" entities). Prototype: "+warnings.size()+" warnings. Folder: shadowbox-captures");
    }
}
