package dev.shadowbox.capture;

import com.google.gson.Gson;
import com.google.gson.stream.JsonWriter;
import net.minecraft.core.BlockPos;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.level.chunk.LevelChunk;
import net.minecraft.world.level.dimension.DimensionType;
import net.minecraft.world.level.storage.LevelResource;
import net.minecraftforge.api.distmarker.Dist;
import net.minecraftforge.event.TickEvent;
import net.minecraftforge.eventbus.api.listener.SubscribeEvent;
import net.minecraftforge.fml.common.Mod;

import java.io.IOException;
import java.io.RandomAccessFile;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.List;

@Mod.EventBusSubscriber(modid = "shadowbox_capture", value = Dist.DEDICATED_SERVER)
public final class ServerObservation {
    record Point(int x, int z) {}
    /**
     * recordSeconds &gt; 0 also records the selection for that long into shadowbox-recording.jsonl.gz (see
     * {@link ServerRecorder}); sampleTicks (5), observerSpacing (32, 0 = no observer players), observerHeight (20)
     * and stopWhenDone tune it; walkerRadius &gt; 0 adds a visible player walking a circle of that radius.
     */
    record Settings(String dimension, List<Point> corners, int minY, int maxY, int intervalTicks, int recordSeconds,
                    int sampleTicks, int observerSpacing, int observerHeight, boolean stopWhenDone, int walkerRadius) {
        Settings withDefaults() {
            return new Settings(dimension, corners, minY, maxY, intervalTicks, recordSeconds, sampleTicks == 0 ? 5 : sampleTicks,
                observerSpacing, observerHeight == 0 ? 20 : observerHeight, stopWhenDone, walkerRadius);
        }
    }
    private record Chunk(int x, int z) {}
    private static final Gson JSON = new Gson();
    private static Path world;
    private static Settings settings;
    private static List<Chunk> chunks = List.of();
    private static final ArrayDeque<Chunk> toLoad = new ArrayDeque<>();
    private static boolean started;

    @SubscribeEvent
    public static void onTick(TickEvent.LevelTickEvent.Post event) {
        if (!(event.level instanceof ServerLevel level)) return;
        if (!started) {
            started = true;
            world = level.getServer().getWorldPath(LevelResource.ROOT).toAbsolutePath().normalize();
            if (!Files.isRegularFile(world.resolve(".shadowbox-simulation-copy"))) return;
            try (var input = Files.newBufferedReader(world.resolve("shadowbox-observe.json"))) {
                settings = JSON.fromJson(input, Settings.class);
                validate(settings);
                settings = settings.withDefaults();
            } catch (IOException | RuntimeException error) {
                settings = null;
                System.err.println("[Shadowbox] Cannot read observation settings: " + error);
            }
        }
        if (settings == null || !level.dimension().location().toString().equals(settings.dimension)) return;
        try {
            if (chunks.isEmpty()) {
                chunks = selectedChunks(settings);
                var region = DimensionType.getStorageFolder(level.dimension(), world).resolve("region");
                for (var chunk : chunks)
                    if (savedChunkExists(region, chunk)) toLoad.add(chunk);
            }
            // Limit startup work per tick. The copied save alone receives force-load tickets.
            for (int i = 0; i < 2 && !toLoad.isEmpty(); i++) {
                var chunk = toLoad.remove();
                level.setChunkForced(chunk.x, chunk.z, true);
            }
            if (level.getGameTime() % settings.intervalTicks == 0) publish(level);
            if (settings.recordSeconds > 0 && !ServerRecorder.done())
                ServerRecorder.tick(level, world, settings, chunks.stream().map(c -> new net.minecraft.world.level.ChunkPos(c.x, c.z)).toList(),
                    !toLoad.isEmpty(), new ServerRecorder.Area() {
                        public boolean within(BlockPos p) { return ServerObservation.within(p); }
                        public boolean within(int x, int z) { return ServerObservation.within(x, z); }
                    });
        } catch (IOException | RuntimeException error) {
            System.err.println("[Shadowbox] Observation stopped: " + error);
            error.printStackTrace();
            ServerRecorder.abort();
            settings = null;
        }
    }

    private static void validate(Settings value) {
        if (value == null || !List.of("minecraft:overworld", "minecraft:the_nether", "minecraft:the_end").contains(value.dimension)
            || value.corners == null || value.corners.size() != 4 || value.corners.stream().distinct().count() != 4
            || value.corners.stream().anyMatch(p -> Math.abs((long)p.x) > 30_000_000 || Math.abs((long)p.z) > 30_000_000)
            || value.minY < -2048 || value.maxY > 2047 || value.minY > value.maxY || value.intervalTicks < 5
            || value.intervalTicks > 1200 || value.recordSeconds < 0 || value.recordSeconds > 3600
            || value.sampleTicks < 0 || value.sampleTicks > 200 || value.observerSpacing < 0 || value.observerSpacing > 0 && value.observerSpacing < 8
            || value.observerHeight < 0 || value.observerHeight > 64 || value.walkerRadius < 0 || value.walkerRadius > 256) throw new IllegalArgumentException("Invalid dimensions, limits or sampling interval.");
    }

    private static List<Chunk> selectedChunks(Settings value) {
        int minX = value.corners.stream().mapToInt(Point::x).min().orElseThrow();
        int maxX = value.corners.stream().mapToInt(Point::x).max().orElseThrow();
        int minZ = value.corners.stream().mapToInt(Point::z).min().orElseThrow();
        int maxZ = value.corners.stream().mapToInt(Point::z).max().orElseThrow();
        long count = (long)(Math.floorDiv(maxX, 16) - Math.floorDiv(minX, 16) + 1)
            * (Math.floorDiv(maxZ, 16) - Math.floorDiv(minZ, 16) + 1);
        if (count > 1024) throw new IllegalArgumentException("Observation bounding box exceeds 1024 chunks.");
        var result = new ArrayList<Chunk>();
        for (int cz = Math.floorDiv(minZ, 16); cz <= Math.floorDiv(maxZ, 16); cz++)
            for (int cx = Math.floorDiv(minX, 16); cx <= Math.floorDiv(maxX, 16); cx++)
                if (intersects(cx, cz, minX, maxX, minZ, maxZ)) result.add(new Chunk(cx, cz));
        if (result.isEmpty()) throw new IllegalArgumentException("No columns in the selection.");
        return result;
    }

    private static boolean intersects(int cx, int cz, int minX, int maxX, int minZ, int maxZ) {
        for (int z = Math.max(minZ, cz * 16); z <= Math.min(maxZ, cz * 16 + 15); z++)
            for (int x = Math.max(minX, cx * 16); x <= Math.min(maxX, cx * 16 + 15); x++)
                if (within(x, z)) return true;
        return false;
    }

    private static boolean within(int x, int z) {
        boolean inside = false;
        var corners = settings.corners;
        for (int i = 0, j = corners.size() - 1; i < corners.size(); j = i++) {
            var a = corners.get(j);
            var b = corners.get(i);
            long cross = (long)(b.x - a.x) * (z - a.z) - (long)(b.z - a.z) * (x - a.x);
            if (cross == 0 && x >= Math.min(a.x, b.x) && x <= Math.max(a.x, b.x)
                && z >= Math.min(a.z, b.z) && z <= Math.max(a.z, b.z)) return true;
            if ((a.z > z) != (b.z > z) && x < a.x + (double)(b.x - a.x) * (z - a.z) / (b.z - a.z))
                inside = !inside;
        }
        return inside;
    }

    static boolean within(BlockPos p) {
        return p.getY() >= settings.minY && p.getY() <= settings.maxY && within(p.getX(), p.getZ());
    }

    private static boolean savedChunkExists(Path region, Chunk chunk) throws IOException {
        var file = region.resolve("r." + Math.floorDiv(chunk.x, 32) + "." + Math.floorDiv(chunk.z, 32) + ".mca");
        if (!Files.isRegularFile(file) || Files.size(file) < 8192) return false;
        try (var data = new RandomAccessFile(file.toFile(), "r")) {
            data.seek(4L * ((chunk.x & 31) + 32 * (chunk.z & 31)));
            return (data.readInt() >>> 8) >= 2;
        }
    }

    private static void publish(ServerLevel level) throws IOException {
        var loaded = new ArrayList<LevelChunk>();
        for (var chunk : chunks) {
            var live = level.getChunkSource().getChunkNow(chunk.x, chunk.z);
            if (live != null) loaded.add(live);
        }
        Path file = world.resolve("shadowbox-observation.json");
        Path temporary = Files.createTempFile(world, "shadowbox-observation-", ".tmp");
        try {
            try (var out = new JsonWriter(Files.newBufferedWriter(temporary))) {
                out.beginObject();
                out.name("schemaVersion").value(1);
                out.name("dimension").value(settings.dimension);
                out.name("gameTick").value(level.getGameTime());
                out.name("minY").value(settings.minY);
                out.name("maxY").value(settings.maxY);
                out.name("corners").beginArray();
                for (var corner : settings.corners) {
                    out.beginObject().name("x").value(corner.x).name("z").value(corner.z).endObject();
                }
                out.endArray();
                out.name("requestedChunks").value(chunks.size());
                out.name("loadedChunks").value(loaded.size());
                out.name("queuedChunks").value(toLoad.size());
                out.name("entities").beginArray();
                for (var entity : level.getAllEntities()) {
                    if (!within(entity.blockPosition())) continue;
                    out.beginObject();
                    out.name("id").value(BuiltInRegistries.ENTITY_TYPE.getKey(entity.getType()).toString());
                    out.name("uuid").value(entity.getStringUUID());
                    position(out, entity.getX(), entity.getY(), entity.getZ());
                    out.name("yaw").value(entity.getYRot());
                    out.name("pitch").value(entity.getXRot());
                    out.name("width").value(entity.getBbWidth());
                    out.name("height").value(entity.getBbHeight());
                    out.endObject();
                }
                out.endArray();
                out.name("blockEntities").beginArray();
                for (var chunk : loaded) for (var entry : chunk.getBlockEntities().entrySet()) {
                    var p = entry.getKey();
                    if (!within(p)) continue;
                    out.beginObject();
                    out.name("id").value(BuiltInRegistries.BLOCK_ENTITY_TYPE.getKey(entry.getValue().getType()).toString());
                    blockPosition(out, p);
                    out.name("state").value(chunk.getBlockState(p).toString());
                    out.endObject();
                }
                out.endArray();
                out.name("fluids").beginArray();
                for (var chunk : loaded) writeFluids(out, level, chunk);
                out.endArray();
                out.endObject();
            }
            Files.move(temporary, file, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
        } finally {
            Files.deleteIfExists(temporary);
        }
    }

    private static void writeFluids(JsonWriter out, ServerLevel level, LevelChunk chunk) throws IOException {
        var pos = new BlockPos.MutableBlockPos();
        int x0 = chunk.getPos().getMinBlockX(), z0 = chunk.getPos().getMinBlockZ();
        for (int i = 0; i < chunk.getSectionsCount(); i++) {
            int y0 = chunk.getSectionYFromSectionIndex(i) * 16;
            if (y0 > settings.maxY || y0 + 15 < settings.minY) continue;
            var section = chunk.getSection(i);
            if (!section.maybeHas(state -> !state.getFluidState().isEmpty())) continue;
            for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++) {
                if (!within(x0 + x, z0 + z)) continue;
                for (int y = Math.max(0, settings.minY - y0); y <= Math.min(15, settings.maxY - y0); y++) {
                    var fluid = section.getFluidState(x, y, z);
                    if (fluid.isEmpty()) continue;
                    pos.set(x0 + x, y0 + y, z0 + z);
                    out.beginObject();
                    out.name("id").value(BuiltInRegistries.FLUID.getKey(fluid.getType()).toString());
                    blockPosition(out, pos);
                    out.name("height").value(fluid.getHeight(level, pos));
                    out.name("amount").value(fluid.getAmount());
                    out.name("source").value(fluid.isSource());
                    if (neighborsLoaded(level, chunk.getPos().x, chunk.getPos().z, x, z)) {
                        var flow = fluid.getFlow(level, pos);
                        out.name("flow").beginArray().value(flow.x).value(flow.y).value(flow.z).endArray();
                    }
                    out.endObject();
                }
            }
        }
    }

    private static boolean neighborsLoaded(ServerLevel level, int cx, int cz, int x, int z) {
        var source = level.getChunkSource();
        return (x != 0 || source.getChunkNow(cx - 1, cz) != null)
            && (x != 15 || source.getChunkNow(cx + 1, cz) != null)
            && (z != 0 || source.getChunkNow(cx, cz - 1) != null)
            && (z != 15 || source.getChunkNow(cx, cz + 1) != null);
    }

    private static void position(JsonWriter out, double x, double y, double z) throws IOException {
        out.name("x").value(x);
        out.name("y").value(y);
        out.name("z").value(z);
    }

    private static void blockPosition(JsonWriter out, BlockPos pos) throws IOException {
        out.name("x").value(pos.getX());
        out.name("y").value(pos.getY());
        out.name("z").value(pos.getZ());
    }
}
