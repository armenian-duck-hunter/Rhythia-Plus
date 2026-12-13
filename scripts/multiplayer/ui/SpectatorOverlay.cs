using Godot;
using S = MultiplayerStyle;

/// <summary>
/// Shown after giving up in a multiplayer match: who you're watching and their live stats, left/right or click to
/// switch between players still playing
/// </summary>
public partial class SpectatorOverlay : CanvasLayer
{
    private Control root;
    private Label nameLabel;
    private Label statsLabel;
    private Label hintLabel;

    public override void _Ready()
    {
        Layer = 18;

        root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
        AddChild(root);

        var card = S.Card(new Color(0, 0, 0, 0.6f), 24, 12);
        card.MouseFilter = Control.MouseFilterEnum.Ignore;
        root.AddChild(card);

        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 0);
        card.AddChild(column);

        var caption = S.Label("SPECTATING", 12, S.BLACK, S.ACCENT);
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(caption);

        nameLabel = S.Label("", 26, S.BLACK);
        nameLabel.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(nameLabel);

        statsLabel = S.Label("", 15, S.BOLD, S.DIM);
        statsLabel.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(statsLabel);

        hintLabel = S.Label("←  →  or click to switch", 12, S.REGULAR, S.FAINT);
        hintLabel.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(hintLabel);
    }

    public override void _Process(double delta)
    {
        bool show = Game.Instance?.Runner?.Spectating == true && SceneManager.Scene is Game;
        root.Visible = show;

        if (!show)
            return;

        // Scale with the window like the other multiplayer screens, centered at the top
        var size = root.GetViewportRect().Size;
        float scale = S.UiScale(size);
        var card = root.GetChild<Control>(0);
        root.Scale = new Vector2(scale, scale);
        root.Position = new Vector2((size.X - card.Size.X * scale) / 2, 24 * scale);

        var player = Lobby.SpectatedPlayer;

        if (player == null)
        {
            nameLabel.Text = "Nobody left playing";
            statsLabel.Text = "Press Escape and Quit to see the results";
            hintLabel.Visible = false;
            return;
        }

        nameLabel.Text = player.Name;
        statsLabel.Text =
            $"{player.Score:N0}  ·  {player.Accuracy:F2}%  ·  Aim accuracy: {player.AimAccuracy:F2}%  ·  {player.Combo}x  ·  {player.PP:N0}pp";
        hintLabel.Visible = Lobby.Spectatable.Count > 1;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!root.Visible || Game.Instance?.Menu?.Shown == true)
            return;

        if (@event is InputEventKey { Pressed: true, Echo: false } key)
        {
            if (key.PhysicalKeycode == Key.Left)
                Lobby.CycleSpectate(-1);
            else if (key.PhysicalKeycode == Key.Right)
                Lobby.CycleSpectate(1);
        }
        else if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
        {
            Lobby.CycleSpectate(1);
        }
    }
}
