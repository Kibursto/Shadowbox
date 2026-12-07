package dev.shadowbox.recorder;

import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import net.minecraft.core.BlockPos;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.entity.Entity;
import net.minecraft.world.entity.item.FallingBlockEntity;
import net.minecraft.world.entity.item.ItemEntity;
import net.minecraft.world.entity.item.PrimedTnt;
import net.minecraft.world.entity.player.Player;
import net.minecraft.world.level.block.state.BlockState;
import net.minecraft.world.level.block.state.properties.Property;
import net.minecraft.world.phys.AABB;

import java.io.BufferedWriter;
import java.io.IOException;
import java.io.UncheckedIOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

/** One recording: diffs the box against the previous tick in memory and appends one JSON line per tick. */
final class Recording {
    /** Something animated that is not a plain world entity (for example the Epic Fight demo bot). */
    interface Actor {
        void tick();
        JsonObject snapshot(boolean first);
        boolean finished();
    }

    private static final int MAX_VOLUME = 4_000_000;
    final Path output;
    final List<Actor> actors = new ArrayList<>();
    /** Stops after this many ticks when positive; otherwise when every actor has finished. */
    int stopAfterTicks;
    private final ServerLevel level;
    private final BlockPos min, max;
    private final BufferedWriter writer;
    private final Map<Long, String> previous = new HashMap<>();
    private final Map<BlockState, String> names = new HashMap<>();
    private int frame;
    private String pendingNote;

    Recording(ServerLevel level, BlockPos a, BlockPos b, Path output) throws IOException {
        this.level = level;
        min = new BlockPos(Math.min(a.getX(), b.getX()), Math.min(a.getY(), b.getY()), Math.min(a.getZ(), b.getZ()));
        max = new BlockPos(Math.max(a.getX(), b.getX()), Math.max(a.getY(), b.getY()), Math.max(a.getZ(), b.getZ()));
        long volume = (long) (max.getX() - min.getX() + 1) * (max.getY() - min.getY() + 1) * (max.getZ() - min.getZ() + 1);
        if (volume > MAX_VOLUME) throw new IllegalArgumentException("Box too large (" + volume + " blocks, limit " + MAX_VOLUME + ").");
        for (int cx = min.getX() >> 4; cx <= max.getX() >> 4; cx++)
            for (int cz = min.getZ() >> 4; cz <= max.getZ() >> 4; cz++) level.setChunkForced(cx, cz, true);
        this.output = output.toAbsolutePath();
        if (this.output.getParent() != null) Files.createDirectories(this.output.getParent());
        writer = Files.newBufferedWriter(this.output, StandardCharsets.UTF_8);
    }

    int frames() { return frame; }

    void note(String text) { pendingNote = text; }

    boolean finished() {
        if (stopAfterTicks > 0) return frame >= stopAfterTicks;
        return !actors.isEmpty() && actors.stream().allMatch(Actor::finished);
    }

    void tick() {
        for (Actor actor : actors) actor.tick();
        boolean first = frame == 0;
        JsonObject line = new JsonObject();
        line.addProperty("frame", frame);
        line.addProperty("tick", level.getGameTime());
        line.add("changes", changes(first));
        line.add("entities", entities());
        if (!actors.isEmpty()) {
            JsonArray list = new JsonArray();
            for (Actor actor : actors) list.add(actor.snapshot(first));
            line.add("actors", list);
        }
        if (first) {
            line.addProperty("recorder", "shadowbox_recorder 0.1.0 (method 3, server memory)");
            JsonArray box = new JsonArray();
            for (int v : new int[]{min.getX(), min.getY(), min.getZ(), max.getX(), max.getY(), max.getZ()}) box.add(v);
            line.add("box", box);
        }
        if (pendingNote != null) { line.addProperty("note", pendingNote); pendingNote = null; }
        try {
            writer.write(line.toString());
            writer.newLine();
        } catch (IOException e) { throw new UncheckedIOException(e); }
        frame++;
    }

    private JsonArray changes(boolean full) {
        JsonArray changes = new JsonArray();
        BlockPos.MutableBlockPos pos = new BlockPos.MutableBlockPos();
        for (int x = min.getX(); x <= max.getX(); x++)
            for (int y = min.getY(); y <= max.getY(); y++)
                for (int z = min.getZ(); z <= max.getZ(); z++) {
                    BlockState state = level.getBlockState(pos.set(x, y, z));
                    long key = pos.asLong();
                    String name = state.isAir() ? null : names.computeIfAbsent(state, Recording::name);
                    String old = previous.get(key);
                    if (name == null) {
                        if (old != null) { previous.remove(key); changes.add(change(x, y, z, "minecraft:air")); }
                    } else if (full || !name.equals(old)) {
                        previous.put(key, name);
                        changes.add(change(x, y, z, name));
                    }
                }
        return changes;
    }

    private static JsonArray change(int x, int y, int z, String state) {
        JsonArray c = new JsonArray();
        c.add(x); c.add(y); c.add(z); c.add(state);
        return c;
    }

    private static String name(BlockState state) {
        StringBuilder text = new StringBuilder(BuiltInRegistries.BLOCK.getKey(state.getBlock()).toString());
        if (!state.getValues().isEmpty()) {
            text.append('[');
            boolean comma = false;
            for (Map.Entry<Property<?>, Comparable<?>> e : state.getValues().entrySet()) {
                if (comma) text.append(',');
                comma = true;
                text.append(e.getKey().getName()).append('=').append(value(e.getKey(), e.getValue()));
            }
            text.append(']');
        }
        return text.toString();
    }

    @SuppressWarnings("unchecked")
    private static <T extends Comparable<T>> String value(Property<T> property, Comparable<?> value) {
        return property.getName((T) value);
    }

    private JsonArray entities() {
        JsonArray list = new JsonArray();
        AABB box = new AABB(min.getX(), min.getY(), min.getZ(), max.getX() + 1, max.getY() + 1, max.getZ() + 1);
        for (Entity e : level.getEntities((Entity) null, box, e -> !(e instanceof Player))) {
            JsonObject o = new JsonObject();
            o.addProperty("id", BuiltInRegistries.ENTITY_TYPE.getKey(e.getType()).toString());
            o.addProperty("uuid", e.getUUID().toString());
            o.addProperty("x", round(e.getX()));
            o.addProperty("y", round(e.getY()));
            o.addProperty("z", round(e.getZ()));
            o.addProperty("yaw", round(e.getYRot()));
            if (e instanceof ItemEntity item) o.addProperty("item", BuiltInRegistries.ITEM.getKey(item.getItem().getItem()).toString());
            if (e instanceof FallingBlockEntity block) o.addProperty("item", name(block.getBlockState()));
            if (e instanceof PrimedTnt tnt) o.addProperty("fuse", tnt.getFuse());
            list.add(o);
        }
        return list;
    }

    static double round(double v) { return Math.round(v * 1000.0) / 1000.0; }

    void close() {
        try { writer.close(); } catch (IOException e) { ShadowboxRecorder.LOG.error("Cannot close {}", output, e); }
        for (int cx = min.getX() >> 4; cx <= max.getX() >> 4; cx++)
            for (int cz = min.getZ() >> 4; cz <= max.getZ() >> 4; cz++) level.setChunkForced(cx, cz, false);
    }
}
