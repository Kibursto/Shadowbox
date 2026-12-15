using Godot;
namespace Shadowbox.Viewer;
public partial class Smoke : Node
{
    public override async void _Ready()
    {
        VoxelPreview.LightPreferencesPath = null;   // the 「光影」 choice of a real run is neither read nor changed
        try
        {
            var app = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate<Main>();
            AddChild(app);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var nodes = Descendants(app).ToArray();
            var path = nodes.OfType<LineEdit>().First();
            var scan = nodes.OfType<Button>().Single(b => b.Text == "世界概覽");
            var export = nodes.OfType<Button>().Single(b => b.Text == "匯出 JSON 報告");
            var details = nodes.OfType<RichTextLabel>().Single();
            var args = OS.GetCmdlineUserArgs();
            path.Text = args[0];
            scan.EmitSignal(Button.SignalName.Pressed);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (scan.Disabled && DateTime.UtcNow < deadline)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (scan.Disabled || export.Disabled || !details.Text.Contains("1.21.8"))
                throw new Exception("Real world scan failed: " + details.Text);
            var save = nodes.OfType<FileDialog>().Single(d => d.FileMode == FileDialog.FileModeEnum.SaveFile);
            save.EmitSignal(FileDialog.SignalName.FileSelected, args[1]);
            if (!System.IO.File.Exists(args[1])) throw new Exception("Export failed");
            var forbidden = System.IO.Path.Combine(args[0], "shadowbox-test-must-not-exist.json");
            save.EmitSignal(FileDialog.SignalName.FileSelected, forbidden);
            if (System.IO.File.Exists(forbidden)) throw new Exception("Wrote inside source world");
            var area = nodes.OfType<Button>().Single(b => b.Text == "統計選區");
            area.EmitSignal(Button.SignalName.Pressed);
            deadline = DateTime.UtcNow.AddSeconds(30);
            while (area.Disabled && DateTime.UtcNow < deadline)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (area.Disabled || export.Disabled || !details.Text.Contains("選區：")) throw new Exception("Area scan failed: " + details.Text);
            save.EmitSignal(FileDialog.SignalName.FileSelected, args[1] + ".area.json");
            using (var json = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(args[1] + ".area.json")))
            {
                var selection = json.RootElement.GetProperty("selection");
                if (selection.GetProperty("corners").GetArrayLength() != 4 || selection.GetProperty("height").GetProperty("min").GetInt32() != -64)
                    throw new Exception("Selection export failed");
            }
            nodes.OfType<LineEdit>().Single(n => n.Name == "ResourcePath").Text = args[2];
            var demo = nodes.OfType<Button>().Single(b => b.Text == "指定區域範例");
            demo.EmitSignal(Button.SignalName.Pressed);
            deadline = DateTime.UtcNow.AddSeconds(60);
            while (demo.Disabled && DateTime.UtcNow < deadline)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var preview = app.GetChildren().OfType<VoxelPreview>().Single();
            if (preview.PreviewMesh.GetSurfaceCount() < 1) throw new Exception("Bundled demo mesh failed");
            preview.QueueFree();
            var inputs = nodes.OfType<LineEdit>().ToArray();
            inputs[3].Text = "not-a-number";
            area.EmitSignal(Button.SignalName.Pressed);
            if (!nodes.OfType<Label>().Any(l => l.Text.Contains("座標必須是整數"))) throw new Exception("Coordinate validation failed");
            inputs[3].Text = "0";
            path.Text = "/does-not-exist";
            scan.EmitSignal(Button.SignalName.Pressed);
            deadline = DateTime.UtcNow.AddSeconds(10);
            while (scan.Disabled && DateTime.UtcNow < deadline)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!export.Disabled || !details.Text.Contains("level.dat")) throw new Exception("Error state failed");
            GD.Print("DESKTOP SMOKE PASS: scan, export, source protection, area selection/export, invalid coordinates, invalid folder");
            GetTree().Quit();
        }
        catch (Exception ex) { GD.PrintErr(ex); GetTree().Quit(1); }
    }
    private static IEnumerable<Node> Descendants(Node root)
    {
        foreach (var child in root.GetChildren())
        {
            yield return child;
            foreach (var next in Descendants(child)) yield return next;
        }
    }
}
