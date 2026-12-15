using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

/// <summary>
/// Every mob model in a row, skinned from the client JAR, mid-stride and with heads turned, saved as a PNG.
/// Args: client JAR, output PNG.
/// </summary>
public partial class MobGallery : Node3D
{
    public override async void _Ready()
    {
        VoxelPreview.LightPreferencesPath = null;   // the 「光影」 choice of a real run is neither read nor changed
        try
        {
            var args = OS.GetCmdlineUserArgs();
            var textures = new Dictionary<string, Texture2D?>();
            // Entries are entity names, or "name=kind" for what it carries (item=bone, item_frame=clock, experience_orb=20).
            var entries = (args.Length > 2 ? args[2].Split(',') : MobModels.Ids.Where(id => id != "minecraft:cave_spider").Select(id => id[10..]))
                .Select(e => e.Split('=')).Select(e => (Id: "minecraft:" + e[0], Kind: e.Length > 1 ? (e[1].All(char.IsDigit) ? e[1] : "minecraft:" + e[1]) : null))
                .ToArray();
            using (var assets = new MinecraftAssets(args[0], null))
                foreach (var look in entries.Select(e => MobModels.Look(e.Id, null, e.Kind)).Append(MobModels.Look("minecraft:villager", null)))
                    foreach (var texture in MobModels.Textures(look))
                        try { textures[texture] = assets.Texture(texture).Texture; }
                        catch (InvalidDataException) { textures[texture] = null; }
            var actors = new ObservedActors();
            AddChild(actors);
            actors.Configure(0, 0, _ => "plains|none|1", _ => null, (type, _, kind) => MobModels.Look(type, null, kind), t => textures.GetValueOrDefault(t));
            var ids = entries.Select(e => e.Id).ToArray();
            (float W, float H) Size(string id) => id switch
            {
                "minecraft:pig" => (.9f, .9f), "minecraft:cow" or "minecraft:mooshroom" => (.9f, 1.4f), "minecraft:sheep" => (.9f, 1.3f),
                "minecraft:chicken" => (.4f, .7f), "minecraft:creeper" => (.6f, 1.7f), "minecraft:spider" => (1.4f, .9f),
                "minecraft:enderman" => (.6f, 2.9f), "minecraft:iron_golem" => (1.4f, 2.7f), "minecraft:squid" or "minecraft:glow_squid" => (.8f, .8f),
                "minecraft:player" => (.6f, 1.8f), "minecraft:skeleton" or "minecraft:stray" or "minecraft:wither_skeleton" => (.6f, 1.99f),
                "minecraft:horse" or "minecraft:skeleton_horse" or "minecraft:zombie_horse" or "minecraft:mule" => (1.4f, 1.6f),
                "minecraft:donkey" => (1.4f, 1.5f), "minecraft:wolf" => (.6f, .85f), "minecraft:cat" or "minecraft:ocelot" => (.6f, .7f),
                "minecraft:llama" or "minecraft:trader_llama" => (.9f, 1.87f), "minecraft:bat" => (.5f, .9f), "minecraft:salmon" => (.7f, .4f),
                "minecraft:armor_stand" => (.5f, 1.975f),
                "minecraft:axolotl" => (.75f, .42f), "minecraft:parrot" => (.5f, .9f), "minecraft:slime" => (.52f, .52f),
                _ => (.6f, 1.95f)
            };
            ObservedEntity[] At(float dx) => ids.Select((id, i) =>
                new ObservedEntity(id, "m" + i, (i % 8) * 2.2 + dx, id.EndsWith("item_frame") ? .8 : 0, (i / 8) * 3.2, id.EndsWith("item_frame") ? 0 : 200, 0, Size(id).W, Size(id).H, 240,
                    entries[i].Kind)).ToArray();
            actors.Apply(0, At(0));
            actors.Apply(20, At(.8f));
            var camera = new Camera3D { Position = new Vector3(7.7f, 5.5f, 13.5f), Current = true };
            AddChild(camera);
            camera.LookAt(new Vector3(7.7f, .8f, 3.2f));
            AddChild(new WorldEnvironment { Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color("88b8e8") } });
            var floor = new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(40, 40) }, Position = new Vector3(8, 0, 4) };
            floor.MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("5d8a3c"), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
            AddChild(floor);
            for (int i = 0; i < 30; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GetViewport().GetTexture().GetImage().SavePng(args[1]);
            GD.Print("saved " + args[1]);
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }
}
