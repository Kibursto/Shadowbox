using Godot;
using Shadowbox.Core;
namespace Shadowbox.Viewer;

/// <summary>
/// Checks the main screen's 「以玩家最後位置為中心」／「以世界出生點為中心」 helper and the chunk estimate, and saves a
/// picture of the screen. Args: world folder, output PNG. Works for single-player worlds (player position) and server
/// worlds (no position: the helper must say so and the spawn button must fill the corners).
/// </summary>
public partial class MainShot : Node
{
    public override async void _Ready()
    {
        try
        {
            var args = OS.GetCmdlineUserArgs();
            var app = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate<Main>();
            AddChild(app);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var nodes = Descendants(app).ToArray();
            nodes.OfType<LineEdit>().First().Text = args[0];
            var status = nodes.OfType<Label>().First(l => l.Text.StartsWith("準備就緒"));
            var fields = nodes.OfType<LineEdit>().Where(f => f.CustomMinimumSize.X == 90).ToArray();
            var meta = WorldMetadata.Read(Path.Combine(args[0], "level.dat"));
            nodes.OfType<Button>().Single(b => b.Text == "以玩家最後位置為中心").EmitSignal(Button.SignalName.Pressed);
            GD.Print("PLAYER " + status.Text);
            if (meta.PlayerPosition is { } pos)
            {
                if (fields[0].Text != ((int)Math.Floor(pos.X) - 64).ToString()) throw new Exception("Player position was not filled in");
            }
            else
            {
                if (!status.Text.Contains("沒有玩家位置")) throw new Exception("A server world must say it has no player position");
                nodes.OfType<Button>().Single(b => b.Text == "以世界出生點為中心").EmitSignal(Button.SignalName.Pressed);
                GD.Print("SPAWN " + status.Text);
                if (meta.Spawn is { } spawn && fields[0].Text != (spawn.X - 64).ToString()) throw new Exception("Spawn was not filled in");
            }
            var estimate = nodes.OfType<Label>().Single(l => l.Text.Contains("個區塊 · 選區原況約需"));
            GD.Print("ESTIMATE " + estimate.Text);
            fields[0].Text = "-1000";   // a large area must warn
            fields[0].EmitSignal(LineEdit.SignalName.TextChanged, "-1000");
            if (!estimate.Text.Contains("超過 300 個區塊")) throw new Exception("No warning for a large area: " + estimate.Text);
            GD.Print("LARGE " + estimate.Text);
            fields[0].Text = fields[6].Text;
            fields[0].EmitSignal(LineEdit.SignalName.TextChanged, fields[0].Text);
            for (int i = 0; i < 4; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (args.Length > 1) GetViewport().GetTexture().GetImage().SavePng(args[1]);
            GD.Print("MAIN PASS");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }

    private static IEnumerable<Node> Descendants(Node root)
    {
        foreach (var child in root.GetChildren()) { yield return child; foreach (var nested in Descendants(child)) yield return nested; }
    }
}
