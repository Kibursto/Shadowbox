using System.Text.Json.Nodes;

namespace Shadowbox.Core;

/// <summary>Saved entities as the viewer draws them: identity, position and size, nothing simulated.</summary>
public static class SavedActors
{
    /// <summary>Saved entities as actor states, in save order.</summary>
    public static ObservedEntity[] Of(IReadOnlyList<SceneEntity> entities) => entities.Select((entity, index) =>
    {
        var (width, height) = Dimensions(entity.Id);
        if (entity.Data["Age"] is JsonValue age && age.TryGetValue<int>(out var years) && years < 0)
        {
            width *= .5f;
            height *= .5f;
        }
        return new ObservedEntity(entity.Id, Id(entity, index), entity.X, entity.Y, entity.Z, entity.Yaw, entity.Pitch, width, height);
    }).ToArray();

    /// <summary>Stable actor id of a saved entity: its UUID as the save stores it (four ints), e.g. "[1,-2,3,4]".</summary>
    public static string Id(SceneEntity entity, int index) =>
        entity.Data["UUID"] is JsonArray { Count: 4 } id ? id.ToJsonString() : $"saved-{index}";

    /// <summary>The same id from the text form the game prints ("0a1b…-…"), so live and saved entities match.</summary>
    public static string? FromText(string uuid)
    {
        if (!Guid.TryParseExact(uuid, "D", out _)) return null;
        var hex = uuid.Replace("-", "");
        var parts = new int[4];
        for (int i = 0; i < 4; i++) parts[i] = unchecked((int)Convert.ToUInt32(hex.Substring(i * 8, 8), 16));
        return "[" + string.Join(",", parts) + "]";
    }

    private static (float Width, float Height) Dimensions(string id) => id switch
    {
        "minecraft:villager" or "minecraft:wandering_trader" => (.6f, 1.95f),
        "minecraft:cow" or "minecraft:mooshroom" => (.9f, 1.4f),
        "minecraft:pig" => (.9f, .9f),
        "minecraft:sheep" => (.9f, 1.3f),
        "minecraft:chicken" => (.4f, .7f),
        "minecraft:rabbit" => (.4f, .5f),
        "minecraft:horse" or "minecraft:donkey" or "minecraft:llama" or "minecraft:trader_llama" => (1.35f, 1.6f),
        "minecraft:iron_golem" => (1.4f, 2.7f),
        "minecraft:zombie" or "minecraft:husk" or "minecraft:skeleton" => (.6f, 1.95f),
        "minecraft:creeper" => (.6f, 1.7f),
        "minecraft:item" or "minecraft:experience_orb" => (.25f, .25f),
        _ => (.6f, .65f)
    };
}
