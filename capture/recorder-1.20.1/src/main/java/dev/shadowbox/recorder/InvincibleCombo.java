package dev.shadowbox.recorder;

import com.p1nero.invincible.api.skill.ComboNode;
import com.p1nero.invincible.api.skill.ComboType;
import com.p1nero.invincible.skill.ComboBasicAttack;
import yesman.epicfight.api.animation.types.StaticAnimation;
import yesman.epicfight.api.asset.AssetAccessor;
import yesman.epicfight.skill.SkillContainer;
import yesman.epicfight.skill.SkillSlots;
import yesman.epicfight.world.capabilities.entitypatch.player.ServerPlayerPatch;

import java.lang.reflect.Field;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Collections;
import java.util.IdentityHashMap;
import java.util.List;
import java.util.Set;

/**
 * Weapons built on Invincible Lib (for example Epic Fight Nightfall) attack through a combo tree held by a
 * {@link ComboBasicAttack} weapon-innate skill: each key press moves to the child for that key, subject to the tree's
 * own conditions. The bot presses keys through the same server entry point a player's key packet reaches
 * ({@link ComboBasicAttack#executeOnServer(ServerPlayerPatch, ComboType)}), so the mod decides every move itself.
 * Only loaded when Invincible is installed.
 */
final class InvincibleCombo {
    private InvincibleCombo() { }

    /** Key codes 1–4 and 13 (keys 1 and 3 together) to Invincible's combo types. */
    private static ComboType type(int key) {
        return switch (key) {
            case 2 -> ComboNode.ComboTypes.KEY_2;
            case 3 -> ComboNode.ComboTypes.KEY_3;
            case 4 -> ComboNode.ComboTypes.KEY_4;
            case 13 -> ComboNode.ComboTypes.KEY_1_3;
            default -> ComboNode.ComboTypes.KEY_1;
        };
    }

    private static ComboBasicAttack skill(ServerPlayerPatch patch) {
        SkillContainer container = patch.getSkill(SkillSlots.WEAPON_INNATE);
        return container != null && container.getSkill() instanceof ComboBasicAttack combo ? combo : null;
    }

    static boolean drives(ServerPlayerPatch patch) { return skill(patch) != null; }

    static void press(ServerPlayerPatch patch, int key) { ComboBasicAttack.executeOnServer(patch, type(key)); }

    /** Back to the root of the tree, as after a pause in play. */
    static void reset(ServerPlayerPatch patch) {
        ComboBasicAttack skill = skill(patch);
        if (skill != null) skill.resetCombo(patch.getSkill(SkillSlots.WEAPON_INNATE));
    }

    /**
     * Full stamina, at least one skill stack and no move cooldown, as for a player who has built up the gauge, so each
     * segment of a move list can show moves gated on those resources.
     */
    static void prepare(ServerPlayerPatch patch) {
        patch.setStamina(patch.getMaxStamina());
        SkillContainer container = patch.getSkill(SkillSlots.WEAPON_INNATE);
        if (container == null || skill(patch) == null) return;
        if (container.getStack() < 1) container.setStack(1);
        var data = container.getDataManager();
        var cooldown = com.p1nero.invincible.gameassets.InvincibleSkillDataKeys.COOLDOWN.get();
        if (data.hasData(cooldown)) data.setData(cooldown, 0);
    }

    /** True when any node of the tree carries a condition of this class (simple name). */
    static boolean hasCondition(ServerPlayerPatch patch, String simpleName) {
        ComboNode root = root(skill(patch));
        if (root == null) return false;
        Set<ComboNode> seen = Collections.newSetFromMap(new IdentityHashMap<>());
        ArrayDeque<ComboNode> queue = new ArrayDeque<>(List.of(root));
        while (!queue.isEmpty()) {
            ComboNode node = queue.poll();
            if (node == null || !seen.add(node)) continue;
            if (node.getConditions().stream().anyMatch(c -> c.getClass().getSimpleName().equals(simpleName))) return true;
            queue.addAll(node.getChildren());
            queue.addAll(node.getConditionNodes());
        }
        return false;
    }

    private static ComboNode root(ComboBasicAttack skill) {
        try {
            Field field = ComboBasicAttack.class.getDeclaredField("root");
            field.setAccessible(true);
            return (ComboNode) field.get(skill);
        } catch (ReflectiveOperationException e) { return null; }
    }

    /** True when the tree has a move for this key at its root. */
    static boolean has(ServerPlayerPatch patch, int key) {
        ComboBasicAttack skill = skill(patch);
        ComboNode root = skill == null ? null : root(skill);
        return root != null && root.getNext(type(key)) != null;
    }

    /**
     * Text outline of the weapon's combo tree: key → animation, with the classes of any conditions, and alternative
     * nodes picked when their conditions hold. Shared subtrees are printed once.
     */
    @SuppressWarnings("unchecked")
    static String describe(ServerPlayerPatch patch) {
        ComboNode root = root(skill(patch));
        if (root == null) return "(no combo tree)";
        StringBuilder out = new StringBuilder();
        java.util.Map<ComboNode, Integer> seen = new IdentityHashMap<>();
        Field childrenField;
        try {
            childrenField = ComboNode.class.getDeclaredField("children");
            childrenField.setAccessible(true);
        } catch (ReflectiveOperationException e) { return "(cannot read tree)"; }
        class Walker {
            void walk(ComboNode node, String via, int depth) {
                if (depth > 12) return;
                String indent = "  ".repeat(depth);
                String anim = node.getAnimationAccessor() == null ? "-" : String.valueOf(node.getAnimationAccessor().registryName());
                String conditions = node.getConditions().stream().map(c -> c.getClass().getSimpleName()).toList().toString();
                Integer id = seen.get(node);
                if (id != null) { out.append(indent).append(via).append(" → #").append(id).append(" (see above)\n"); return; }
                seen.put(node, seen.size());
                out.append(indent).append(via).append(" → #").append(seen.get(node)).append(' ').append(anim)
                        .append(conditions.equals("[]") ? "" : " if " + conditions).append('\n');
                for (ComboNode alt : node.getConditionNodes()) walk(alt, "[alt]", depth + 1);
                try {
                    var children = (java.util.Map<ComboType, ComboNode>) childrenField.get(node);
                    for (var e : children.entrySet()) walk(e.getValue(), String.valueOf(e.getKey()), depth + 1);
                } catch (ReflectiveOperationException ignored) { }
            }
        }
        new Walker().walk(root, "root", 0);
        return out.toString();
    }

    /** Every animation reachable in the weapon's combo tree (so their full clips can be loaded before they play). */
    static List<AssetAccessor<? extends StaticAnimation>> animations(ServerPlayerPatch patch) {
        ComboNode root = root(skill(patch));
        List<AssetAccessor<? extends StaticAnimation>> result = new ArrayList<>();
        if (root == null) return result;
        Set<ComboNode> seen = Collections.newSetFromMap(new IdentityHashMap<>());
        ArrayDeque<ComboNode> queue = new ArrayDeque<>(List.of(root));
        while (!queue.isEmpty()) {
            ComboNode node = queue.poll();
            if (node == null || !seen.add(node)) continue;
            if (node.getAnimationAccessor() != null) result.add(node.getAnimationAccessor());
            queue.addAll(node.getChildren());
            queue.addAll(node.getConditionNodes());
        }
        return result;
    }
}
