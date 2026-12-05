using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// osu!-style live leaderboard on the left side of the screen during a multiplayer match
/// </summary>
public partial class MatchLeaderboard : CanvasLayer
{
    private const int max_rows = 10;
    private const float row_width = 230;
    private const float row_height = 46;
    private const float row_gap = 4;

    private Control root;
    private readonly Dictionary<long, Row> rows = [];

    private class Row
    {
        public PanelContainer Panel;
        public Label Rank;
        public Label Name;
        public Label Score;
        public Label Combo;
        public StyleBoxFlat Style;
        public float TargetY;
        public bool Placed;
    }

    public override void _Ready()
    {
        Layer = 20;

        root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.LeftWide);
        AddChild(root);
    }

    public override void _Process(double delta)
    {
        bool show = Lobby.InRoom && SceneManager.Scene is Game && Lobby.Players.Count(p => p.Playing) > 0;

        root.Visible = show;

        if (!show)
        {
            if (rows.Count > 0)
                clear();

            return;
        }

        var ranked = Lobby.Players.Where(p => p.Playing).OrderByDescending(p => p.Score).ToList();
        long localId = Lobby.LocalId;

        // Always keep yourself on the board, even outside the top rows
        var shown = ranked.Take(max_rows).ToList();
        var local = ranked.FirstOrDefault(p => p.Id == localId);

        if (local != null && !shown.Contains(local))
            shown[^1] = local;

        foreach (long id in rows.Keys.Where(id => !shown.Any(p => p.Id == id)).ToList())
        {
            rows[id].Panel.QueueFree();
            rows.Remove(id);
        }

        float height = shown.Count * (row_height + row_gap) - row_gap;
        float top = (root.GetViewportRect().Size.Y - height) / 2;
        float smoothing = 1 - (float)Math.Exp(-14 * delta);

        for (int i = 0; i < shown.Count; i++)
        {
            var player = shown[i];

            if (!rows.TryGetValue(player.Id, out var row))
            {
                row = createRow();
                rows[player.Id] = row;
            }

            int rank = ranked.IndexOf(player) + 1;
            bool isLocal = player.Id == localId;

            row.Rank.Text = $"{rank}";
            row.Rank.AddThemeColorOverride("font_color", S.RankColor(rank));
            row.Name.Text = player.Name;
            row.Score.Text = $"{player.Score:N0}";
            row.Combo.Text = player.Finished && player.Alive ? "✓" : $"{player.Combo}x";

            row.Style.BgColor = isLocal ? new Color(S.ACCENT, 0.55f) : new Color(0, 0, 0, 0.5f);
            row.Style.BorderColor = isLocal ? S.ACCENT : new Color(1, 1, 1, 0.15f);
            // Failed players are still in it, just tinted so it's clear they're on reduced score
            row.Panel.Modulate = player.Alive ? Colors.White : new Color(1, 0.6f, 0.6f, 0.85f);

            row.TargetY = top + i * (row_height + row_gap);

            // Slide into place, new rows appear at their spot
            float x = isLocal ? 24 : 16;
            var position = new Vector2(x, row.TargetY);

            row.Panel.Position = row.Placed ? row.Panel.Position.Lerp(position, smoothing) : position;
            row.Placed = true;
        }
    }

    private Row createRow()
    {
        var row = new Row
        {
            Panel = new PanelContainer
            {
                CustomMinimumSize = new Vector2(row_width, row_height),
                Size = new Vector2(row_width, row_height),
                MouseFilter = Control.MouseFilterEnum.Ignore,
            },
            Style = S.Box(new Color(0, 0, 0, 0.5f), 6, 10, 4),
        };

        row.Style.BorderWidthLeft = 3;
        row.Panel.AddThemeStyleboxOverride("panel", row.Style);

        var hbox = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        hbox.AddThemeConstantOverride("separation", 10);
        row.Panel.AddChild(hbox);

        row.Rank = S.Label("1", 20, S.BLACK);
        row.Rank.CustomMinimumSize = new Vector2(22, 0);
        row.Rank.HorizontalAlignment = HorizontalAlignment.Center;
        row.Rank.VerticalAlignment = VerticalAlignment.Center;
        row.Rank.SizeFlagsVertical = Control.SizeFlags.Fill;
        hbox.AddChild(row.Rank);

        var info = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        info.AddThemeConstantOverride("separation", -2);
        hbox.AddChild(info);

        row.Name = S.Label("", 13, S.MEDIUM, new Color(1, 1, 1, 0.8f));
        row.Name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.Name.ClipText = true;
        info.AddChild(row.Name);

        row.Score = S.Label("0", 18, S.BOLD);
        info.AddChild(row.Score);

        row.Combo = S.Label("0x", 14, S.BOLD, new Color(1, 1, 1, 0.7f));
        row.Combo.VerticalAlignment = VerticalAlignment.Center;
        row.Combo.SizeFlagsVertical = Control.SizeFlags.Fill;
        hbox.AddChild(row.Combo);

        // Outlines keep the text readable over busy backgrounds
        foreach (var label in new[] { row.Rank, row.Name, row.Score, row.Combo })
        {
            label.AddThemeConstantOverride("outline_size", 3);
            label.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.5f));
        }

        root.AddChild(row.Panel);

        return row;
    }

    private void clear()
    {
        foreach (var row in rows.Values)
            row.Panel.QueueFree();

        rows.Clear();
    }
}
