using System;
using System.Globalization;
using System.Linq;
using Godot;
using S = MultiplayerStyle;

public partial class MapEditor
{
    private Control root;
    private Control content;
    private Label titleLabel;
    private Label timeLabel;
    private Label infoLabel;
    private Label tapLabel;
    private LineEdit artistInput;
    private LineEdit titleInput;
    private LineEdit mappersInput;
    private LineEdit difficultyNameInput;
    private OptionButton difficultyOption;
    private CheckBox wipCheck;
    private OptionButton snapOption;
    private OptionButton speedOption;
    private TextureRect coverPreview;
    private VBoxContainer timingList;
    private VBoxContainer bookmarkList;
    private Label patternSlots;
    private MapEditorGrid grid;
    private Button noSongButton;
    private MapEditorTimeline timeline;

    private void buildUi()
    {
        root = new Control { Visible = false, Theme = S.THEME };
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.Resized += updateLayout;
        AddChild(root);

        var background = new ColorRect { Color = new Color(0.035f, 0.035f, 0.04f), MouseFilter = Control.MouseFilterEnum.Stop };
        background.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(background);

        content = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddChild(content);

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        foreach (string edge in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride($"margin_{edge}", 12);
        content.AddChild(margin);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 8);
        margin.AddChild(column);

        // Top bar
        var top = new HBoxContainer();
        top.AddThemeConstantOverride("separation", 10);
        column.AddChild(top);

        top.AddChild(S.Label("MAP EDITOR", 13, S.BOLD, S.ACCENT.Lightened(0.3f)));
        titleLabel = S.Label("", 17, S.BOLD);
        titleLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        titleLabel.ClipText = true;
        top.AddChild(titleLabel);
        top.AddChild(S.Button("Playtest", playtest, S.GREEN.Darkened(0.35f), 14, 100, 34));
        top.AddChild(S.Button("Save", () => save(), S.ACCENT, 14, 90, 34));
        top.AddChild(S.Button("Close", tryClose, new Color(1, 1, 1, 0.1f), 14, 80, 34));

        // Middle: tabs on the left, the grid in the middle
        var middle = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        middle.AddThemeConstantOverride("separation", 12);
        column.AddChild(middle);

        // All six tabs fit without scroll arrows: smaller text and tighter padding (the theme's own tab styles with
        // less margin), and tabs never clip into a scrolling strip
        var tabs = new TabContainer { CustomMinimumSize = new Vector2(320, 0), ClipTabs = false };
        tabs.AddThemeFontOverride("font", S.BOLD);
        tabs.AddThemeFontSizeOverride("font_size", 10);

        foreach (string style in new[] { "tab_selected", "tab_unselected", "tab_hovered", "tab_disabled", "tab_focus" })
        {
            if (tabs.GetThemeStylebox(style)?.Duplicate() is StyleBox box)
            {
                box.ContentMarginLeft = 6;
                box.ContentMarginRight = 6;
                box.ContentMarginTop = 4;
                box.ContentMarginBottom = 4;
                tabs.AddThemeStyleboxOverride(style, box);
            }
        }

        middle.AddChild(tabs);

        buildSongTab(tab(tabs, "SONG"));
        buildTimingTab(tab(tabs, "TIMING"));
        buildPatternsTab(tab(tabs, "PATTERNS"));
        buildReviewTab(tab(tabs, "REVIEW"));
        buildOptionsTab(tab(tabs, "OPTIONS"));
        buildCollabTab(tab(tabs, "COLLAB"));

        var gridHolder = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        middle.AddChild(gridHolder);

        timeLabel = S.Label("", 14, S.MEDIUM);
        timeLabel.HorizontalAlignment = HorizontalAlignment.Center;
        gridHolder.AddChild(timeLabel);

        var gridCenter = new AspectRatioContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            Ratio = 1,
            StretchMode = AspectRatioContainer.StretchModeEnum.Fit,
        };
        gridHolder.AddChild(gridCenter);

        grid = new MapEditorGrid(this);
        gridCenter.AddChild(grid);

        noSongButton = S.Button("This map has no song. Choose one...", ChooseSong, S.ACCENT, 15, 0, 40);
        noSongButton.Visible = false;
        gridHolder.AddChild(noSongButton);
        gridHolder.MoveChild(noSongButton, 1);

        infoLabel = S.Label("", 12, S.REGULAR, S.DIM);
        infoLabel.HorizontalAlignment = HorizontalAlignment.Center;
        gridHolder.AddChild(infoLabel);

        timeline = new MapEditorTimeline(this) { CustomMinimumSize = new Vector2(0, 170) };
        column.AddChild(timeline);

        Callable.From(updateLayout).CallDeferred();
    }

    private static VBoxContainer tab(TabContainer tabs, string name)
    {
        var scroll = new ScrollContainer { Name = name, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        tabs.AddChild(scroll);

        var margin = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        foreach (string edge in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride($"margin_{edge}", 8);
        scroll.AddChild(margin);

        var column = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", 6);
        margin.AddChild(column);

        return column;
    }

    // SONG: metadata and cover

    private void buildSongTab(VBoxContainer column)
    {
        column.AddChild(heading("SONG"));
        artistInput = field(column, "Artist");
        titleInput = field(column, "Title");
        mappersInput = field(column, "Mappers (comma separated)");

        column.AddChild(heading("DIFFICULTY"));
        difficultyOption = new OptionButton { FocusMode = Control.FocusModeEnum.None };
        for (int i = 0; i < Constants.DIFFICULTIES.Length; i++)
            difficultyOption.AddItem(Constants.DIFFICULTIES[i], i);
        difficultyOption.ItemSelected += _ => Dirty = true;
        column.AddChild(difficultyOption);
        difficultyNameInput = field(column, "Difficulty name (optional)");

        column.AddChild(heading("STATUS"));
        wipCheck = new CheckBox { Text = "Work in progress (no pp until complete)", FocusMode = Control.FocusModeEnum.None };
        wipCheck.AddThemeFontOverride("font", S.REGULAR);
        wipCheck.AddThemeFontSizeOverride("font_size", 13);
        wipCheck.Toggled += value =>
        {
            wip = value;
            Dirty = true;
        };
        column.AddChild(wipCheck);

        column.AddChild(heading("COVER"));
        var coverRow = new HBoxContainer();
        coverRow.AddThemeConstantOverride("separation", 8);
        coverPreview = new TextureRect
        {
            CustomMinimumSize = new Vector2(64, 64),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
        };
        coverRow.AddChild(coverPreview);
        coverRow.AddChild(button("Choose image", () => coverDialog.Show()));
        column.AddChild(coverRow);

        column.AddChild(heading("AUDIO"));
        column.AddChild(button("Change song", ChooseSong));
    }

    // TIMING: timing points, snap, tempo, tapper

    private void buildTimingTab(VBoxContainer column)
    {
        column.AddChild(heading("BEAT SNAP"));
        snapOption = new OptionButton { FocusMode = Control.FocusModeEnum.None, TooltipText = "Up / Down arrows" };
        foreach (int snap in SNAPS)
            snapOption.AddItem($"1/{snap}");
        snapOption.ItemSelected += index =>
        {
            Snap = SNAPS[index];
            Dirty = true;
        };
        column.AddChild(snapOption);

        column.AddChild(heading("TEMPO"));
        speedOption = new OptionButton { FocusMode = Control.FocusModeEnum.None };
        foreach (double speed in SPEEDS)
            speedOption.AddItem($"{speed * 100:0}%");
        speedOption.ItemSelected += index =>
        {
            playbackRate = SPEEDS[index];
            player.PitchScale = (float)playbackRate;
        };
        column.AddChild(speedOption);

        column.AddChild(check("Metronome", Settings.Metronome, value => Settings.Metronome = value));

        column.AddChild(heading("TIMING POINTS"));
        column.AddChild(hint("Each one sets the BPM from its time onward. Drag their markers on the timeline to move them."));
        timingList = new VBoxContainer();
        timingList.AddThemeConstantOverride("separation", 4);
        column.AddChild(timingList);

        var timingButtons = new HFlowContainer();
        timingButtons.AddThemeConstantOverride("h_separation", 6);
        timingButtons.AddThemeConstantOverride("v_separation", 6);
        timingButtons.AddChild(button("+ At playhead", AddTimingPoint));
        timingButtons.AddChild(button("Import osu! timing", () => osuDialog.Show()));
        column.AddChild(timingButtons);

        column.AddChild(heading("BPM TAPPER"));
        column.AddChild(hint("Press T along to the beat, then apply it to the timing point at the playhead."));
        tapLabel = S.Label("Not tapped yet", 13, S.REGULAR, S.DIM);
        column.AddChild(tapLabel);
        column.AddChild(button("Use tapped BPM", useTappedBpm));
    }

    public void RefreshTiming() => refreshTimingPanel();

    private void refreshTimingPanel()
    {
        if (timingList == null)
            return;

        S.Clear(timingList);

        foreach (var point in TimingPoints)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);

            var ms = spinBox(
                -60000,
                3_600_000,
                1,
                point.Ms,
                " ms",
                value =>
                {
                    point.Ms = value;
                    SortTimingPoints();
                    Dirty = true;
                }
            );
            ms.TooltipText = "Start time";
            row.AddChild(ms);

            var bpm = spinBox(
                1,
                2000,
                0.001,
                point.Bpm,
                " bpm",
                value =>
                {
                    point.Bpm = value;
                    Dirty = true;
                }
            );
            row.AddChild(bpm);

            var jump = S.Button("→", () => Seek(point.Ms), new Color(1, 1, 1, 0.08f), 13, 30, 30);
            jump.TooltipText = "Jump to it";
            row.AddChild(jump);
            row.AddChild(S.Button("✕", () => RemoveTimingPoint(point), new Color(1, 1, 1, 0.08f), 13, 30, 30));

            timingList.AddChild(row);
        }
    }

    // PATTERNS: transforms, Bezier, pattern binds, quantum

    private void buildPatternsTab(VBoxContainer column)
    {
        column.AddChild(heading("TRANSFORM SELECTION"));
        var transforms = new HFlowContainer();
        transforms.AddThemeConstantOverride("h_separation", 6);
        transforms.AddThemeConstantOverride("v_separation", 6);
        transforms.AddChild(button("Flip ↔", () => FlipSelected(true), "Ctrl + H"));
        transforms.AddChild(button("Flip ↕", () => FlipSelected(false), "Ctrl + J"));
        transforms.AddChild(button("Rotate 90°", () => RotateSelected(90), "R"));
        transforms.AddChild(button("Rotate -90°", () => RotateSelected(-90), "Shift + R"));
        transforms.AddChild(button("Rotate 180°", () => RotateSelected(180)));
        column.AddChild(transforms);

        var rotateRow = new HBoxContainer();
        rotateRow.AddThemeConstantOverride("separation", 6);
        var degrees = spinBox(-360, 360, 1, 45, "°", _ => { });
        rotateRow.AddChild(degrees);
        rotateRow.AddChild(button("Rotate by", () => RotateSelected(degrees.Value)));
        column.AddChild(rotateRow);

        var scaleRow = new HBoxContainer();
        scaleRow.AddThemeConstantOverride("separation", 6);
        var percent = spinBox(1, 400, 1, 50, "%", _ => { });
        scaleRow.AddChild(percent);
        scaleRow.AddChild(button("Scale by", () => ScaleSelected(percent.Value)));
        column.AddChild(scaleRow);

        column.AddChild(heading("CURVES"));
        column.AddChild(hint("Select two or more notes. The first and last stay, the rest bend a curve, and notes fill it on every snap line."));
        column.AddChild(button("Draw Bezier curve", DrawBezier, "Ctrl + Shift + B"));

        column.AddChild(heading("COPY AND PASTE"));
        var paste = new HFlowContainer();
        paste.AddThemeConstantOverride("h_separation", 6);
        paste.AddThemeConstantOverride("v_separation", 6);
        paste.AddChild(button("Copy", CopySelected, "Ctrl + C"));
        paste.AddChild(button("Paste", () => Paste(false), "Ctrl + V"));
        paste.AddChild(button("Paste reversed", PasteReversed, "Ctrl + Shift + V"));
        column.AddChild(paste);

        column.AddChild(heading("PATTERN BINDS"));
        column.AddChild(hint("Ctrl + 0-9 stores the selection on that number, and 0-9 places it at the playhead."));
        patternSlots = S.Label("", 12, S.REGULAR, S.DIM);
        patternSlots.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(patternSlots);

        column.AddChild(heading("QUANTUM PLACEMENT"));
        column.AddChild(hint("Shift + click places notes off the grid, snapped to a fraction of a cell."));

        var divisions = new OptionButton { FocusMode = Control.FocusModeEnum.None };
        int[] options = [1, 2, 3, 4, 5, 6, 8, 10, 20];
        foreach (int option in options)
            divisions.AddItem(option == 1 ? "Whole cells" : $"1/{option} of a cell");
        divisions.Selected = Math.Max(0, Array.IndexOf(options, Settings.QuantumDivisions));
        divisions.ItemSelected += index =>
        {
            Settings.QuantumDivisions = options[index];
            Settings.Save();
        };
        column.AddChild(divisions);
        column.AddChild(check("Quantum without holding Shift", Settings.QuantumByDefault, value => Settings.QuantumByDefault = value));
        column.AddChild(check("Show the quantum grid", Settings.ShowQuantumGrid, value => Settings.ShowQuantumGrid = value));

        foreach (bool horizontal in new[] { true, false })
        {
            var offsetRow = new HBoxContainer();
            var offsetLabel = S.Label(horizontal ? "X offset" : "Y offset", 13, S.REGULAR, S.DIM);
            offsetLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            offsetRow.AddChild(offsetLabel);
            offsetRow.AddChild(
                spinBox(
                    0,
                    100,
                    1,
                    (horizontal ? Settings.QuantumOffsetX : Settings.QuantumOffsetY) * 100,
                    "%",
                    value =>
                    {
                        if (horizontal)
                            Settings.QuantumOffsetX = (float)value / 100;
                        else
                            Settings.QuantumOffsetY = (float)value / 100;

                        Settings.Save();
                    }
                )
            );
            column.AddChild(offsetRow);
        }
    }

    private void refreshPatternsPanel()
    {
        if (patternSlots == null)
            return;

        var stored = Enumerable
            .Range(0, 10)
            .Where(slot => Settings.Patterns.TryGetValue(slot.ToString(CultureInfo.InvariantCulture), out var notes) && notes.Count > 0)
            .ToList();
        patternSlots.Text =
            stored.Count == 0
                ? "No patterns stored yet."
                : string.Join("   ", stored.Select(slot => $"{slot}: {Settings.Patterns[slot.ToString(CultureInfo.InvariantCulture)].Count} notes"));
    }

    // REVIEW: bookmarks and map stats

    private void buildReviewTab(VBoxContainer column)
    {
        column.AddChild(heading("BOOKMARKS"));
        column.AddChild(
            hint("Ctrl + B bookmarks the selection (or the playhead). Click one on the timeline to jump to it, right click for its end.")
        );
        bookmarkList = new VBoxContainer();
        bookmarkList.AddThemeConstantOverride("separation", 4);
        column.AddChild(bookmarkList);
        column.AddChild(button("+ Add bookmark", AddBookmark, "Ctrl + B"));
    }

    private void refreshBookmarksPanel()
    {
        if (bookmarkList == null)
            return;

        S.Clear(bookmarkList);

        foreach (var mark in Bookmarks)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);

            var name = S.SharpInput(
                new LineEdit
                {
                    Text = mark.Name,
                    CustomMinimumSize = new Vector2(0, 30),
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                },
                13
            );
            name.TextChanged += text =>
            {
                mark.Name = text;
                Dirty = true;
            };
            row.AddChild(name);

            var jump = S.Button(FormatTime(mark.Start), () => Seek(mark.Start), new Color(1, 1, 1, 0.08f), 12, 0, 30);
            jump.TooltipText = "Jump to the start";
            row.AddChild(jump);
            row.AddChild(S.Button("✕", () => RemoveBookmark(mark), new Color(1, 1, 1, 0.08f), 13, 30, 30));

            bookmarkList.AddChild(row);
        }
    }

    // OPTIONS

    private void buildOptionsTab(VBoxContainer column)
    {
        column.AddChild(heading("EDITING"));
        column.AddChild(check("Hit sounds while playing", Settings.HitSounds, value => Settings.HitSounds = value));
        column.AddChild(check("Auto-advance after placing a note", Settings.AutoAdvance, value => Settings.AutoAdvance = value));
        column.AddChild(check("Grid keys move the selection", Settings.KeysMoveSelection, value => Settings.KeysMoveSelection = value));
        column.AddChild(check("Jump to the end after pasting", Settings.JumpOnPaste, value => Settings.JumpOnPaste = value));
        column.AddChild(check("Autosave every 3 minutes", Settings.Autosave, value => Settings.Autosave = value));

        column.AddChild(heading("DISPLAY"));
        column.AddChild(check("Autoplay cursor on the grid", Settings.AutoplayCursor, value => Settings.AutoplayCursor = value));
        column.AddChild(check("Waveform on the timeline", Settings.ShowWaveform, value => Settings.ShowWaveform = value));
        column.AddChild(check("Static note approach (no fade or grow)", Settings.StaticApproach, value => Settings.StaticApproach = value));

        var scaleRow = new HBoxContainer();
        var scaleLabel = S.Label("Grid scale", 13, S.REGULAR, S.DIM);
        scaleLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        scaleRow.AddChild(scaleLabel);
        scaleRow.AddChild(
            spinBox(
                40,
                100,
                5,
                Settings.GridScale * 100,
                "%",
                value =>
                {
                    Settings.GridScale = (float)value / 100;
                    Settings.Save();
                }
            )
        );
        column.AddChild(scaleRow);

        var lookRow = new HBoxContainer();
        var lookLabel = S.Label("Upcoming notes shown", 13, S.REGULAR, S.DIM);
        lookLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        lookRow.AddChild(lookLabel);
        lookRow.AddChild(
            spinBox(
                100,
                3000,
                50,
                Settings.LookAhead,
                " ms",
                value =>
                {
                    Settings.LookAhead = (int)value;
                    Settings.Save();
                }
            )
        );
        column.AddChild(lookRow);

        column.AddChild(heading("KEYS"));
        column.AddChild(
            hint(
                "Space  play / pause\n"
                    + "Q W E  A S D  Z X C  place or remove a note\n"
                    + "Click a cell  place, right click  remove\n"
                    + "Click a note on the grid  select, drag to move\n"
                    + "Scroll / Left Right  move by the snap\n"
                    + "Shift + Left Right  move a bar\n"
                    + "Up / Down or Shift + scroll  change the beat snap\n"
                    + "Ctrl + scroll  zoom the timeline\n"
                    + "Drag the timeline  move through the song\n"
                    + "Right drag the timeline  select an area, drag the highlight to move it\n"
                    + "Ctrl + A / C / X / V  select all, copy, cut, paste\n"
                    + "Delete  remove selected\n"
                    + "R / Shift + R  rotate,  Ctrl + H / J  flip\n"
                    + "T  tap the BPM\n"
                    + "Ctrl + Z / Y  undo, redo\n"
                    + "Ctrl + S  save"
            )
        );

        column.AddChild(heading("HISTORY"));
        column.AddChild(hint("The last 5 saved versions of each map are kept in your user folder under editor/history."));
    }

    // COLLAB: mapping sessions

    private VBoxContainer collabSetup;
    private VBoxContainer collabSession;
    private Label collabCode;
    private Label collabStatus;
    private VBoxContainer collabPlayers;

    private void buildCollabTab(VBoxContainer column)
    {
        collabSetup = new VBoxContainer();
        collabSetup.AddThemeConstantOverride("separation", 6);
        column.AddChild(collabSetup);
        collabSetup.AddChild(heading("MAPPING SESSIONS"));
        collabSetup.AddChild(
            hint("You're not in a session. Host or join one from the Map Editor screen (Collab), and everyone in it shows up here.")
        );

        collabSession = new VBoxContainer { Visible = false };
        collabSession.AddThemeConstantOverride("separation", 6);
        column.AddChild(collabSession);

        collabSession.AddChild(heading("SESSION CODE"));
        collabCode = S.Label("", 36, S.BLACK, S.YELLOW);
        collabSession.AddChild(collabCode);
        collabStatus = hint("");
        collabSession.AddChild(collabStatus);
        collabSession.AddChild(heading("MAPPERS"));
        collabPlayers = new VBoxContainer();
        collabPlayers.AddThemeConstantOverride("separation", 4);
        collabSession.AddChild(collabPlayers);
        collabSession.AddChild(hint("Everyone's selection and playhead show on the overview strip at the top of the timeline in their color."));
        collabSession.AddChild(hint("Leaving closes the editor. Save first to keep a copy of the map."));
        collabSession.AddChild(button("Leave session", LeaveSession));

        Collab.Changed += refreshCollabPanel;
        refreshCollabPanel();
    }

    private void refreshCollabPanel()
    {
        if (collabSetup == null)
            return;

        bool active = Collab.Active;
        collabSetup.Visible = !active;
        collabSession.Visible = active;

        if (!active)
            return;

        collabCode.Text = Collab.Code;
        collabStatus.Text = Collab.IsHost
            ? "You're hosting. Give friends your IP and this code. Everyone edits the same map, and anyone can save their own copy."
            : "You're in a session. Edits sync live. Save to keep a copy in your maps.";

        S.Clear(collabPlayers);

        foreach (var player in Collab.Players.Values.OrderBy(player => player.Peer))
        {
            var label = S.Label(
                $"●  {player.Name}{(player.Peer == 1 ? "  (host)" : "")}{(Collab.IsLocal(player.Peer) ? "  (you)" : "")}",
                14,
                S.MEDIUM,
                player.Color
            );
            collabPlayers.AddChild(label);
        }
    }

    // Confirmation popup

    public static readonly Color POPUP_ACCENT = S.ACCENT;
    public static readonly Color POPUP_RED = S.RED.Darkened(0.3f);
    public static readonly Color POPUP_NEUTRAL = new(1, 1, 1, 0.12f);

    private Control confirmLayer;
    private Label confirmTitle;
    private Label confirmMessage;
    private HBoxContainer confirmButtons;

    public bool ConfirmOpen => confirmLayer?.Visible == true;

    /// <summary>
    /// A popup in the middle of the editor with a choice of buttons. An option with no action just closes it
    /// </summary>
    public void Confirm(string title, string message, params (string label, Color color, Action action)[] options)
    {
        if (confirmLayer == null)
        {
            confirmLayer = new ColorRect { Color = new Color(0, 0, 0, 0.6f), MouseFilter = Control.MouseFilterEnum.Stop };
            confirmLayer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            content.AddChild(confirmLayer);

            var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            confirmLayer.AddChild(center);

            var card = S.Card(S.BACKGROUND, 28, 22);
            card.CustomMinimumSize = new Vector2(480, 0);
            center.AddChild(card);

            var column = new VBoxContainer();
            column.AddThemeConstantOverride("separation", 12);
            card.AddChild(column);

            confirmTitle = S.Label("", 22, S.BLACK);
            column.AddChild(confirmTitle);
            confirmMessage = S.Label("", 15, S.REGULAR, S.DIM);
            confirmMessage.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            column.AddChild(confirmMessage);

            confirmButtons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
            confirmButtons.AddThemeConstantOverride("separation", 10);
            column.AddChild(confirmButtons);
        }

        confirmTitle.Text = title;
        confirmMessage.Text = message;
        S.Clear(confirmButtons);

        foreach (var (label, color, action) in options)
        {
            confirmButtons.AddChild(
                S.Button(
                    label,
                    () =>
                    {
                        confirmLayer.Visible = false;
                        action?.Invoke();
                    },
                    color,
                    14,
                    0,
                    38
                )
            );
        }

        confirmLayer.MoveToFront();
        confirmLayer.Visible = true;
    }

    private void closeConfirm() => confirmLayer?.Hide();

    // Shared controls

    private static Label heading(string text)
    {
        var label = S.Label(text, 11, S.BOLD, S.FAINT);
        label.CustomMinimumSize = new Vector2(0, 22);
        label.VerticalAlignment = VerticalAlignment.Bottom;
        return label;
    }

    private static Label hint(string text)
    {
        var label = S.Label(text, 11, S.REGULAR, S.FAINT);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        return label;
    }

    private static Button button(string text, Action pressed, string tooltip = null)
    {
        var made = S.Button(text, pressed, new Color(1, 1, 1, 0.1f), 13, 0, 30);

        if (tooltip != null)
            made.TooltipText = tooltip;

        return made;
    }

    private CheckBox check(string text, bool value, Action<bool> changed)
    {
        var box = new CheckBox
        {
            Text = text,
            ButtonPressed = value,
            FocusMode = Control.FocusModeEnum.None,
        };
        box.AddThemeFontOverride("font", S.REGULAR);
        box.AddThemeFontSizeOverride("font_size", 13);
        box.Toggled += pressed =>
        {
            changed(pressed);
            Settings.Save();
        };

        return box;
    }

    private LineEdit field(Container parent, string placeholder)
    {
        var input = S.SharpInput(new LineEdit { PlaceholderText = placeholder, CustomMinimumSize = new Vector2(0, 32) }, 14);
        input.TextChanged += _ =>
        {
            Dirty = true;
            updateLabels();
        };
        parent.AddChild(input);

        return input;
    }

    private static SpinBox spinBox(double min, double max, double step, double value, string suffix, Action<double> changed)
    {
        var box = S.SharpInput(
            new SpinBox
            {
                MinValue = min,
                MaxValue = max,
                Step = step,
                Value = value,
                Suffix = suffix,
                CustomMinimumSize = new Vector2(110, 30),
                SelectAllOnFocus = true,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            },
            13
        );
        box.ValueChanged += value => changed(value);

        return box;
    }

    private void updateLayout()
    {
        if (content == null || root.Size.X <= 0 || root.Size.Y <= 0)
            return;

        float scale = S.UiScale(root.Size);
        content.Position = Vector2.Zero;
        content.Scale = new Vector2(scale, scale);
        content.Size = root.Size / scale;
    }

    private void refreshAllPanels()
    {
        wipCheck.SetPressedNoSignal(wip);
        snapOption.Selected = Math.Max(0, Array.IndexOf(SNAPS, Snap));
        speedOption.Selected = Math.Max(0, Array.IndexOf(SPEEDS, playbackRate));
        refreshTimingPanel();
        refreshBookmarksPanel();
        refreshPatternsPanel();
        updateLabels();
    }

    private void updateLabels()
    {
        if (titleLabel == null)
            return;

        string artist = artistInput.Text.Trim();
        string title = titleInput.Text.Trim();
        titleLabel.Text = $"{(artist != "" ? artist + " - " : "")}{(title != "" ? title : "Untitled")}{(Dirty ? "  ·  unsaved" : "")}";

        double nps = Notes.Count > 1 ? Notes.Count / Math.Max(1, (Notes[^1].Ms - Notes[0].Ms) / 1000.0) : 0;
        infoLabel.Text =
            $"{Notes.Count} notes  ·  {nps:0.0} notes/sec  ·  {Selected.Count} selected  ·  {(mapName != null ? $"saved as {mapName}" : "not saved yet")}";
    }
}
