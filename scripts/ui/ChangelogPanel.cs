using Godot;
using S = MultiplayerStyle;

/// <summary>
/// Patch notes. Opens by itself once per new version with just that version's changes, and from Release Notes as a
/// page of every version where picking one shows its changes
/// </summary>
public partial class ChangelogPanel : CanvasLayer
{
    private static ChangelogPanel instance;

    public static bool IsOpen => IsInstanceValid(instance) && instance.root.Visible;

    private Control root;
    private Control content;
    private Label title;
    private VBoxContainer versionColumn;
    private VBoxContainer versionList;
    private ScrollContainer versionScroll;
    private VBoxContainer notes;
    private ScrollContainer notesScroll;
    private Button closeButton;

    private Changelog.Release selected;

    /// <summary>
    /// The notes for this version, if they haven't been read yet
    /// </summary>
    public static void ShowIfUnread()
    {
        if (Changelog.HasUnread)
            open(false);
    }

    /// <summary>
    /// Every version, starting on the current one
    /// </summary>
    public static void ShowAll() => open(true);

    private static void open(bool all)
    {
        if (!IsInstanceValid(instance))
        {
            instance = new ChangelogPanel();
            SceneManager.Instance.AddChild(instance);
        }

        instance.show(all);
    }

    public override void _Ready()
    {
        Layer = 120;

        root = new Control { Visible = false, Theme = S.THEME };
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.Resized += updateLayout;
        AddChild(root);

        // Swallows clicks and scrolling so the menu underneath doesn't react
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.7f), MouseFilter = Control.MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(dim);

        content = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddChild(content);

        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        content.AddChild(center);

        // Fixed size, both columns scroll inside it, so more versions never push it off screen
        var card = S.Card(S.BACKGROUND, 28, 24);
        card.CustomMinimumSize = new Vector2(820, 560);
        card.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        center.AddChild(card);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 14);
        card.AddChild(column);

        title = S.Label("", 26, S.BLACK);
        column.AddChild(title);

        var body = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 18);
        column.AddChild(body);

        versionColumn = new VBoxContainer { CustomMinimumSize = new Vector2(190, 0), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        versionColumn.AddThemeConstantOverride("separation", 6);
        versionColumn.AddChild(S.Label("VERSIONS", 12, S.BOLD, S.FAINT));
        versionScroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        versionColumn.AddChild(versionScroll);
        // Room for the scrollbar so it doesn't sit on the buttons
        var versionMargin = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        versionMargin.AddThemeConstantOverride("margin_right", 10);
        versionScroll.AddChild(versionMargin);
        versionList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        versionList.AddThemeConstantOverride("separation", 6);
        versionMargin.AddChild(versionList);
        body.AddChild(versionColumn);

        notesScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        body.AddChild(notesScroll);

        notes = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        notes.AddThemeConstantOverride("separation", 4);
        notesScroll.AddChild(notes);

        var footer = new HBoxContainer();
        column.AddChild(footer);
        footer.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        closeButton = S.Button("Close", close, S.ACCENT, minWidth: 130, height: 42);
        footer.AddChild(closeButton);

        Callable.From(updateLayout).CallDeferred();
    }

    public override void _Input(InputEvent @event)
    {
        if (root.Visible && @event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape or Key.Enter or Key.KpEnter })
        {
            close();
            GetViewport().SetInputAsHandled();
        }
    }

    private void updateLayout()
    {
        // Resized can fire while _Ready is still building the panel, before content exists
        if (content == null || root.Size.X <= 0 || root.Size.Y <= 0)
            return;

        // Laid out at the reference size and scaled to the window, like the other menus
        float scale = S.UiScale(root.Size);
        content.Position = Vector2.Zero;
        content.Scale = new Vector2(scale, scale);
        content.Size = root.Size / scale;
    }

    private void show(bool all)
    {
        versionColumn.Visible = all;
        closeButton.Text = all ? "Close" : "Got it";

        if (all)
        {
            title.Text = "Release Notes";
            versionScroll.ScrollVertical = 0;
            select(Changelog.Current);
        }
        else
        {
            // Every version missed since the last one seen, newest at the top
            var unread = Changelog.Unread();
            title.Text =
                unread.Length > 1
                    ? $"What's new in Rhythia+ {Changelog.CurrentVersion} (and the {unread.Length - 1} version{(unread.Length == 2 ? "" : "s")} before it)"
                    : $"What's new in Rhythia+ {Changelog.CurrentVersion}";
            render(unread);
        }

        root.Visible = true;
    }

    // Read once it's been seen, however it was closed
    private void close()
    {
        root.Visible = false;
        Changelog.MarkRead();
    }

    private void select(Changelog.Release release)
    {
        selected = release;

        // Version list, with the open one highlighted. Rebuilding it shouldn't jump the list back to the top
        int scroll = versionScroll.ScrollVertical;
        S.Clear(versionList);

        foreach (var entry in Changelog.RELEASES)
        {
            var button = S.Button($"v{entry.Version}", () => select(entry), entry == selected ? S.ACCENT : new Color(1, 1, 1, 0.08f), 16, height: 40);
            button.Alignment = HorizontalAlignment.Left;

            if (entry.Version == Changelog.CurrentVersion)
                button.Text += "  ·  current";

            versionList.AddChild(button);
        }

        Callable.From(() => versionScroll.ScrollVertical = scroll).CallDeferred();

        render([release]);
    }

    // The notes for one or more releases, in the order given
    private void render(Changelog.Release[] releases)
    {
        S.Clear(notes);

        for (int i = 0; i < releases.Length; i++)
        {
            if (i > 0)
            {
                notes.AddChild(new Control { CustomMinimumSize = new Vector2(0, 14) });
                notes.AddChild(new HSeparator());
                notes.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
            }

            addRelease(releases[i]);
        }

        notesScroll.ScrollVertical = 0;
    }

    private void addRelease(Changelog.Release release)
    {
        notes.AddChild(S.Label($"v{release.Version}", 22, S.BLACK));
        notes.AddChild(S.Label(release.Summary, 14, S.REGULAR, S.DIM));

        foreach (var section in release.Sections)
        {
            notes.AddChild(new Control { CustomMinimumSize = new Vector2(0, 10) });
            notes.AddChild(S.Label(section.Header, 18, S.BOLD, S.ACCENT.Lightened(0.35f)));

            foreach (string change in section.Changes)
            {
                var line = S.Label($"-  {change}", 15, S.REGULAR);
                line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                line.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                notes.AddChild(line);
            }
        }

        if (release.Link != null)
        {
            notes.AddChild(new Control { CustomMinimumSize = new Vector2(0, 12) });
            var link = S.Button("View on GitHub", () => OS.ShellOpen(release.Link), new Color(1, 1, 1, 0.12f), 15, height: 38);
            link.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
            notes.AddChild(link);
        }
    }
}
