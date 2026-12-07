package dev.shadowbox.recorder;

import com.mojang.brigadier.arguments.LongArgumentType;
import com.mojang.brigadier.arguments.StringArgumentType;
import com.mojang.brigadier.context.CommandContext;
import net.minecraft.commands.CommandSourceStack;
import net.minecraft.commands.Commands;
import net.minecraft.commands.arguments.coordinates.BlockPosArgument;
import net.minecraft.commands.arguments.coordinates.Vec3Argument;
import net.minecraft.core.BlockPos;
import net.minecraft.network.chat.Component;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.phys.Vec3;
import net.minecraftforge.common.MinecraftForge;
import net.minecraftforge.event.RegisterCommandsEvent;
import net.minecraftforge.event.TickEvent;
import net.minecraftforge.event.server.ServerStartedEvent;
import net.minecraftforge.event.server.ServerStoppingEvent;
import net.minecraftforge.fml.ModList;
import net.minecraftforge.fml.common.Mod;
import net.minecraftforge.fml.javafmlmod.FMLJavaModLoadingContext;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.io.IOException;
import java.io.Reader;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.Properties;

/**
 * Method 3 recorder: runs inside a (dedicated, headless) server and writes what happens in a box every tick straight
 * from server memory, without saving the world or reading region files. Output lines use the same JSONL frame format
 * as tools/Shadowbox.MachineRecorder (frame, tick, changes, entities, note) plus "actors" for animated bots.
 *
 * <p>Driven either by commands ({@code /shadowboxrec ...}) or, for one-click use from Shadowbox, by a {@code shadowbox-recorder.properties}
 * file in the server folder that is executed as soon as the server has started.</p>
 */
@Mod(ShadowboxRecorder.MOD_ID)
public final class ShadowboxRecorder {
    public static final String MOD_ID = "shadowbox_recorder";
    static final Logger LOG = LoggerFactory.getLogger("ShadowboxRecorder");
    static Recording active;
    static boolean stopServerWhenDone;

    public ShadowboxRecorder() {
        MinecraftForge.EVENT_BUS.addListener(ShadowboxRecorder::commands);
        MinecraftForge.EVENT_BUS.addListener(ShadowboxRecorder::tick);
        MinecraftForge.EVENT_BUS.addListener(ShadowboxRecorder::started);
        MinecraftForge.EVENT_BUS.addListener(ShadowboxRecorder::stopping);
        if (epicFight()) EpicFightBot.registerPatch(FMLJavaModLoadingContext.get().getModEventBus());
    }

    static boolean epicFight() { return ModList.get().isLoaded("epicfight"); }

    private static void tick(TickEvent.ServerTickEvent event) {
        if (event.phase != TickEvent.Phase.END || active == null) return;
        try {
            active.tick();
            if (active.finished()) finish(event.getServer());
        } catch (Exception e) {
            LOG.error("Recording failed; stopping it.", e);
            finish(event.getServer());
        }
    }

    private static void finish(MinecraftServer server) {
        if (active == null) return;
        Recording done = active;
        active = null;
        done.close();
        LOG.info("[Shadowbox] Recording saved: {} ({} frames)", done.output, done.frames());
        if (stopServerWhenDone) server.halt(false);
    }

    private static void stopping(ServerStoppingEvent event) {
        if (active != null) { active.close(); active = null; }
    }

    /** Runs shadowbox-recorder.properties (written by Shadowbox) once the server is ready. */
    private static void started(ServerStartedEvent event) {
        Path script = Path.of("shadowbox-recorder.properties");
        if (!Files.isRegularFile(script)) return;
        Properties p = new Properties();
        try (Reader reader = Files.newBufferedReader(script, StandardCharsets.UTF_8)) { p.load(reader); }
        catch (IOException e) { LOG.error("Cannot read {}", script, e); return; }
        MinecraftServer server = event.getServer();
        if (p.containsKey("dumpCombos")) {
            try { EpicFightBot.dumpCombos(server.overworld(), p.getProperty("dumpCombos"), Path.of("shadowbox-recordings", "combos.txt")); }
            catch (Exception e) { LOG.error("[Shadowbox] Cannot dump combo trees", e); }
            if (!p.containsKey("box")) { server.halt(false); return; }
        }
        try {
            ServerLevel level = server.overworld();
            int[] b = ints(p.getProperty("box"), 6);
            Recording recording = new Recording(level, new BlockPos(b[0], b[1], b[2]), new BlockPos(b[3], b[4], b[5]),
                    Path.of(p.getProperty("output", "shadowbox-recordings/recording.jsonl")));
            stopServerWhenDone = Boolean.parseBoolean(p.getProperty("stopServer", "true"));
            if (p.containsKey("bot")) {
                double[] at = doubles(p.getProperty("bot"));
                spawnBot(recording, level, new Vec3(at[0], at[1], at[2]), Float.parseFloat(p.getProperty("yaw", "180")),
                        p.getProperty("weapon", "random"), Long.parseLong(p.getProperty("seed", Long.toString(System.nanoTime()))),
                        "moves".equals(p.getProperty("demo")));
            }
            recording.stopAfterTicks = Integer.parseInt(p.getProperty("ticks", recording.actors.isEmpty() ? "200" : "0"));
            active = recording;
            LOG.info("[Shadowbox] Auto recording started: {}", recording.output);
        } catch (Exception e) {
            LOG.error("[Shadowbox] shadowbox-recorder.properties is invalid", e);
            if (Boolean.parseBoolean(p.getProperty("stopServer", "true"))) server.halt(false);
        }
    }

    static void spawnBot(Recording recording, ServerLevel level, Vec3 at, float yaw, String weapon, long seed) {
        spawnBot(recording, level, at, yaw, weapon, seed, false);
    }

    static void spawnBot(Recording recording, ServerLevel level, Vec3 at, float yaw, String weapon, long seed, boolean moves) {
        if (!epicFight()) throw new IllegalStateException("Epic Fight is not installed on this server.");
        EpicFightBot bot = EpicFightBot.spawn(level, at, yaw, weapon, seed, moves);
        recording.actors.add(bot);
        recording.note("假人演示：" + bot.weaponId() + "（" + bot.category() + "）");
    }

    private static void commands(RegisterCommandsEvent event) {
        event.getDispatcher().register(Commands.literal("shadowboxrec").requires(s -> s.hasPermission(2))
                .then(Commands.literal("start")
                        .then(Commands.argument("name", StringArgumentType.word())
                                .then(Commands.argument("from", BlockPosArgument.blockPos())
                                        .then(Commands.argument("to", BlockPosArgument.blockPos()).executes(ShadowboxRecorder::start)))))
                .then(Commands.literal("stop").executes(c -> {
                    if (active == null) return fail(c, "No recording is running.");
                    finish(c.getSource().getServer());
                    return 1;
                }))
                .then(Commands.literal("note").then(Commands.argument("text", StringArgumentType.greedyString()).executes(c -> {
                    if (active == null) return fail(c, "No recording is running.");
                    active.note(StringArgumentType.getString(c, "text"));
                    return 1;
                })))
                .then(Commands.literal("bot").then(Commands.argument("pos", Vec3Argument.vec3())
                        .executes(c -> bot(c, "random", System.nanoTime()))
                        .then(Commands.argument("weapon", StringArgumentType.string())
                                .executes(c -> bot(c, StringArgumentType.getString(c, "weapon"), System.nanoTime()))
                                .then(Commands.argument("seed", LongArgumentType.longArg())
                                        .executes(c -> bot(c, StringArgumentType.getString(c, "weapon"), LongArgumentType.getLong(c, "seed"))))))));
    }

    private static int start(CommandContext<CommandSourceStack> c) {
        if (active != null) return fail(c, "A recording is already running.");
        String name = StringArgumentType.getString(c, "name");
        if (!name.matches("[A-Za-z0-9_-]{1,64}")) return fail(c, "Name may only use letters, digits, - and _.");
        try {
            active = new Recording(c.getSource().getLevel(), BlockPosArgument.getLoadedBlockPos(c, "from"),
                    BlockPosArgument.getLoadedBlockPos(c, "to"), Path.of("shadowbox-recordings", name + ".jsonl"));
            stopServerWhenDone = false;
            c.getSource().sendSuccess(() -> Component.literal("[Shadowbox] Recording to " + active.output), true);
            return 1;
        } catch (Exception e) { return fail(c, e.getMessage()); }
    }

    private static int bot(CommandContext<CommandSourceStack> c, String weapon, long seed) {
        if (active == null) return fail(c, "Start a recording first (/shadowboxrec start ...).");
        try {
            spawnBot(active, c.getSource().getLevel(), Vec3Argument.getVec3(c, "pos"), c.getSource().getRotation().y, weapon, seed);
            c.getSource().sendSuccess(() -> Component.literal("[Shadowbox] Bot spawned."), true);
            return 1;
        } catch (Exception e) { return fail(c, e.getMessage()); }
    }

    private static int fail(CommandContext<CommandSourceStack> c, String message) {
        c.getSource().sendFailure(Component.literal("[Shadowbox] " + message));
        return 0;
    }

    private static int[] ints(String text, int count) {
        String[] parts = text.split(",");
        if (parts.length != count) throw new IllegalArgumentException("Expected " + count + " numbers: " + text);
        int[] result = new int[count];
        for (int i = 0; i < count; i++) result[i] = Integer.parseInt(parts[i].trim());
        return result;
    }

    private static double[] doubles(String text) {
        String[] parts = text.split(",");
        if (parts.length != 3) throw new IllegalArgumentException("Expected x,y,z: " + text);
        return new double[]{Double.parseDouble(parts[0].trim()), Double.parseDouble(parts[1].trim()), Double.parseDouble(parts[2].trim())};
    }
}
