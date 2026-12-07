package dev.shadowbox.recorder;

import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import com.mojang.authlib.GameProfile;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.resources.ResourceLocation;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.InteractionHand;
import net.minecraft.world.entity.EntityType;
import net.minecraft.world.item.Item;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.item.ArmorItem;
import net.minecraft.world.item.SwordItem;
import net.minecraft.world.phys.Vec3;
import net.minecraftforge.common.MinecraftForge;
import net.minecraftforge.common.util.FakePlayer;
import net.minecraftforge.eventbus.api.IEventBus;
import net.minecraftforge.fml.ModList;
import net.minecraftforge.event.entity.EntityJoinLevelEvent;
import net.minecraftforge.event.entity.living.LivingEvent;
import com.google.gson.JsonElement;
import yesman.epicfight.api.animation.AnimationClip;
import yesman.epicfight.api.animation.AnimationManager;
import yesman.epicfight.api.animation.AnimationPlayer;
import yesman.epicfight.api.animation.Joint;
import yesman.epicfight.api.animation.TransformSheet;
import yesman.epicfight.api.animation.property.AnimationProperty.ActionAnimationProperty;
import yesman.epicfight.api.animation.types.DynamicAnimation;
import yesman.epicfight.api.asset.JsonAssetLoader;
import yesman.epicfight.api.animation.LivingMotions;
import yesman.epicfight.api.animation.Pose;
import yesman.epicfight.api.animation.types.ActionAnimation;
import yesman.epicfight.api.animation.types.AttackAnimation;
import yesman.epicfight.api.animation.types.StaticAnimation;
import yesman.epicfight.api.asset.AssetAccessor;
import yesman.epicfight.api.forgeevent.EntityPatchRegistryEvent;
import yesman.epicfight.api.model.Armature;
import yesman.epicfight.api.utils.math.OpenMatrix4f;
import yesman.epicfight.gameasset.Animations;
import yesman.epicfight.model.armature.types.ToolHolderArmature;
import yesman.epicfight.world.capabilities.EpicFightCapabilities;
import yesman.epicfight.world.capabilities.entitypatch.player.ServerPlayerPatch;
import yesman.epicfight.world.capabilities.item.CapabilityItem;

import java.lang.reflect.Field;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.Set;
import java.util.List;
import java.util.Random;
import java.util.UUID;

/**
 * A server-side fake player that holds an Epic Fight weapon and performs that weapon's real attack animations
 * (its auto-attack combo twice, then its dash attack). Nothing is re-implemented: Epic Fight's own server animator
 * runs the animations, and every tick the bot's final skinning matrices are taken from Epic Fight's armature.
 */
final class EpicFightBot implements Recording.Actor {
    private static final GameProfile PROFILE = new GameProfile(UUID.nameUUIDFromBytes("shadowbox-demo-bot".getBytes()), "Shadowbox_Bot");

    /**
     * One scripted step: an animation to play, held for at least {@code minTicks}; or, for combo-tree weapons, a key
     * ({@code key} 1 = attack, 2 = second attack key) pressed {@code presses} times about three times a second.
     */
    private record Step(AssetAccessor<? extends StaticAnimation> animation, boolean attack, int minTicks, String label, int[] keys, int stance) {
        Step(AssetAccessor<? extends StaticAnimation> animation, boolean attack, int minTicks, String label) { this(animation, attack, minTicks, label, null, 0); }
        /** Keys (1–4, or 13 for keys 1 and 3 together) pressed in turn; stance 1 = sprinting, 2 = jump first. */
        static Step keys(String label, int stance, int... keys) { return new Step(null, false, 0, label, keys, stance); }
    }

    static final int SPRINT = 1, JUMP = 2;
    /** Stance for a guard move: once it plays, a hit comes from the front; later keys wait for the parry to land. */
    static final int PARRY = 3;

    /** Only the demo bot uses this player class, so other mods' fake players keep Epic Fight's normal patch. */
    static final class BotPlayer extends FakePlayer {
        BotPlayer(ServerLevel level, GameProfile profile) { super(level, profile); }
        /** Fake players ignore every hit; while true the bot can be attacked (for guard and parry moves). */
        boolean acceptHits;
        @Override
        public boolean isInvulnerableTo(net.minecraft.world.damagesource.DamageSource source) {
            return !acceptHits && super.isInvulnerableTo(source);
        }
    }

    /**
     * Epic Fight moves a player's body during action animations (dash attacks, lunges) on that player's own client.
     * The bot has no client, so its patch applies Epic Fight's same root-motion code on the server instead.
     */
    static final class BotPatch extends ServerPlayerPatch {
        @Override
        public boolean shouldMoveOnCurrentSide(ActionAnimation animation) { return true; }
    }

    static void registerPatch(IEventBus modBus) {
        modBus.addListener((EntityPatchRegistryEvent event) -> {
            var players = event.getTypeEntry().get(EntityType.PLAYER);
            event.getTypeEntry().put(EntityType.PLAYER, entity -> entity instanceof BotPlayer ? BotPatch::new : players.apply(entity));
        });
    }

    private final FakePlayer bot;
    private final ServerPlayerPatch patch;
    private final String weaponId;
    private final String category;
    private String offhand;
    private final List<Step> steps = new ArrayList<>();
    private int step = -1, ticksInStep, totalTicks;
    private boolean reserved;
    private Vec3 start = Vec3.ZERO;
    private int pressed, sincePress;
    private boolean parried;
    private AssetAccessor<? extends StaticAnimation> idle = Animations.BIPED_IDLE;
    private String driver = "epicfight";
    private String currentLabel = "";

    private EpicFightBot(FakePlayer bot, ServerPlayerPatch patch, String weaponId, String category) {
        this.bot = bot;
        this.patch = patch;
        this.weaponId = weaponId;
        this.category = category;
    }

    String weaponId() { return weaponId; }
    String category() { return category; }
    String driver() { return driver; }

    static EpicFightBot spawn(ServerLevel level, Vec3 at, float yaw, String weapon, long seed) { return spawn(level, at, yaw, weapon, seed, false); }

    /** @param moves demonstrate the weapon's move list (special keys, sprinting and air moves) instead of plain combos */
    static EpicFightBot spawn(ServerLevel level, Vec3 at, float yaw, String weapon, long seed, boolean moves) {
        FakePlayer bot = new BotPlayer(level, PROFILE);
        bot.moveTo(at.x, at.y, at.z, yaw, 0);
        bot.setYHeadRot(yaw);
        bot.yBodyRot = yaw;
        bot.setInvulnerable(true);
        ServerPlayerPatch patch = EpicFightCapabilities.getEntityPatch(bot, ServerPlayerPatch.class);
        if (patch == null) throw new IllegalStateException("Epic Fight did not attach a player patch to the bot.");

        ItemStack stack = pick(bot, patch, weapon, new Random(seed), moves);
        bot.setItemInHand(InteractionHand.MAIN_HAND, stack);
        CapabilityItem cap = EpicFightCapabilities.getItemStackCapability(stack);
        // Dual-wield weapons change Epic Fight's style when the same weapon is also in the off hand; keep it there then.
        var alone = cap.getStyle(patch);
        bot.setItemInHand(InteractionHand.OFF_HAND, stack.copy());
        boolean dual = cap.getStyle(patch) != alone;
        if (!dual) bot.setItemInHand(InteractionHand.OFF_HAND, ItemStack.EMPTY);
        patch.onJoinWorld(bot, new EntityJoinLevelEvent(bot, level));
        // Normally done when the held item changes; gives the weapon its innate skill (and combo tree, if any).
        cap.changeWeaponInnateSkill(patch, stack);
        String id = BuiltInRegistries.ITEM.getKey(stack.getItem()).toString();
        EpicFightBot result = new EpicFightBot(bot, patch, id, cap.getWeaponCategory().toString().toLowerCase());
        result.offhand = dual ? id : null;
        result.start = at;
        result.script(cap, moves);
        bot.setOnGround(!level.noCollision(bot, bot.getBoundingBox().move(0, -0.05, 0)));
        patch.getAnimator().playAnimationInstantly(result.steps.get(0).animation);   // start in the idle pose
        // Let the body turn to the requested yaw (Epic Fight turns at most 45 degrees per tick) before recording.
        for (int i = 0; i < 5; i++) { bot.tickCount++; MinecraftForge.EVENT_BUS.post(new LivingEvent.LivingTickEvent(bot)); }
        ShadowboxRecorder.LOG.info("[Shadowbox] Bot holds {} ({}{}), {} steps driven by {}", id, result.category, dual ? ", dual-wield" : "",
                result.steps.size(), result.driver);
        return result;
    }

    /**
     * "random" picks any Epic Fight weapon with an attack combo; "random:efn" (or "random:efn,epicfight") picks from
     * the items of the listed mods instead, for example Epic Fight add-ons such as Nightfall. Anything else is an item id.
     */
    private static ItemStack pick(FakePlayer bot, ServerPlayerPatch patch, String weapon, Random random, boolean moves) {
        if (!weapon.equals("random") && !weapon.startsWith("random:")) {
            Item item = BuiltInRegistries.ITEM.getOptional(ResourceLocation.tryParse(weapon))
                    .orElseThrow(() -> new IllegalArgumentException("Unknown item " + weapon));
            ItemStack stack = new ItemStack(item);
            if (combo(bot, patch, stack) == null) throw new IllegalArgumentException(weapon + " has no Epic Fight attack combo.");
            return stack;
        }
        List<ItemStack> weapons = pool(bot, patch, weapon);
        if (moves && ModList.get().isLoaded("invincible")) {
            // Only weapons with a combo tree have a move list beyond the plain combo.
            weapons = weapons.stream().filter(w -> {
                bot.setItemInHand(InteractionHand.MAIN_HAND, w);
                EpicFightCapabilities.getItemStackCapability(w).changeWeaponInnateSkill(patch, w);
                return InvincibleCombo.drives(patch) && InvincibleCombo.has(patch, 3);
            }).toList();
            bot.setItemInHand(InteractionHand.MAIN_HAND, ItemStack.EMPTY);
        }
        if (weapons.isEmpty()) throw new IllegalStateException("No weapons with an Epic Fight combo for " + weapon);
        return weapons.get(random.nextInt(weapons.size()));
    }

    private static List<ItemStack> pool(FakePlayer bot, ServerPlayerPatch patch, String weapon) {
        Set<String> mods = Set.of((weapon.equals("random") ? "epicfight" : weapon.substring("random:".length())).split(","));
        var resources = bot.getServer().getResourceManager();
        List<ItemStack> weapons = new ArrayList<>();
        for (Item item : BuiltInRegistries.ITEM) {
            ResourceLocation key = BuiltInRegistries.ITEM.getKey(item);
            if (!mods.contains(key.getNamespace()) || item instanceof ArmorItem) continue;
            // Epic Fight gives every item at least the bare-hand combo, so ingots and other materials would qualify.
            // A weapon is a sword-type item, or an item its mod declares in data/<mod>/capabilities/weapons/.
            boolean declared = resources.getResource(new ResourceLocation(key.getNamespace(), "capabilities/weapons/" + key.getPath() + ".json")).isPresent();
            if (!declared && !(item instanceof SwordItem)) continue;
            // Items the mod never names (internal forms such as "_e" variants, unfinished items) are not ones a
            // player holds, so they are skipped when the mod ships an English language file.
            if (!named(key, item)) continue;
            ItemStack stack = new ItemStack(item);
            if (combo(bot, patch, stack) != null) weapons.add(stack);
        }
        ShadowboxRecorder.LOG.info("[Shadowbox] Random pool from {}: {}", mods,
                weapons.stream().map(w -> BuiltInRegistries.ITEM.getKey(w.getItem()).getPath()).toList());
        return weapons;
    }

    /** Writes the combo tree of every weapon in the pool (for planning demonstrations of special moves). */
    static void dumpCombos(ServerLevel level, String spec, java.nio.file.Path output) throws java.io.IOException {
        FakePlayer bot = new BotPlayer(level, PROFILE);
        ServerPlayerPatch patch = EpicFightCapabilities.getEntityPatch(bot, ServerPlayerPatch.class);
        patch.onJoinWorld(bot, new EntityJoinLevelEvent(bot, level));
        StringBuilder text = new StringBuilder();
        for (ItemStack stack : pool(bot, patch, spec)) {
            bot.setItemInHand(InteractionHand.MAIN_HAND, stack);
            CapabilityItem cap = EpicFightCapabilities.getItemStackCapability(stack);
            cap.changeWeaponInnateSkill(patch, stack);
            text.append("== ").append(BuiltInRegistries.ITEM.getKey(stack.getItem())).append(" (").append(cap.getWeaponCategory()).append(")\n");
            text.append(ModList.get().isLoaded("invincible") && InvincibleCombo.drives(patch) ? InvincibleCombo.describe(patch) : "(Epic Fight combo list)\n");
        }
        java.nio.file.Files.createDirectories(output.toAbsolutePath().getParent());
        java.nio.file.Files.writeString(output, text);
    }

    private static final java.util.Map<String, com.google.gson.JsonObject> LANG = new java.util.HashMap<>();

    private static boolean named(ResourceLocation key, Item item) {
        var lang = LANG.computeIfAbsent(key.getNamespace(), ns -> {
            var file = ModList.get().getModFileById(ns);
            if (file == null) return null;
            var path = file.getFile().findResource("assets", ns, "lang", "en_us.json");
            try (var reader = java.nio.file.Files.newBufferedReader(path)) {
                return com.google.gson.JsonParser.parseReader(reader).getAsJsonObject();
            } catch (Exception e) { return null; }
        });
        return lang == null || lang.has(item.getDescriptionId());
    }

    private static List<? extends AssetAccessor<? extends AttackAnimation>> combo(FakePlayer bot, ServerPlayerPatch patch, ItemStack stack) {
        CapabilityItem cap = EpicFightCapabilities.getItemStackCapability(stack);
        if (cap == null || cap.isEmpty() || cap.getWeaponCategory() == CapabilityItem.WeaponCategories.NOT_WEAPON) return null;
        ItemStack held = bot.getMainHandItem();
        bot.setItemInHand(InteractionHand.MAIN_HAND, stack);   // the style (one/two-handed) depends on what is held
        try {
            var motions = cap.getAutoAttackMotion(patch);
            return motions != null && motions.size() >= 3 ? motions : null;
        } finally { bot.setItemInHand(InteractionHand.MAIN_HAND, held); }
    }

    private static final Set<StaticAnimation> FULL_CLIPS = new HashSet<>();

    /**
     * On a dedicated server Epic Fight keeps only the joints its weapon colliders need (and no joints at all for idle
     * and other living animations), so the server pose is incomplete. For the few animations the bot plays, load the
     * clip again the way Epic Fight's client loader does (JsonAssetLoader.loadClipForAnimation without the
     * dedicated-server stripping), using Epic Fight's own transform-sheet parser and the animation files in its JAR.
     */
    private static void loadFullClip(AssetAccessor<? extends StaticAnimation> accessor) {
        StaticAnimation animation = accessor.get();
        if (animation == null || animation.isMetaAnimation() || !FULL_CLIPS.add(animation)) return;
        try {
            JsonAssetLoader loader = new JsonAssetLoader(AnimationManager.getAnimationResourceManager(), animation.getLocation());
            com.google.gson.JsonObject root = loader.getRootJson();
            JsonAssetLoader.TransformFormat format = JsonAssetLoader.getAsTransformFormatOrDefault(root, "format");
            Armature armature = animation.getArmature().get();
            AnimationClip clip = new AnimationClip();
            boolean rootJoint = true;
            for (JsonElement element : root.get("animation").getAsJsonArray()) {
                com.google.gson.JsonObject joint = element.getAsJsonObject();
                String name = joint.get("name").getAsString();
                Joint target = armature.searchJointByName(name);
                if (target == null) {
                    if (name.equals(JsonAssetLoader.COORD_BONE)) {
                        if (animation instanceof ActionAnimation)
                            animation.addProperty(ActionAnimationProperty.COORD, JsonAssetLoader.getTransformSheet(joint, new OpenMatrix4f(), true, format));
                        rootJoint = false;
                    }
                    continue;
                }
                TransformSheet sheet = JsonAssetLoader.getTransformSheet(joint, OpenMatrix4f.invert(target.getLocalTransform(), null), rootJoint, format);
                clip.addJointTransform(name, sheet);
                if (clip.getClipTime() < sheet.maxFrameTime()) clip.setClipTime(sheet.maxFrameTime());
                rootJoint = false;
            }
            clip.bakeKeyframes();
            Field field = DynamicAnimation.class.getDeclaredField("animationClip");
            field.setAccessible(true);
            field.set(animation, clip);
        } catch (Exception e) {
            ShadowboxRecorder.LOG.warn("[Shadowbox] Cannot load the full clip of {}; its pose stays partial.", accessor.registryName(), e);
        }
    }

    private void script(CapabilityItem cap, boolean moves) {
        var idleMotion = cap.getLivingMotionModifier(patch, InteractionHand.MAIN_HAND);
        AssetAccessor<? extends StaticAnimation> idle = idleMotion != null && idleMotion.get(LivingMotions.IDLE) != null
                ? idleMotion.get(LivingMotions.IDLE) : Animations.BIPED_IDLE;
        this.idle = idle;
        loadFullClip(idle);
        if (ModList.get().isLoaded("invincible") && InvincibleCombo.drives(patch)) {
            // Combo-tree weapon (Invincible Lib): press keys and let the weapon's own tree pick each move.
            driver = "invincible combo tree";
            InvincibleCombo.animations(patch).forEach(EpicFightBot::loadFullClip);
            steps.add(new Step(idle, false, 30, "待機"));
            if (moves) {
                // A move list: the tree picks each move from the key, the key order and the bot's state.
                List<Step> list = new ArrayList<>(List.of(
                        Step.keys("普攻 X×4", 0, 1, 1, 1, 1),
                        Step.keys("Y 技", 0, 3),
                        Step.keys("X → Y", 0, 1, 3),
                        Step.keys("X → X → Y", 0, 1, 1, 3),
                        Step.keys("跑步中 X", SPRINT, 1),
                        Step.keys("跑步中 Y", SPRINT, 3),
                        Step.keys("跳起 · 空中 X×3", JUMP, 1, 1, 1),
                        Step.keys("跳起 · 空中 Y", JUMP, 3)));
                if (InvincibleCombo.has(patch, 13)) list.add(Step.keys("X+Y 同按", 0, 13));
                if (InvincibleCombo.has(patch, 4)) {
                    list.add(Step.keys("特殊技能 2", 0, 4));
                    // A follow-up granted by a status effect (Crescent Moon: a successful guard charge opens a window).
                    if (InvincibleCombo.hasCondition(patch, "MobEffectCondition"))
                        list.add(Step.keys("特殊技能 2 → 擋下攻擊 → X", PARRY, 4, 1));
                }
                if (InvincibleCombo.hasCondition(patch, "CooldownCondition")) {
                    // A Y move on a long cooldown (Crescent Moon's domain: 30 s) fires once, as for a player; show it
                    // last so the rest of the list is not left empty, and so what it spawns stays out of the way.
                    list.removeIf(m -> java.util.Arrays.stream(m.keys).anyMatch(k -> k == 3 || k == 13));
                    list.add(Step.keys("Y 技", 0, 3));
                }
                for (Step move : list) {
                    steps.add(move);
                    steps.add(new Step(idle, false, 14, "待機"));
                }
            } else {
                for (int round = 0; round < 2; round++) {
                    steps.add(Step.keys("攻擊鍵", 0, 1, 1, 1, 1, 1));
                    steps.add(new Step(idle, false, 16, "待機"));
                }
            }
            steps.add(new Step(idle, false, 14, "待機"));
            return;
        }
        var motions = combo(bot, patch, bot.getMainHandItem());
        if (motions == null) throw new IllegalStateException("Weapon lost its combo.");
        motions.forEach(EpicFightBot::loadFullClip);
        int comboSize = motions.size() - 2;   // Epic Fight lists dash attack and air attack after the combo
        steps.add(new Step(idle, false, 30, "待機"));
        for (int round = 0; round < 2; round++) {
            for (int i = 0; i < comboSize; i++) steps.add(new Step(motions.get(i), true, 6, "連擊 " + (i + 1) + "/" + comboSize));
            steps.add(new Step(idle, false, 16, "待機"));
        }
        steps.add(new Step(motions.get(comboSize), true, 2, "衝刺攻擊"));
        steps.add(new Step(idle, false, 30, "待機"));
    }

    /**
     * One attack from just in front, delivered the way a mob's hit first reaches the player (Forge's player attack event,
     * which Epic Fight turns into its take-damage event), so the weapon's own guard logic decides the result. The
     * attacker is never added to the world, so it is not recorded. Returns true when the hit was blocked.
     */
    private boolean incomingHit() {
        var attacker = EntityType.ZOMBIE.create(bot.serverLevel());
        if (attacker == null) return false;
        Vec3 front = bot.position().add(bot.getLookAngle().multiply(1, 0, 1).normalize().scale(1.5));
        attacker.moveTo(front.x, bot.getY(), front.z, bot.getYRot() + 180, 0);
        boolean landed;
        BotPlayer target = bot instanceof BotPlayer b ? b : null;
        if (target != null) target.acceptHits = true;
        try {
            landed = net.minecraftforge.common.ForgeHooks.onPlayerAttack(bot, yesman.epicfight.world.damagesource.EpicFightDamageSources.mobAttack(attacker), 2.0F);
        } finally {
            if (target != null) target.acceptHits = false;
        }
        boolean blocked = !landed;
        ShadowboxRecorder.LOG.info("[Shadowbox] Incoming hit during {} (phase {}): {}", patch.getAnimator().getPlayerFor(null).getRealAnimation().registryName(),
                patch.getEntityState().getLevel(), blocked ? "blocked" : "not blocked");
        return blocked;
    }

    @Override
    public void tick() {
        if (finished()) return;
        Step current = step >= 0 ? steps.get(step) : null;
        AnimationPlayer player = patch.getAnimator().getPlayerFor(null);
        boolean advance;
        if (current == null) advance = true;
        else if (current.keys != null) {
            // The hit comes while the guard move itself (not its lead-in) is in its wind-up or active phase.
            int phase = patch.getEntityState().getLevel();
            if (current.stance == PARRY && pressed == 1 && !parried && ticksInStep > 3 && phase >= 1 && phase <= 2
                    && player.getRealAnimation().get() != idle.get() && !player.getAnimation().get().isLinkAnimation()) {
                parried = incomingHit();
                if (parried) sincePress = 4;   // follow up promptly: the window it opens is short
            }
            boolean waiting = current.stance == PARRY && pressed >= 1 && !parried && ticksInStep < 60;
            if (pressed < current.keys.length && sincePress >= 7 && !waiting) {
                InvincibleCombo.press(patch, current.keys[pressed]);
                pressed++;
                sincePress = 0;
            }
            boolean busy = !player.isEnd() && player.getRealAnimation().get() != idle.get()
                    && player.getRealAnimation().get() != Animations.EMPTY_ANIMATION.get();
            advance = (pressed >= current.keys.length && sincePress >= 7 && !busy && bot.onGround()) || ticksInStep > 200;
            if (advance) bot.setSprinting(false);
        } else if (current.attack) {
            boolean ended = player.isEnd() || player.getRealAnimation().get() != current.animation.get();
            boolean nextIsAttack = step + 1 < steps.size() && steps.get(step + 1).attack;
            // Like a player clicking about three times a second: the next hit starts once Epic Fight allows a basic attack.
            advance = ended || (nextIsAttack && ticksInStep >= current.minTicks && patch.getEntityState().canBasicAttack());
        } else advance = ticksInStep >= current.minTicks;
        if (advance) {
            step++;
            ticksInStep = 0;
            if (step >= steps.size()) return;
            Step next = steps.get(step);
            currentLabel = next.label;
            // Already playing when Epic Fight switched to it from the queue below.
            boolean playing = next.animation == null || !player.isEnd() && player.getRealAnimation().get() == next.animation.get();
            pressed = 0;
            sincePress = 99;
            if (next.keys != null) {
                // Start each move from the top of the tree and from the starting spot (so a long move list stays in a
                // small area), in the requested state.
                InvincibleCombo.reset(patch);
                InvincibleCombo.prepare(patch);
                parried = false;
                bot.moveTo(start.x, start.y, start.z, bot.getYRot(), 0);
                // Standing still on the ground: vanilla only reports "on ground" after a tick of falling into it.
                bot.setDeltaMovement(0, -0.08, 0);
                bot.setOnGround(true);
                if (next.stance == SPRINT) bot.setSprinting(true);
                if (next.stance == JUMP) { bot.setDeltaMovement(0, 0.42, 0); bot.setOnGround(false); }
                // Press once settled; when jumping, on the next tick, while still rising (some trees tell a jump
                // from a fall by the upward speed).
                sincePress = next.stance == JUMP ? 6 : 4;
            } else if (!playing) {
                if (next.attack) patch.playAnimationSynchronized(next.animation, 0.0F);
                else patch.getAnimator().playAnimation(next.animation, 0.0F);
            }
            reserved = false;
        }
        // Once a hit itself plays (before that the animator's queue holds the hit behind its transition), queue the
        // next step so Epic Fight switches to it the moment the hit ends; otherwise its empty bind pose shows for a tick.
        Step now = steps.get(step);
        if (now.attack && !reserved && step + 1 < steps.size()
                && !player.getAnimation().get().isLinkAnimation() && player.getRealAnimation().get() == now.animation.get()) {
            patch.getAnimator().reserveAnimation(steps.get(step + 1).animation);
            reserved = true;
        }
        // FakePlayers are not ticked by the server. Drive it in vanilla's order: Epic Fight's per-entity tick (fired
        // at the start of LivingEntity.tick), then vanilla movement with no input, which applies gravity and
        // collisions and keeps "on ground" current (combo trees choose ground or air moves from it).
        bot.tickCount++;
        MinecraftForge.EVENT_BUS.post(new LivingEvent.LivingTickEvent(bot));
        bot.travel(Vec3.ZERO);
        // A move that ended without anything queued leaves Epic Fight's empty bind pose; stand in the idle pose instead.
        AnimationPlayer after = patch.getAnimator().getPlayerFor(null);
        if (after.getRealAnimation().get() == Animations.EMPTY_ANIMATION.get()) patch.getAnimator().playAnimationInstantly(idle);
        loadFullClip(after.getRealAnimation());
        ticksInStep++;
        sincePress++;
        totalTicks++;
    }

    @Override
    public boolean finished() { return step >= steps.size() || totalTicks > 20 * 120; }

    @Override
    public JsonObject snapshot(boolean first) {
        Armature armature = patch.getArmature();
        Pose pose = patch.getAnimator().getPose(1.0F);
        OpenMatrix4f[] skin = armature.getPoseAsTransformMatrix(pose, true);
        OpenMatrix4f[] bound = armature.getPoseAsTransformMatrix(pose, false);
        JsonObject o = new JsonObject();
        o.addProperty("kind", "epicfight_biped");
        o.addProperty("uuid", bot.getUUID().toString());
        o.addProperty("x", Recording.round(bot.getX()));
        o.addProperty("y", Recording.round(bot.getY()));
        o.addProperty("z", Recording.round(bot.getZ()));
        o.addProperty("item", weaponId);
        o.addProperty("label", currentLabel);
        o.addProperty("atk", patch.getEntityState().attacking());
        AnimationPlayer player = patch.getAnimator().getPlayerFor(null);
        o.addProperty("anim", player.getRealAnimation().registryName() == null ? "" : player.getRealAnimation().registryName().toString());
        o.addProperty("time", Recording.round(player.getElapsedTime()));
        o.add("model", matrix(patch.getModelMatrix(1.0F)));
        JsonArray joints = new JsonArray();
        for (OpenMatrix4f m : skin) joints.add(matrix(m));
        o.add("skin", joints);
        if (armature instanceof ToolHolderArmature tools) {
            o.add("tool", matrix(bound[tools.rightToolJoint().getId()]));
            o.add("tool_l", matrix(bound[tools.leftToolJoint().getId()]));
        }
        if (offhand != null) o.addProperty("offhand", offhand);
        if (first) {
            o.addProperty("category", category);
            o.addProperty("driver", driver);
            o.addProperty("armature", "epicfight:entity/biped");
            JsonArray names = new JsonArray();
            for (int i = 0; i < armature.getJointNumber(); i++) names.add(armature.searchJointById(i).getName());
            o.add("joints", names);
        }
        return o;
    }

    /** Column-major 3x4: basis X, basis Y, basis Z, translation (Minecraft model space). */
    private static JsonArray matrix(OpenMatrix4f m) {
        JsonArray a = new JsonArray();
        for (float v : new float[]{m.m00, m.m01, m.m02, m.m10, m.m11, m.m12, m.m20, m.m21, m.m22, m.m30, m.m31, m.m32})
            a.add(Math.round(v * 100000.0) / 100000.0);
        return a;
    }
}
