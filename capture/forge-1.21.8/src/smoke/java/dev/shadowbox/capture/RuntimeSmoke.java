package dev.shadowbox.capture;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.screens.TitleScreen;
import net.minecraft.core.BlockPos;
import net.minecraft.core.registries.Registries;
import net.minecraft.resources.ResourceLocation;
import net.minecraft.world.Difficulty;
import net.minecraft.world.level.*;
import net.minecraft.world.level.levelgen.*;
import net.minecraft.world.level.levelgen.presets.WorldPresets;
import net.minecraft.world.entity.EntityType;
import net.minecraft.world.entity.EntitySpawnReason;
import net.minecraftforge.api.distmarker.Dist;
import net.minecraftforge.event.TickEvent;
import net.minecraftforge.eventbus.api.listener.SubscribeEvent;
import net.minecraftforge.fml.common.Mod;
import net.minecraftforge.registries.ForgeRegistries;

@Mod.EventBusSubscriber(modid="shadowbox_capture",value=Dist.CLIENT)
public final class RuntimeSmoke {
    static int stage=0,ticks=0;
    @SubscribeEvent public static void tick(TickEvent.ClientTickEvent.Post event) {
        if(!Boolean.getBoolean("shadowbox.captureSmoke"))return;
        var mc=Minecraft.getInstance();
        if(stage==0 && mc.screen instanceof TitleScreen) {
            mc.options.renderDistance().set(2);mc.options.simulationDistance().set(5);
            stage=1;System.out.println("SHADOWBOX_SMOKE: creating isolated flat world");
            mc.createWorldOpenFlows().createFreshLevel("shadowbox-runtime-smoke-"+System.currentTimeMillis(),new LevelSettings("Shadowbox runtime smoke",GameType.CREATIVE,false,Difficulty.NORMAL,true,new GameRules(net.minecraft.world.flag.FeatureFlags.DEFAULT_FLAGS),WorldDataConfiguration.DEFAULT),new WorldOptions(42,false,false),r->r.lookupOrThrow(Registries.WORLD_PRESET).getOrThrow(WorldPresets.FLAT).value().createWorldDimensions(),new TitleScreen());
        }
        if(stage==1&&mc.level!=null&&mc.player!=null&&++ticks>100){stage=2;ticks=0;mc.getSingleplayerServer().execute(()->{
            var server=mc.getSingleplayerServer();var level=server.overworld();
            for(int x=0;x<=12;x++)for(int z=0;z<=12;z++)level.setBlockAndUpdate(new BlockPos(x,70,z),net.minecraft.world.level.block.Blocks.STONE.defaultBlockState());
            String[] blocks={"minecraft:chest","minecraft:oak_sign","minecraft:red_bed","minecraft:skeleton_skull","minecraft:white_banner","minecraft:water","minecraft:lava","minecraft:enchanting_table","minecraft:ender_chest","minecraft:bell","minecraft:blue_shulker_box"};
            for(int i=0;i<blocks.length;i++){var id=ResourceLocation.parse(blocks[i]);if(!ForgeRegistries.BLOCKS.containsKey(id))throw new IllegalStateException("Missing fixture block "+id);level.setBlockAndUpdate(new BlockPos(1+i%5*2,71,1+i/5*3),ForgeRegistries.BLOCKS.getValue(id).defaultBlockState());}
            EntityType.COW.spawn(level,new BlockPos(3,71,10),EntitySpawnReason.COMMAND);EntityType.VILLAGER.spawn(level,new BlockPos(7,71,10),EntitySpawnReason.COMMAND);
            for(var p:server.getPlayerList().getPlayers()){p.teleportTo(level,6,75,11,java.util.Set.of(),180,25,false);p.getAbilities().flying=true;p.onUpdateAbilities();}
            System.out.println("SHADOWBOX_SMOKE: fixture placed");
        });}
        if(stage==2&&++ticks>240){stage=3;ticks=0;for(int i=0;i<4;i++)ClientCapture.corners[i]=new int[][]{{0,0},{12,0},{12,12},{0,12}}[i];ClientCapture.minY=70;ClientCapture.maxY=78;ClientCapture.queueFps(120,60);System.out.println("SHADOWBOX_SMOKE: capture queued");}
        if(stage==3&&!ClientCapture.pending&&++ticks>40){stage=4;System.out.println("SHADOWBOX_SMOKE: finished");mc.stop();}
    }
}
