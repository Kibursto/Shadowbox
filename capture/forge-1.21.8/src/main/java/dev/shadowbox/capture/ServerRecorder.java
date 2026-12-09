package dev.shadowbox.capture;

import com.mojang.authlib.GameProfile;
import it.unimi.dsi.fastutil.longs.Long2ObjectOpenHashMap;
import it.unimi.dsi.fastutil.longs.LongOpenHashSet;
import net.minecraft.core.BlockPos;
import net.minecraft.core.Direction;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.entity.Entity;
import net.minecraft.world.entity.LivingEntity;
import net.minecraft.world.entity.Mob;
import net.minecraft.world.entity.ai.attributes.Attributes;
import net.minecraft.world.entity.npc.Villager;
import net.minecraft.world.level.ChunkPos;
import net.minecraft.world.level.GameType;
import net.minecraft.world.level.chunk.LevelChunk;
import net.minecraft.world.level.levelgen.Heightmap;
import net.minecraft.world.level.material.FluidState;

import java.io.IOException;
import java.io.OutputStreamWriter;
import java.io.Writer;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.UUID;
import java.util.zip.GZIPOutputStream;

/**
 * Records what the server does inside the selection: every entity's position and heading, and every liquid cell,
 * every {@code sampleTicks} ticks for {@code recordSeconds} seconds, into {@code shadowbox-recording.jsonl.gz} next
 * to the world. Shadowbox plays this back instead of computing anything itself.
 *
 * <p>Mobs far from every player idle (vanilla stops random strolling after 5 s without a player within 32 blocks)
 * and chunks without a player nearby get no random ticks or spawning, so by default invisible creative observer
 * players hover over the selection on a grid. They are left out of the recording.
 */
final class ServerRecorder {
    interface Area {
        boolean within(BlockPos pos);
        boolean within(int x, int z);
    }

    private enum Phase { LOADING, SETTLING, RECORDING, DONE }

    static final String FILE = "shadowbox-recording.jsonl.gz";
    private static final int SETTLE_TICKS = 100;
    private static Phase phase = Phase.LOADING;
    private static long phaseStart;
    private static long startTick;
    private static int samples, total, lastPercent = -1;
    private static Writer out;
    private static Path partial;
    private static final List<ObserverPlayer> observers = new ArrayList<>();
    private static final Map<UUID, double[]> lastEntities = new HashMap<>();
    private static final Map<UUID, String> lastKinds = new HashMap<>();
    private static Long2ObjectOpenHashMap<FluidState> lastFluids = new Long2ObjectOpenHashMap<>();
    private static ObserverPlayer walker;
    private static double walkCentreX, walkCentreZ, walkAngle;
    private static final double WALK_SPEED = 4.317 / 20;   // a player's walking speed, blocks per tick

    private ServerRecorder() {}

    static boolean done() { return phase == Phase.DONE; }

    static void tick(ServerLevel level, Path world, ServerObservation.Settings settings, List<ChunkPos> chunks,
                     boolean queued, Area area) throws IOException {
        switch (phase) {
            case LOADING -> {
                if (queued) return;
                for (var chunk : chunks)
                    if (level.getChunkSource().getChunkNow(chunk.x, chunk.z) == null || !level.areEntitiesLoaded(chunk.toLong())) return;
                placeObservers(level, settings, area);
                phase = Phase.SETTLING;
                phaseStart = level.getGameTime();
                System.out.println("[Shadowbox] " + chunks.size() + " chunks loaded, " + observers.size()
                    + " observers placed; recording starts in " + SETTLE_TICKS / 20 + " s");
            }
            case SETTLING -> {
                if (level.getGameTime() - phaseStart < SETTLE_TICKS) return;
                begin(level, world, settings);
            }
            case RECORDING -> {
                if (walker != null) walk(level, settings);
                if ((level.getGameTime() - startTick) % settings.sampleTicks() != 0) return;
                sample(level, chunks, area);
                int percent = samples * 100 / total;
                if (percent / 10 != lastPercent / 10) System.out.println("[Shadowbox] recording " + percent + "%");
                lastPercent = percent;
                if (samples >= total) finish(level, world, settings);
            }
            case DONE -> { }
        }
    }

    private static void placeObservers(ServerLevel level, ServerObservation.Settings settings, Area area) {
        int spacing = settings.observerSpacing();
        if (spacing <= 0) return;
        int minX = settings.corners().stream().mapToInt(ServerObservation.Point::x).min().orElseThrow();
        int maxX = settings.corners().stream().mapToInt(ServerObservation.Point::x).max().orElseThrow();
        int minZ = settings.corners().stream().mapToInt(ServerObservation.Point::z).min().orElseThrow();
        int maxZ = settings.corners().stream().mapToInt(ServerObservation.Point::z).max().orElseThrow();
        int n = 0;
        for (int z = minZ + spacing / 2; z <= maxZ + spacing / 2; z += spacing)
            for (int x = minX + spacing / 2; x <= maxX + spacing / 2; x += spacing) {
                int px = Math.min(x, maxX), pz = Math.min(z, maxZ);
                if (!area.within(px, pz)) continue;
                int ground = level.getHeight(Heightmap.Types.MOTION_BLOCKING, px, pz);
                double y = Math.min(ground + settings.observerHeight(), level.getMaxY() - 2);
                var name = "SbxObserver" + n++;
                var player = new ObserverPlayer(level,
                    new GameProfile(UUID.nameUUIDFromBytes(("shadowbox-observer-" + name).getBytes(StandardCharsets.UTF_8)), name), false);
                player.snapTo(px + .5, y, pz + .5, 0, 0);
                player.setInvisible(true);
                player.setInvulnerable(true);
                player.setNoGravity(true);
                player.setGameMode(GameType.CREATIVE);
                level.addNewPlayer(player);
                player.getAbilities().flying = true;
                observers.add(player);
            }
    }

    /**
     * A visible survival player walking a circle round the villagers (or the middle of the area) at walking pace,
     * so mobs can notice, follow, flee or attack as they would a real player. It cannot die: its health is topped
     * up every tick, as if it ate and healed instantly, so the walk is never cut short.
     */
    private static void placeWalker(ServerLevel level, ServerObservation.Settings settings) {
        double sx = 0, sz = 0;
        int villagers = 0;
        for (Entity entity : level.getAllEntities())
            if (entity instanceof Villager && ServerObservation.within(entity.blockPosition())) {
                sx += entity.getX();
                sz += entity.getZ();
                villagers++;
            }
        if (villagers > 0) { walkCentreX = sx / villagers; walkCentreZ = sz / villagers; }
        else {
            walkCentreX = settings.corners().stream().mapToInt(ServerObservation.Point::x).average().orElse(0);
            walkCentreZ = settings.corners().stream().mapToInt(ServerObservation.Point::z).average().orElse(0);
        }
        walker = new ObserverPlayer(level,
            new GameProfile(UUID.nameUUIDFromBytes("shadowbox-walker".getBytes(StandardCharsets.UTF_8)), "SbxWalker"), true);
        var health = walker.getAttribute(Attributes.MAX_HEALTH);
        if (health != null) health.setBaseValue(1024);
        walker.setHealth(walker.getMaxHealth());
        walker.setGameMode(GameType.SURVIVAL);
        walkAngle = 0;
        moveWalker(level, settings, 0);
        level.addNewPlayer(walker);
        System.out.println("[Shadowbox] walker circles (" + Math.round(walkCentreX) + ", " + Math.round(walkCentreZ) + ") at radius "
            + settings.walkerRadius() + (villagers > 0 ? ", the middle of " + villagers + " villagers" : ""));
    }

    private static void walk(ServerLevel level, ServerObservation.Settings settings) {
        walkAngle += WALK_SPEED / settings.walkerRadius();
        moveWalker(level, settings, walkAngle);
        level.getChunkSource().move(walker);
        walker.setHealth(walker.getMaxHealth());
        if (walker.invulnerableTime > 0) walker.invulnerableTime--;
    }

    private static void moveWalker(ServerLevel level, ServerObservation.Settings settings, double angle) {
        double x = walkCentreX + Math.cos(angle) * settings.walkerRadius();
        double z = walkCentreZ + Math.sin(angle) * settings.walkerRadius();
        int y = level.getHeight(Heightmap.Types.MOTION_BLOCKING_NO_LEAVES, (int)Math.floor(x), (int)Math.floor(z));
        // Facing along the circle (counter-clockwise seen from above): yaw of the direction (-sin, cos).
        float yaw = (float)Math.toDegrees(Math.atan2(Math.sin(angle), Math.cos(angle)));
        walker.snapTo(x, y, z, yaw, 0);
        walker.setYHeadRot(yaw);
        walker.yBodyRot = yaw;
    }

    private static void begin(ServerLevel level, Path world, ServerObservation.Settings settings) throws IOException {
        partial = world.resolve(FILE + ".part");
        out = new OutputStreamWriter(new GZIPOutputStream(Files.newOutputStream(partial), 1 << 16), StandardCharsets.UTF_8);
        startTick = level.getGameTime();
        if (settings.walkerRadius() > 0) placeWalker(level, settings);
        total = Math.max(2, settings.recordSeconds() * 20 / settings.sampleTicks() + 1);
        var header = new StringBuilder("{\"format\":\"shadowbox-server-recording\",\"version\":1,\"dimension\":\"")
            .append(settings.dimension()).append("\",\"corners\":[");
        for (int i = 0; i < settings.corners().size(); i++) {
            var c = settings.corners().get(i);
            header.append(i == 0 ? "" : ",").append("{\"x\":").append(c.x()).append(",\"z\":").append(c.z()).append('}');
        }
        header.append("],\"minY\":").append(settings.minY()).append(",\"maxY\":").append(settings.maxY())
            .append(",\"sampleTicks\":").append(settings.sampleTicks()).append(",\"startTick\":").append(startTick)
            .append(",\"observers\":").append(observers.size()).append(",\"observerHeight\":").append(settings.observerHeight())
            .append(",\"walker\":").append(walker == null ? "null" : "\"" + walker.getStringUUID() + "\"")
            .append(",\"walkerRadius\":").append(settings.walkerRadius())
            .append(",\"minecraft\":\"").append(net.minecraft.SharedConstants.getCurrentVersion().name())
            .append("\",\"dayTime\":").append(level.getDayTime()).append("}\n");
        out.write(header.toString());
        phase = Phase.RECORDING;
        System.out.println("[Shadowbox] recording " + settings.recordSeconds() + " s, a sample every "
            + settings.sampleTicks() + " ticks, into " + world.resolve(FILE));
    }

    /** What an entity carries or shows, which its type alone does not say: an item, a block, an orb's value. */
    private static String kind(Entity entity) {
        if (entity instanceof net.minecraft.world.entity.item.ItemEntity item)
            return BuiltInRegistries.ITEM.getKey(item.getItem().getItem()).toString();
        if (entity instanceof net.minecraft.world.entity.decoration.ItemFrame frame)
            return BuiltInRegistries.ITEM.getKey(frame.getItem().getItem()).toString();
        if (entity instanceof net.minecraft.world.entity.item.FallingBlockEntity falling)
            return BuiltInRegistries.BLOCK.getKey(falling.getBlockState().getBlock()).toString();
        if (entity instanceof net.minecraft.world.entity.vehicle.AbstractMinecart cart)
            return BuiltInRegistries.BLOCK.getKey(cart.getDisplayBlockState().getBlock()).toString();
        if (entity instanceof net.minecraft.world.entity.ExperienceOrb orb) return Integer.toString(orb.getValue());
        return null;
    }

    private static void sample(ServerLevel level, List<ChunkPos> chunks, Area area) throws IOException {
        var line = new StringBuilder(4096).append("{\"t\":").append(level.getGameTime());
        // Entities: those that appeared or changed since the last sample, then those that went away.
        var seen = new HashSet<UUID>();
        var changed = new StringBuilder();
        var targets = new StringBuilder();
        for (Entity entity : level.getAllEntities()) {
            if (entity instanceof ServerPlayer player && !(player instanceof ObserverPlayer o && o.walker)) continue;
            if (!entity.isAlive() || !area.within(entity.blockPosition())) continue;
            seen.add(entity.getUUID());
            // Bodies turn on their own (yBodyRot) and heads look about (yHeadRot): both are what the game draws.
            float body = entity instanceof LivingEntity living ? living.yBodyRot : entity.getYRot();
            double[] now = {round(entity.getX()), round(entity.getY()), round(entity.getZ()), round(body),
                round(entity.getXRot()), round(entity.getBbWidth()), round(entity.getBbHeight()), round(entity.getYHeadRot())};
            if (walker != null && entity instanceof Mob mob && mob.getTarget() == walker)
                targets.append(targets.isEmpty() ? "" : ",").append('"').append(entity.getStringUUID()).append('"');
            var before = lastEntities.put(entity.getUUID(), now);
            String kind = kind(entity);
            var kindBefore = kind == null ? lastKinds.remove(entity.getUUID()) : lastKinds.put(entity.getUUID(), kind);
            if (before != null && java.util.Arrays.equals(before, now) && java.util.Objects.equals(kindBefore, kind)) continue;
            changed.append(changed.isEmpty() ? "" : ",").append("[\"").append(entity.getStringUUID()).append("\",\"")
                .append(entity == walker ? "minecraft:player" : BuiltInRegistries.ENTITY_TYPE.getKey(entity.getType()).toString()).append('"');
            for (double v : now) changed.append(',').append(number(v));
            if (kind != null) changed.append(",\"").append(kind).append('"');
            changed.append(']');
        }
        var gone = new StringBuilder();
        for (var it = lastEntities.keySet().iterator(); it.hasNext(); ) {
            var uuid = it.next();
            if (seen.contains(uuid)) continue;
            it.remove();
            lastKinds.remove(uuid);
            gone.append(gone.isEmpty() ? "" : ",").append('"').append(uuid).append('"');
        }
        if (!changed.isEmpty()) line.append(",\"e\":[").append(changed).append(']');
        if (!gone.isEmpty()) line.append(",\"g\":[").append(gone).append(']');
        // Mobs that have the walker as their target this sample (zombies chasing, skeletons aiming…).
        if (!targets.isEmpty()) line.append(",\"tg\":[").append(targets).append(']');

        // Liquids: cells whose liquid changed, and the liquid cells next to them (their height and flow follow).
        var fluids = new Long2ObjectOpenHashMap<FluidState>(Math.max(16, lastFluids.size()));
        var pos = new BlockPos.MutableBlockPos();
        for (var chunkPos : chunks) {
            LevelChunk chunk = level.getChunkSource().getChunkNow(chunkPos.x, chunkPos.z);
            if (chunk == null) continue;
            int x0 = chunkPos.getMinBlockX(), z0 = chunkPos.getMinBlockZ();
            for (int i = 0; i < chunk.getSectionsCount(); i++) {
                var section = chunk.getSection(i);
                if (!section.maybeHas(state -> !state.getFluidState().isEmpty())) continue;
                int y0 = chunk.getSectionYFromSectionIndex(i) * 16;
                for (int y = 0; y < 16; y++) for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++) {
                    var fluid = section.getFluidState(x, y, z);
                    if (fluid.isEmpty()) continue;
                    pos.set(x0 + x, y0 + y, z0 + z);
                    if (area.within(pos)) fluids.put(pos.asLong(), fluid);
                }
            }
        }
        var touched = new LongOpenHashSet();
        var removed = new StringBuilder();
        for (var entry : fluids.long2ObjectEntrySet())
            if (lastFluids.get(entry.getLongKey()) != entry.getValue()) touched.add(entry.getLongKey());
        for (var entry : lastFluids.long2ObjectEntrySet()) {
            long key = entry.getLongKey();
            if (fluids.containsKey(key)) continue;
            touched.add(key);
            removed.append(removed.isEmpty() ? "" : ",").append('[').append(BlockPos.getX(key)).append(',')
                .append(BlockPos.getY(key)).append(',').append(BlockPos.getZ(key)).append(']');
        }
        var write = new LongOpenHashSet();
        for (long key : touched) {
            if (fluids.containsKey(key)) write.add(key);
            for (var d : Direction.values()) {
                long next = BlockPos.offset(key, d);
                if (fluids.containsKey(next)) write.add(next);
            }
        }
        var cells = new StringBuilder();
        for (long key : write) {
            var fluid = fluids.get(key);
            pos.set(BlockPos.getX(key), BlockPos.getY(key), BlockPos.getZ(key));
            cells.append(cells.isEmpty() ? "" : ",").append('[').append(pos.getX()).append(',').append(pos.getY()).append(',')
                .append(pos.getZ()).append(",\"").append(BuiltInRegistries.FLUID.getKey(fluid.getType())).append("\",")
                .append(number(round(fluid.getHeight(level, pos)))).append(',').append(fluid.getAmount()).append(',')
                .append(fluid.isSource());
            if (neighborsLoaded(level, pos)) {
                var flow = fluid.getFlow(level, pos);
                cells.append(',').append(number(round(flow.x))).append(',').append(number(round(flow.y))).append(',')
                    .append(number(round(flow.z)));
            } else cells.append(",0,0,0");
            cells.append(']');
        }
        lastFluids = fluids;
        if (!cells.isEmpty()) line.append(",\"f\":[").append(cells).append(']');
        if (!removed.isEmpty()) line.append(",\"fg\":[").append(removed).append(']');
        out.write(line.append("}\n").toString());
        samples++;
    }

    private static boolean neighborsLoaded(ServerLevel level, BlockPos pos) {
        var source = level.getChunkSource();
        int cx = pos.getX() >> 4, cz = pos.getZ() >> 4, x = pos.getX() & 15, z = pos.getZ() & 15;
        return (x != 0 || source.getChunkNow(cx - 1, cz) != null) && (x != 15 || source.getChunkNow(cx + 1, cz) != null)
            && (z != 0 || source.getChunkNow(cx, cz - 1) != null) && (z != 15 || source.getChunkNow(cx, cz + 1) != null);
    }

    private static void finish(ServerLevel level, Path world, ServerObservation.Settings settings) throws IOException {
        out.close();
        out = null;
        Files.move(partial, world.resolve(FILE), StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE);
        for (var player : observers) level.removePlayerImmediately(player, Entity.RemovalReason.DISCARDED);
        observers.clear();
        if (walker != null) level.removePlayerImmediately(walker, Entity.RemovalReason.DISCARDED);
        walker = null;
        phase = Phase.DONE;
        System.out.println("[Shadowbox] recording finished: " + samples + " samples, " + world.resolve(FILE));
        if (settings.stopWhenDone()) level.getServer().halt(false);
    }

    /** Called when the recorder fails: keep what was written, readable up to the last full line. */
    static void abort() {
        try { if (out != null) out.close(); } catch (IOException ignored) { }
        out = null;
        phase = Phase.DONE;
    }

    private static double round(double v) { return Math.round(v * 1000) / 1000d; }

    private static String number(double v) {
        return v == Math.rint(v) && Math.abs(v) < 1e15 ? Long.toString((long)v) : String.format(Locale.ROOT, "%.3f", v)
            .replaceAll("0+$", "");
    }
}
