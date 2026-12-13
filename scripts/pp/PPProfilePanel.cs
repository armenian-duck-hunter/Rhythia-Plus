using System.IO;
using System.Linq;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// Opened from the pp total in the top bar: your best plays by pp, and each play's results with its replay
/// </summary>
public partial class PPProfilePanel : Control
{
    private Control content;
    private Control listView;
    private Control detailView;
    private Label totalLabel;
    private Label countLabel;
    private VBoxContainer rows;
    private VBoxContainer details;

    public bool Shown => Visible;

    public override void _Ready()
    {
        Visible = false;
        Theme = S.THEME;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var dim = new ColorRect { Color = new Color(0.03f, 0.03f, 0.03f, 0.92f), MouseFilter = MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(dim);

        // Laid out at the reference size and scaled to the window, like the lobby
        content = new Control { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(content);
        Resized += updateLayout;

        var margin = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", 64);
        margin.AddThemeConstantOverride("margin_right", 64);
        margin.AddThemeConstantOverride("margin_top", 36);
        margin.AddThemeConstantOverride("margin_bottom", 28);
        content.AddChild(margin);

        var stack = new Control { MouseFilter = MouseFilterEnum.Ignore };
        margin.AddChild(stack);

        listView = buildListView();
        detailView = buildDetailView();
        stack.AddChild(listView);
        stack.AddChild(detailView);

        PPDatabase.Changed += () =>
        {
            if (Visible && listView.Visible)
                refreshList();
        };

        Callable.From(updateLayout).CallDeferred();
    }

    public void Open()
    {
        Visible = true;
        showList();
    }

    /// <summary>
    /// Escape goes from a play back to the list, then closes
    /// </summary>
    public void Back()
    {
        if (detailView.Visible)
            showList();
        else
            Visible = false;
    }

    private void updateLayout()
    {
        if (Size.X <= 0 || Size.Y <= 0)
            return;

        float scale = S.UiScale(Size);
        content.Position = Vector2.Zero;
        content.Scale = new Vector2(scale, scale);
        content.Size = Size / scale;
    }

    #region List

    private Control buildListView()
    {
        var column = new VBoxContainer();
        column.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        column.AddThemeConstantOverride("separation", 12);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 16);
        column.AddChild(header);

        var titles = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        titles.AddThemeConstantOverride("separation", 0);
        titles.AddChild(S.Label("PERFORMANCE", 14, S.BLACK, S.ACCENT));
        totalLabel = S.Label("0pp", 44, S.BLACK);
        titles.AddChild(totalLabel);
        countLabel = S.Label("", 14, S.REGULAR, S.DIM);
        titles.AddChild(countLabel);
        header.AddChild(titles);

        var close = S.Button("Close", () => Visible = false, new Color(1, 1, 1, 0.1f), minWidth: 120, height: 44);
        close.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        header.AddChild(close);

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(rows);
        column.AddChild(scroll);

        return column;
    }

    private void showList()
    {
        detailView.Visible = false;
        listView.Visible = true;
        refreshList();
    }

    private void refreshList()
    {
        var plays = PPDatabase.BestPlays();

        totalLabel.Text = $"{PPDatabase.TotalPP():N0}pp";
        countLabel.Text =
            plays.Count == 0
                ? "No ranked plays yet. Pass a map from the start to earn pp."
                : $"Your best play on each of {plays.Count} map{(plays.Count == 1 ? "" : "s")}. Top play counts 100%, then 5% less each, down to 25%.";

        S.Clear(rows);

        for (int i = 0; i < plays.Count; i++)
            rows.AddChild(buildRow(plays[i], i));
    }

    private Control buildRow(PPDatabase.Play play, int index)
    {
        double weight = PerformanceCalculator.Weight(index);

        var button = new Button
        {
            CustomMinimumSize = new Vector2(0, 58),
            MouseDefaultCursorShape = CursorShape.PointingHand,
            FocusMode = FocusModeEnum.None,
        };
        button.AddThemeStyleboxOverride("normal", S.Box(S.CARD_LIGHT, 8, 0, 0));
        button.AddThemeStyleboxOverride("hover", S.Box(new Color(1, 1, 1, 0.1f), 8, 0, 0));
        button.AddThemeStyleboxOverride("pressed", S.Box(new Color(1, 1, 1, 0.14f), 8, 0, 0));
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        button.Pressed += () => showDetails(play, index);

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.AddThemeConstantOverride("separation", 16);
        button.AddChild(row);

        var rank = S.Label($"#{index + 1}", 20, S.BLACK, S.RankColor(index + 1));
        rank.CustomMinimumSize = new Vector2(64, 0);
        rank.HorizontalAlignment = HorizontalAlignment.Center;
        rank.VerticalAlignment = VerticalAlignment.Center;
        rank.SizeFlagsVertical = SizeFlags.Fill;
        row.AddChild(rank);

        var info = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        info.AddThemeConstantOverride("separation", 0);
        row.AddChild(info);

        var title = S.Label(play.MapTitle, 17, S.BOLD);
        title.ClipText = true;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        info.AddChild(title);

        string mods = play.Mods.Length > 0 ? $"  ·  {string.Join(", ", play.Mods)}" : "";
        var line = S.Label(
            $"{play.DifficultyName}  ·  {PerformanceCalculator.StarsAtSpeed(play.Stars, play.Speed):F2}★  ·  {play.Accuracy:F2}%  ·  Aim accuracy: {play.Precision * 100:F2}%  ·  {play.Speed:0.00}x{mods}  ·  {Util.String.FormatUnixTimePretty(Time.GetUnixTimeFromSystem(), play.Time)}",
            13,
            S.REGULAR,
            S.DIM
        );
        line.ClipText = true;
        info.AddChild(line);

        var ppColumn = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        ppColumn.AddThemeConstantOverride("separation", 0);
        row.AddChild(ppColumn);

        var pp = S.Label($"{play.PP:N0}pp", 22, S.BLACK);
        pp.HorizontalAlignment = HorizontalAlignment.Right;
        ppColumn.AddChild(pp);

        var weighted = S.Label($"{weight * 100:0}% → {play.PP * weight:N0}pp", 12, S.BOLD, S.FAINT);
        weighted.HorizontalAlignment = HorizontalAlignment.Right;
        ppColumn.AddChild(weighted);

        row.AddChild(new Control { CustomMinimumSize = new Vector2(8, 0), MouseFilter = MouseFilterEnum.Ignore });

        return button;
    }

    #endregion

    #region Details

    private Control buildDetailView()
    {
        var center = new CenterContainer { Visible = false };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var card = S.Card(S.BACKGROUND, 32, 28);
        card.CustomMinimumSize = new Vector2(760, 0);
        center.AddChild(card);

        details = new VBoxContainer();
        details.AddThemeConstantOverride("separation", 14);
        card.AddChild(details);

        return center;
    }

    private void showDetails(PPDatabase.Play play, int index)
    {
        listView.Visible = false;
        detailView.Visible = true;

        S.Clear(details);

        details.AddChild(S.Label($"#{index + 1} PLAY", 13, S.BLACK, S.ACCENT));

        var title = S.Label(play.MapTitle, 26, S.BLACK);
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        details.AddChild(title);
        details.AddChild(
            S.Label(
                $"{play.DifficultyName}  ·  {PerformanceCalculator.StarsAtSpeed(play.Stars, play.Speed):F2}★  ·  played {Util.String.FormatUnixTimePretty(Time.GetUnixTimeFromSystem(), play.Time)}",
                14,
                S.REGULAR,
                S.DIM
            )
        );

        double weight = PerformanceCalculator.Weight(index);
        var ppRow = new HBoxContainer();
        ppRow.AddThemeConstantOverride("separation", 14);
        ppRow.AddChild(S.Label($"{play.PP:N0}pp", 48, S.BLACK));
        var weighted = S.Label($"weighted {weight * 100:0}% → {play.PP * weight:N0}pp", 15, S.BOLD, S.FAINT);
        weighted.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        ppRow.AddChild(weighted);
        details.AddChild(ppRow);

        var grid = new GridContainer { Columns = 4 };
        grid.AddThemeConstantOverride("h_separation", 36);
        grid.AddThemeConstantOverride("v_separation", 10);
        details.AddChild(grid);

        void stat(string caption, string value, string note = null)
        {
            var column = new VBoxContainer();
            column.AddThemeConstantOverride("separation", 0);
            column.AddChild(S.Label(caption, 11, S.BOLD, S.FAINT));
            column.AddChild(S.Label(value, 20, S.BOLD));

            if (note != null)
                column.AddChild(S.Label(note, 12, S.REGULAR, S.DIM));

            grid.AddChild(column);
        }

        stat("SCORE", $"{play.Score:N0}");
        stat("ACCURACY", $"{play.Accuracy:F2}%", $"Aim accuracy: {play.Precision * 100:F2}%");
        stat("PRECISION", $"{play.Precision * 100:F1}%");
        stat("MISSES", $"{play.Misses}");
        stat("HITS", $"{play.Hits:N0}");
        stat("SPEED", $"{play.Speed:0.00}x");
        stat("MODS", play.Mods.Length > 0 ? string.Join(", ", play.Mods) : "None");

        string replayPath = $"{Constants.USER_FOLDER}/replays/{play.AttemptId}.phxr";
        bool hasReplay = File.Exists(replayPath);

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 12);
        details.AddChild(buttons);

        var back = S.Button("Back", showList, new Color(1, 1, 1, 0.12f), height: 46);
        back.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(back);

        var watch = S.Button(hasReplay ? "Watch replay" : "Replay not found", () => watchReplay(replayPath), S.ACCENT, height: 46);
        watch.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        watch.Disabled = !hasReplay;
        buttons.AddChild(watch);
    }

    private void watchReplay(string replayPath)
    {
        if (Lobby.InRoom)
        {
            _ = ToastNotification.Notify("Leave the multiplayer room to watch replays", 1);
            return;
        }

        var replay = new Replay(replayPath);

        if (!replay.Valid)
            return;

        Visible = false;
        SoundManager.Song.Stop();
        Game.Play(MapParser.Decode(replay.MapFilePath), replay.Speed, replay.StartFrom, replay.CameraMode, replay.Modifiers, null, [replay]);
    }

    #endregion
}
