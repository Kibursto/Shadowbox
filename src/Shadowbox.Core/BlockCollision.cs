namespace Shadowbox.Core;

/// <summary>
/// Approximate vanilla collision heights used by the local simulation.
/// <see cref="Top"/> is the top of a block's collision box measured from the bottom of its cell:
/// 0 means mobs walk through it, values in (0, 1) are partial blocks a mob stands inside,
/// 1 is a full block and values above 1 (fences, walls) cannot be stepped onto.
/// Unknown blocks are treated as full blocks.
/// </summary>
public static class BlockCollision
{
    public const double Full = 1, Fence = 1.5;

    private static readonly HashSet<string> Passable = new(StringComparer.Ordinal)
    {
        "air", "cave_air", "void_air", "grass", "short_grass", "tall_grass", "fern", "large_fern",
        "dead_bush", "bush", "firefly_bush", "short_dry_grass", "tall_dry_grass", "seagrass", "tall_seagrass",
        "kelp", "kelp_plant", "bubble_column", "sugar_cane", "vine", "glow_lichen", "sculk_vein",
        "hanging_roots", "spore_blossom", "small_dripleaf", "lever", "redstone_wire", "tripwire", "tripwire_hook",
        "rail", "torch", "ladder", "cobweb", "nether_portal", "end_portal", "end_gateway", "fire", "soul_fire", "light",
        "structure_void", "wheat", "carrots", "potatoes", "beetroots", "melon_stem", "pumpkin_stem",
        "attached_melon_stem", "attached_pumpkin_stem", "sweet_berry_bush", "nether_wart", "torchflower",
        "torchflower_crop", "pitcher_crop", "pitcher_plant", "dandelion", "poppy", "blue_orchid", "allium",
        "azure_bluet", "oxeye_daisy", "cornflower", "lily_of_the_valley", "wither_rose", "sunflower", "lilac",
        "rose_bush", "peony", "pink_petals", "wildflowers", "leaf_litter", "mangrove_propagule",
        "brown_mushroom", "red_mushroom", "crimson_fungus", "warped_fungus", "crimson_roots", "warped_roots",
        "nether_sprouts", "frogspawn", "powder_snow", "moving_piston", "open_eyeblossom", "closed_eyeblossom",
    };

    // Suffixes checked in order; "_wall_sign" etc. must win over the fence-like "_wall".
    private static readonly string[] PassableSuffixes =
    [
        "_sapling", "_tulip", "_button", "_pressure_plate", "_sign", "_banner", "_torch", "_rail",
        "_vines", "_vines_plant", "_coral", "_coral_fan", "_coral_wall_fan",
    ];

    private static readonly HashSet<string> Hazards = new(StringComparer.Ordinal)
    {
        "magma_block", "cactus", "campfire", "soul_campfire", "fire", "soul_fire", "powder_snow",
        "sweet_berry_bush", "wither_rose", "cobweb", "pointed_dripstone",
    };

    private static readonly Dictionary<string, double> Partial = new(StringComparer.Ordinal)
    {
        ["dirt_path"] = 15 / 16d, ["farmland"] = 15 / 16d, ["honey_block"] = 15 / 16d, ["cactus"] = 15 / 16d,
        ["big_dripleaf"] = 15 / 16d, ["soul_sand"] = 14 / 16d, ["mud"] = 14 / 16d,
        ["chest"] = 14 / 16d, ["trapped_chest"] = 14 / 16d, ["ender_chest"] = 14 / 16d,
        ["daylight_detector"] = 6 / 16d, ["enchanting_table"] = 12 / 16d, ["end_portal_frame"] = 13 / 16d,
        ["campfire"] = 7 / 16d, ["soul_campfire"] = 7 / 16d, ["stonecutter"] = 9 / 16d, ["cake"] = 8 / 16d,
        ["repeater"] = 2 / 16d, ["comparator"] = 2 / 16d, ["lily_pad"] = 1.5 / 16d, ["sculk_sensor"] = 8 / 16d,
        ["calibrated_sculk_sensor"] = 8 / 16d, ["sculk_shrieker"] = 8 / 16d, ["flower_pot"] = 6 / 16d,
        ["sea_pickle"] = 6 / 16d, ["conduit"] = 11 / 16d, ["moss_carpet"] = 1 / 16d, ["pale_moss_carpet"] = 1 / 16d,
        ["candle"] = 6 / 16d,
    };

    /// <summary>Collision top for a block state (namespace optional).</summary>
    public static double Top(string id, IReadOnlyDictionary<string, string>? state = null)
    {
        var name = id.StartsWith("minecraft:", StringComparison.Ordinal) ? id[10..] : id;
        string? Prop(string key) => state?.GetValueOrDefault(key);
        bool open = Prop("open") == "true";

        if (Passable.Contains(name)) return 0;
        if (name.EndsWith("_door", StringComparison.Ordinal)) return open ? 0 : Full;
        if (name.EndsWith("_trapdoor", StringComparison.Ordinal))
            return open ? 0 : Prop("half") == "top" ? Full : 3 / 16d;
        if (name.EndsWith("_fence_gate", StringComparison.Ordinal)) return open ? 0 : Fence;
        foreach (var suffix in PassableSuffixes)
            if (name.EndsWith(suffix, StringComparison.Ordinal)) return 0;
        if (name.EndsWith("_mushroom", StringComparison.Ordinal) || name.EndsWith("_fungus", StringComparison.Ordinal))
            return 0;
        if (name.EndsWith("_fence", StringComparison.Ordinal) || name.EndsWith("_wall", StringComparison.Ordinal))
            return Fence;
        if (name.EndsWith("_carpet", StringComparison.Ordinal)) return 1 / 16d;
        if (name.EndsWith("_slab", StringComparison.Ordinal)) return Prop("type") == "bottom" ? .5 : Full;
        if (name.EndsWith("_bed", StringComparison.Ordinal)) return 9 / 16d;
        if (name.EndsWith("_candle", StringComparison.Ordinal)) return 6 / 16d;
        if (name.EndsWith("_skull", StringComparison.Ordinal) || name.EndsWith("_head", StringComparison.Ordinal))
            return .5;
        if (name == "snow")
            return int.TryParse(Prop("layers"), out var layers) ? Math.Clamp(layers - 1, 0, 7) / 8d : 0;
        if (name is "lantern" or "soul_lantern") return Prop("hanging") == "true" ? Full : 9 / 16d;
        return Partial.TryGetValue(name, out var height) ? height : Full;
    }

    /// <summary>True for blocks mobs refuse to stand on or walk into.</summary>
    public static bool Hazard(string id)
    {
        var name = id.StartsWith("minecraft:", StringComparison.Ordinal) ? id[10..] : id;
        return Hazards.Contains(name);
    }
}
