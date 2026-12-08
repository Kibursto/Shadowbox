using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

public partial class SavedContentsSmoke : Node
{
    public override async void _Ready()
    {
        try
        {
            var args = OS.GetCmdlineUserArgs();
            bool large = args.Contains("--large");
            bool local = args.Contains("--local");
            var selection = large
                ? new AreaSelection("overworld", [new(511, -688), new(800, -688), new(800, -461), new(511, -461)], true, 0, 0)
                : new AreaSelection("overworld", [new(0, 0), new(12, 0), new(12, 12), new(0, 12)], false, 70, 78);
            var contents = SavedWorldContents.Read(args[0], selection);
            var entities = contents.Scene.Entities ?? [];
            var blocks = contents.Scene.BlockEntities ?? [];
            if (!large)
            {
                Check(entities.Any(e => e.Id == "minecraft:cow"), "Fixture cow missing");
                Check(entities.Any(e => e.Id == "minecraft:villager"), "Fixture villager missing");
                Check(blocks.Any(e => e.Id == "minecraft:chest"), "Fixture chest missing");
                Check(contents.Fluids.Any(f => f.Kind == "minecraft:water"), "Fixture water missing");
                Check(contents.Fluids.Any(f => f.Kind == "minecraft:lava"), "Fixture lava missing");
            }
            VoxelPreview.AutoPlayLife = false;   // stills and checks need the mobs where the save left them
            var preview = new VoxelPreview();
            AddChild(preview);
            var resources = args.Length > 2 ? args[2] : null;
            preview.OpenSavedContents(contents, resources);
            if (resources is not null)
                Check(preview.PreviewMesh.SurfaceGetMaterial(0) is ShaderMaterial, "Terrain did not use client textures");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            // Saved mobs are actors (same models as the simulation); entity-rendered blocks get vanilla models.
            var actors = All(preview).OfType<ObservedActors>().Single();
            Check(actors.ActorCount == entities.Count, "Missing or duplicate saved mobs");
            int entityRendered = blocks.Count(e => contents.Terrain.Block((int)e.X, (int)e.Y, (int)e.Z) is { } state &&
                SavedWorldContents.DrawnByEntityRenderer(state.Id));
            var savedContents = All(preview).OfType<Node3D>().First(n => n.Name == "SavedContents");
            Check((int)savedContents.GetMeta("block_entities_drawn") == entityRendered,
                "Missing or duplicate entity-rendered blocks");
            if (!large)
            {
                Check(entityRendered == blocks.Count(e => e.Id == "minecraft:chest"), "Fixture chest is not entity-rendered");
                Check(contents.Terrain.SurfaceBlocks().Any(b => b.Id == "minecraft:dirt_path" &&
                    contents.Terrain.Block(b.X, b.Y + 1, b.Z)?.Id == "minecraft:white_carpet"),
                    "Block under a carpet is not drawn");
            }
            Check(preview.FaceCount > 0, "No terrain was drawn");
            if (local)
            {
                var simulation = new LocalSimulation(contents, seed: 15);
                var sources = contents.Fluids.Where(f => f.Level == 0).ToArray();
                var flowProbe = new LocalSimulation(contents with { Fluids = sources }, seed: 15);
                var before = simulation.Advance(6, 6);
                var original = before.Entities.Single(e => e.Id == "minecraft:villager");
                var moved = false;
                bool fluidsChanged = false;
                for (int i = 0; i < 96; i++)
                {
                    var frame = simulation.Advance(6, 6);
                    Check(frame.Entities.Length == entities.Count, "Local simulation changed the set of saved actors");
                    var current = frame.Entities.Single(e => e.Uuid == original.Uuid);
                    moved |= Math.Abs(current.X - original.X) + Math.Abs(current.Z - original.Z) > .05;
                    var liquidFrame = flowProbe.Advance(6, 6);
                    if (liquidFrame.ChangedFluids is not { } update) continue;
                    fluidsChanged |= update.Count > sources.Length;
                    Check(update.All(f => selection.Contains(f.Block.X, f.Block.Z) &&
                        f.Block.Y >= selection.Height.Min && f.Block.Y <= selection.Height.Max),
                        "Local fluids escaped the selection");
                    foreach (var source in sources)
                        Check(update.Any(f => f.Block.X == source.Block.X && f.Block.Y == source.Block.Y &&
                            f.Block.Z == source.Block.Z && f.Level == 0), "Saved liquid source disappeared");
                }
                Check(moved, "The original villager did not move locally");
                Check(fluidsChanged, "The liquid source did not spread into surrounding empty cells");
                var idle = simulation.Advance(600, 600);
                var distant = simulation.Advance(600, 600);
                Check(distant.ActiveAnimals == 0 && distant.Entities.SequenceEqual(idle.Entities),
                    "Out-of-range actors still advanced");
                var start = All(preview).OfType<Button>().Single(b => b.Text == "開始本機推算");
                start.EmitSignal(Button.SignalName.Pressed);
                Label? status = null;
                for (int i = 0; i < 24 && status is null; i++)
                {
                    await ToSignal(GetTree().CreateTimer(.2), SceneTreeTimer.SignalName.Timeout);
                    status = All(preview).OfType<Label>().FirstOrDefault(l => l.Text.StartsWith("本機 tick "));
                }
                Check(status is not null && start.Text == "暫停本機推算", "Desktop did not start local simulation");
                start.EmitSignal(Button.SignalName.Pressed);
                Check(start.Text == "繼續本機推算", "Local simulation could not pause");
                GD.Print("PASS: local simulation started without Forge or a JSON file; stock animals and water changed");
            }
            if (args.Length > 1 && !large && !local)
            {
                var expected = WorldObservation.Read(args[1], selection);
                var fileDialog = All(preview).OfType<FileDialog>().Single();
                var tmp = Path.GetTempFileName();
                try
                {
                    System.IO.File.Copy(args[1], tmp, true);
                    fileDialog.EmitSignal(FileDialog.SignalName.FileSelected, tmp);
                    await WaitForTick(expected.GameTick);
                    Check(expected.LoadedChunks > 0, "No live world state was applied");
                    Check(expected.Fluids.Any(f => f.Flow is { Length: 3 } vector && vector.Any(v => v != 0)),
                        "Engine did not report a moving liquid");
                    if (args.Length > 3)
                    {
                        var actor = All(preview).OfType<ObservedActors>().Single();
                        var id = expected.Entities.Single(e => e.Id == "minecraft:villager").Uuid;
                        var original = actor.VillagerPosition(id)!.Value;
                        var next = WorldObservation.Read(args[3], selection);
                        System.IO.File.Copy(args[3], tmp, true);
                        System.IO.File.SetLastWriteTimeUtc(tmp, DateTime.UtcNow.AddSeconds(1));
                        await WaitForTick(next.GameTick);
                        Check(actor.MovingVillagers == 1, "A moving villager was not reported");
                        var follow = All(preview).OfType<Button>().Single(button => button.Text == "跟拍村民");
                        Check(!follow.Disabled, "Villager camera is unavailable");
                        follow.EmitSignal(Button.SignalName.Pressed);
                        await ToSignal(GetTree().CreateTimer(.35), SceneTreeTimer.SignalName.Timeout);
                        var location = actor.VillagerPosition(id)!.Value;
                        var destination = next.Entities.Single(e => e.Uuid == id);
                        var end = new Vector3((float)destination.X, (float)destination.Y + destination.Height * .6f, (float)destination.Z);
                        Check(location.DistanceTo(original) > .01f && location.DistanceTo(end) > .01f,
                            "Villager location was not interpolated");
                        await ToSignal(GetTree().CreateTimer(2.1), SceneTreeTimer.SignalName.Timeout);
                        Check(actor.VillagerPosition(id)!.Value.DistanceTo(end) < .01f, "Villager did not reach the observed position");
                    }
                }
                finally { System.IO.File.Delete(tmp); }

                async Task WaitForTick(long tick)
                {
                    string marker = $"Minecraft tick {tick:N0} ·";
                    for (int i = 0; i < 24; i++)
                    {
                        if (All(preview).OfType<Label>().Any(label => label.Text.StartsWith(marker))) return;
                        await ToSignal(GetTree().CreateTimer(.2), SceneTreeTimer.SignalName.Timeout);
                    }
                    throw new Exception("Desktop did not display observation tick " + tick);
                }
            }

            GD.Print($"PASS: original selection {contents.Scene.Report.RequestedChunks} chunks, {entities.Count} entities, " +
                $"{blocks.Count} block entities, {contents.Fluids.Count} fluids, {preview.FaceCount} terrain faces");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static IEnumerable<Node> All(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            yield return child;
            foreach (var nested in All(child)) yield return nested;
        }
    }
}
