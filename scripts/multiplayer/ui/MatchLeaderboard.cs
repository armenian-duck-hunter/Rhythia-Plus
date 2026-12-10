using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// osu!-style live leaderboard during a multiplayer match, floating in the playfield beside the left side panel
/// with the same depth and tilt
/// </summary>
public partial class MatchLeaderboard : UIComponent
{
    private const int max_rows = 10;

    // Drawn into a 2D viewport shown on a quad the same size as the left panel (4 x 10 units)
    private static readonly Vector2 quad_size = new(4, 10);
    private static readonly Vector2I viewport_size = new(320, 800);
    private const float panel_gap = 0.3f;

    private const float row_width = 296;
    private const float row_height = 62;
    private const float row_gap = 6;

    private SubViewport viewport;
    private MeshInstance3D quad;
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
        public bool Placed;
    }

    public override void Init()
    {
        if (quad == null)
            build();

        clear();
        quad.Visible = Lobby.InRoom && Runner.Attempt.Multiplayer && !Runner.Attempt.Settings.SuperSimpleHUD;
    }

    public override void Process(double delta, Attempt attempt)
    {
        if (!quad.Visible)
            return;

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
        float top = (viewport_size.Y - height) / 2;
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

            // Slide into place as ranks change, new rows appear at their spot
            var position = new Vector2((viewport_size.X - row_width) / 2 + (isLocal ? 8 : 0), top + i * (row_height + row_gap));

            row.Panel.Position = row.Placed ? row.Panel.Position.Lerp(position, smoothing) : position;
            row.Placed = true;
        }
    }

    private void build()
    {
        viewport = new SubViewport
        {
            Size = viewport_size,
            TransparentBg = true,
            Disable3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.Linear,
        };
        AddChild(viewport);

        root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Size = viewport_size };
        viewport.AddChild(root);

        var material = new StandardMaterial3D
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            DisableFog = true,
            AlbedoTexture = viewport.GetTexture(),
        };

        quad = new MeshInstance3D
        {
            Mesh = new QuadMesh { Size = quad_size },
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };

        // Same depth and tilt as the left side panel, one panel width further left
        var panel = GetParent().GetNode<Node3D>("PanelLeft");
        var basis = panel.Transform.Basis;
        quad.Transform = new Transform3D(basis, panel.Transform.Origin - basis.X.Normalized() * (quad_size.X + panel_gap));

        AddChild(quad);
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
            Style = S.Box(new Color(0, 0, 0, 0.5f), 8, 12, 4),
        };

        row.Style.BorderWidthLeft = 4;
        row.Panel.AddThemeStyleboxOverride("panel", row.Style);

        var hbox = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        hbox.AddThemeConstantOverride("separation", 12);
        row.Panel.AddChild(hbox);

        row.Rank = S.Label("1", 26, S.BLACK);
        row.Rank.CustomMinimumSize = new Vector2(28, 0);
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

        row.Name = S.Label("", 17, S.MEDIUM, new Color(1, 1, 1, 0.8f));
        row.Name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.Name.ClipText = true;
        info.AddChild(row.Name);

        row.Score = S.Label("0", 24, S.BOLD);
        info.AddChild(row.Score);

        row.Combo = S.Label("0x", 18, S.BOLD, new Color(1, 1, 1, 0.7f));
        row.Combo.VerticalAlignment = VerticalAlignment.Center;
        row.Combo.SizeFlagsVertical = Control.SizeFlags.Fill;
        hbox.AddChild(row.Combo);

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
