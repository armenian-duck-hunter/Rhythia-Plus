using System.Linq;
using Godot;

/// <summary>
/// Live multiplayer standings, shown over the game and results screens while in a room
/// </summary>
public partial class Scoreboard : CanvasLayer
{
    private const double REFRESH_INTERVAL = 0.1;

    private PanelContainer panel;
    private VBoxContainer rows;
    private double timer = 0;

    public override void _Ready()
    {
        Layer = 20;

        panel = new PanelContainer
        {
            AnchorTop = 0.5f,
            AnchorBottom = 0.5f,
            OffsetLeft = 16,
            GrowVertical = Control.GrowDirection.Both,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false,
        };

        var style = new StyleBoxFlat
        {
            BgColor = new Color(0, 0, 0, 0.45f),
            ContentMarginLeft = 12,
            ContentMarginRight = 12,
            ContentMarginTop = 8,
            ContentMarginBottom = 8,
        };
        style.SetCornerRadiusAll(8);
        panel.AddThemeStyleboxOverride("panel", style);

        rows = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        rows.AddThemeConstantOverride("separation", 2);

        panel.AddChild(rows);
        AddChild(panel);
    }

    public override void _Process(double delta)
    {
        bool show = Lobby.InRoom && Lobby.Players.Count > 1 && (SceneManager.Scene is Game || SceneManager.Scene is Results);

        panel.Visible = show;

        if (!show)
            return;

        timer += delta;

        if (timer < REFRESH_INTERVAL)
            return;

        timer = 0;
        refresh();
    }

    private void refresh()
    {
        var players = Lobby.Players.Where(p => p.Playing).OrderByDescending(p => p.Score).ToList();

        while (rows.GetChildCount() < players.Count)
        {
            var label = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
            label.AddThemeFontSizeOverride("font_size", 16);
            label.AddThemeConstantOverride("outline_size", 4);
            label.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.8f));
            rows.AddChild(label);
        }

        while (rows.GetChildCount() > players.Count)
        {
            var extra = rows.GetChild(rows.GetChildCount() - 1);
            rows.RemoveChild(extra);
            extra.QueueFree();
        }

        long localId = Lobby.LocalId;

        for (int i = 0; i < players.Count; i++)
        {
            var player = players[i];
            var label = rows.GetChild<Label>(i);

            string status = player.Finished ? (player.Alive ? " ✓" : " ✗") : $" {player.Progress * 100:F0}%";

            label.Text = $"#{i + 1}  {player.Name}  {player.Score:N0}  {player.Accuracy:F2}%  {player.Combo}x{status}";

            Color color =
                !player.Alive ? new Color(1, 0.45f, 0.45f)
                : player.Id == localId ? new Color(1, 0.85f, 0.4f)
                : Colors.White;

            label.AddThemeColorOverride("font_color", color);
        }
    }
}
