using System.Linq;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// Full-screen match standings shown over the results scene after a multiplayer match
/// </summary>
public partial class MatchResults : CanvasLayer
{
    private const double refresh_interval = 0.25;

    private Control overlay;
    private Control content;
    private Button reopenButton;
    private Label mapTitle;
    private Label mapInfo;
    private Label banner;
    private VBoxContainer rows;

    private bool wasOnResults = false;
    private bool dismissed = false;
    private double timer = 0;
    private string lastRowsKey = "";

    public override void _Ready()
    {
        Layer = 30;

        overlay = new Control { Visible = false, Theme = S.THEME };
        overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(overlay);

        var background = new ColorRect { Color = new Color(0.04f, 0.04f, 0.04f, 0.94f) };
        background.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        overlay.AddChild(background);

        // Laid out at the reference size and scaled to the window, like the lobby
        content = new Control();
        overlay.AddChild(content);
        overlay.Resized += updateLayout;

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", 64);
        margin.AddThemeConstantOverride("margin_right", 64);
        margin.AddThemeConstantOverride("margin_top", 40);
        margin.AddThemeConstantOverride("margin_bottom", 32);
        content.AddChild(margin);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 14);
        margin.AddChild(column);

        // Header
        column.AddChild(S.Label("MATCH RESULTS", 14, S.BLACK, S.ACCENT));

        mapTitle = S.Label("", 30, S.BLACK);
        mapTitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        column.AddChild(mapTitle);

        mapInfo = S.Label("", 15, S.REGULAR, S.DIM);
        column.AddChild(mapInfo);

        banner = S.Label("", 22, S.BOLD, S.GOLD);
        column.AddChild(banner);

        // Column headings, widths match buildRow
        var headings = new HBoxContainer();
        headings.AddThemeConstantOverride("separation", 16);
        headings.AddChild(new Control { CustomMinimumSize = new Vector2(64, 0) });
        headings.AddChild(heading("PLAYER", 0, true));
        headings.AddChild(heading("SCORE", 170));
        headings.AddChild(heading("ACCURACY", 150));
        headings.AddChild(heading("MAX COMBO", 110));
        headings.AddChild(heading("MISSES", 80));
        headings.AddChild(heading("PP", 110));
        headings.AddChild(new Control { CustomMinimumSize = new Vector2(8, 0) });
        column.AddChild(headings);

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(rows);
        column.AddChild(scroll);

        // Footer
        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 16);
        column.AddChild(footer);

        footer.AddChild(S.Button("View my results", dismiss, new Color(1, 1, 1, 0.1f), minWidth: 180, height: 48));
        footer.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        footer.AddChild(S.Button("Back to lobby", backToLobby, S.ACCENT, 18, 240, 48));

        // Small button to bring the standings back after viewing personal results
        reopenButton = S.Button("Match results", () => open(false), S.ACCENT, 15, 180, 40);
        reopenButton.Visible = false;
        AddChild(reopenButton);

        Callable.From(updateLayout).CallDeferred();
    }

    private void updateLayout()
    {
        Vector2 size = overlay.Size;

        if (size.X <= 0 || size.Y <= 0)
            return;

        float scale = S.UiScale(size);

        content.Position = Vector2.Zero;
        content.Scale = new Vector2(scale, scale);
        content.Size = size / scale;

        // Pinned to the top right corner at the same scale
        reopenButton.Scale = new Vector2(scale, scale);
        float width = Mathf.Max(reopenButton.Size.X, reopenButton.GetCombinedMinimumSize().X);
        reopenButton.Position = new Vector2(size.X - (width + 16) * scale, 16 * scale);
    }

    public override void _Process(double delta)
    {
        bool onResults = Lobby.InRoom && SceneManager.Scene is Results && Lobby.Players.Any(p => p.Playing);

        // Open automatically each time a match's results screen comes up
        if (onResults && !wasOnResults)
            open(true);

        wasOnResults = onResults;

        overlay.Visible = onResults && !dismissed;
        reopenButton.Visible = onResults && dismissed;

        if (!overlay.Visible)
            return;

        timer += delta;

        if (timer >= refresh_interval)
        {
            timer = 0;
            refresh(false);
        }
    }

    private void open(bool animate)
    {
        dismissed = false;
        lastRowsKey = "";

        var attempt = Game.Attempt;

        if (attempt != null)
        {
            var map = attempt.Map;
            string mods = attempt.Modifiers.Count > 0 ? string.Join(", ", attempt.Modifiers.Select(mod => mod.Name)) : "No mods";

            mapTitle.Text = map.PrettyTitle;
            mapInfo.Text = $"{map.DifficultyName}  ·  mapped by {map.PrettyMappers}  ·  {attempt.Speed:0.00}x  ·  {mods}";
        }

        refresh(animate);
    }

    private void dismiss()
    {
        dismissed = true;
    }

    private void backToLobby()
    {
        dismissed = true;
        Results.Stop();
    }

    private void refresh(bool animate)
    {
        var players = Lobby.Players.Where(p => p.Playing).OrderByDescending(p => p.Score).ToList();
        bool allDone = players.All(p => p.Finished);

        if (players.Count > 1 && allDone)
            banner.Text = $"{players[0].Name} wins!";
        else if (!allDone)
            banner.Text = $"Waiting for {players.Count(p => !p.Finished)} player(s) to finish...";
        else
            banner.Text = "";

        banner.AddThemeColorOverride("font_color", allDone ? S.GOLD : S.DIM);

        // Only rebuild when something visible changed, so the entry animation isn't cut short
        string key = string.Join(
            ";",
            players.Select(p => $"{p.Id}|{p.Score}|{p.MaxCombo}|{p.Misses}|{p.Finished}|{p.Alive}|{p.Progress:F2}|{p.PP:F0}")
        );

        if (key == lastRowsKey)
            return;

        lastRowsKey = key;
        S.Clear(rows);

        for (int i = 0; i < players.Count; i++)
        {
            var row = buildRow(players[i], i + 1);
            rows.AddChild(row);

            if (animate)
            {
                row.Modulate = new Color(1, 1, 1, 0);

                var tween = row.CreateTween().SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
                tween.TweenInterval(0.08 * i);
                tween.TweenProperty(row, "modulate", Colors.White, 0.3);
            }
        }
    }

    private static Control buildRow(Player player, int rank)
    {
        bool isLocal = player.Id == Lobby.LocalId;
        bool winner = rank == 1;

        var style = S.Box(isLocal ? new Color(S.ACCENT, 0.22f) : new Color(1, 1, 1, 0.05f), 8, 0, 10);
        style.BorderWidthLeft = 4;
        style.BorderColor = rank <= 3 ? S.RankColor(rank) : new Color(1, 1, 1, 0.1f);

        var card = new PanelContainer { CustomMinimumSize = new Vector2(0, winner ? 76 : 64) };
        card.AddThemeStyleboxOverride("panel", style);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 16);
        card.AddChild(row);

        var rankLabel = S.Label($"#{rank}", winner ? 32 : 26, S.BLACK, S.RankColor(rank));
        rankLabel.CustomMinimumSize = new Vector2(64, 0);
        rankLabel.HorizontalAlignment = HorizontalAlignment.Center;
        rankLabel.VerticalAlignment = VerticalAlignment.Center;
        rankLabel.SizeFlagsVertical = Control.SizeFlags.Fill;
        row.AddChild(rankLabel);

        // Name + status
        var nameColumn = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center };
        nameColumn.AddThemeConstantOverride("separation", 4);
        row.AddChild(nameColumn);

        var nameRow = new HBoxContainer();
        nameRow.AddThemeConstantOverride("separation", 8);
        nameColumn.AddChild(nameRow);

        var name = S.Label(player.Name, winner ? 22 : 19, S.BOLD);
        nameRow.AddChild(name);

        if (isLocal)
            nameRow.AddChild(S.Pill("YOU", S.YELLOW, 11));

        var tags = new HBoxContainer();
        tags.AddThemeConstantOverride("separation", 6);
        nameColumn.AddChild(tags);

        if (!player.Finished)
            tags.AddChild(S.Pill($"PLAYING  {player.Progress * 100:F0}%", S.YELLOW, 11));
        else if (player.Alive)
            tags.AddChild(S.Pill("PASSED", S.GREEN, 11));

        // Failed players keep playing at reduced score
        if (!player.Alive)
            tags.AddChild(S.Pill($"FAILED  ·  {Constants.MULTIPLAYER_FAIL_MULTIPLIER}x", S.RED, 11));

        row.AddChild(stat($"{player.Score:N0}", 170, winner ? 26 : 22, S.BLACK));
        var accuracyColumn = new VBoxContainer { CustomMinimumSize = new Vector2(150, 0), Alignment = BoxContainer.AlignmentMode.Center };
        accuracyColumn.AddThemeConstantOverride("separation", 0);
        accuracyColumn.AddChild(stat($"{player.Accuracy:F2}%", 150, 18, S.BOLD));
        accuracyColumn.AddChild(stat($"Aim accuracy: {player.AimAccuracy:F2}%", 150, 11, S.REGULAR, S.FAINT));
        row.AddChild(accuracyColumn);
        row.AddChild(stat($"{player.MaxCombo}x", 110, 18, S.BOLD));
        row.AddChild(stat($"{player.Misses}", 80, 18, S.BOLD, player.Misses == 0 ? S.GREEN : null));

        // Failed plays don't award pp, show what it would have been
        var pp = stat(player.Alive ? $"{player.PP:N0}pp" : $"({player.PP:N0}pp)", 110, 20, S.BLACK, player.Alive ? null : S.FAINT);
        pp.TooltipText = player.Alive ? "" : "Failed, so no pp is awarded";
        pp.MouseFilter = Control.MouseFilterEnum.Pass;
        row.AddChild(pp);
        row.AddChild(new Control { CustomMinimumSize = new Vector2(8, 0) });

        return card;
    }

    private static Label heading(string text, float width, bool expand = false)
    {
        var label = S.Label(text, 11, S.BOLD, S.FAINT);
        label.CustomMinimumSize = new Vector2(width, 0);
        label.HorizontalAlignment = expand ? HorizontalAlignment.Left : HorizontalAlignment.Right;

        if (expand)
            label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;

        return label;
    }

    private static Label stat(string text, float width, int size, Font font, Color? color = null)
    {
        var label = S.Label(text, size, font, color);
        label.CustomMinimumSize = new Vector2(width, 0);
        label.HorizontalAlignment = HorizontalAlignment.Right;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.SizeFlagsVertical = Control.SizeFlags.Fill;

        return label;
    }
}
