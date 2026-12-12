using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// Main menu > Map Editor: start a new map, pick up the last one, import a map file to edit, or choose any map in the list
/// </summary>
public partial class MapEditorMenu : Panel
{
    private Control content;
    private LineEdit search;
    private ItemList list;
    private Button lastMapButton;
    private FileDialog importDialog;
    private List<Map> shown = [];

    public override void _Ready()
    {
        Name = "MapEditor";
        Visible = false;
        Modulate = new Color(1, 1, 1, 0);
        Theme = S.THEME;
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddThemeStyleboxOverride("panel", new StyleBoxEmpty());

        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.45f), MouseFilter = MouseFilterEnum.Ignore };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(dim);

        content = new Control { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(content);

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        content.AddChild(center);

        var card = S.Card(S.CARD_COLOR, 28, 24);
        card.CustomMinimumSize = new Vector2(1060, 580);
        center.AddChild(card);

        // Maps on the left, mapping sessions on the right
        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 24);
        card.AddChild(columns);

        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", 12);
        columns.AddChild(column);

        columns.AddChild(new VSeparator());
        buildCollab(columns);

        column.AddChild(S.Label("MAP EDITOR", 30, S.BLACK));
        column.AddChild(S.Label("Make a new map, or pick one to edit.", 14, S.REGULAR, S.DIM));

        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 10);
        actions.AddChild(S.Button("+ New Map", MapEditor.OpenNew, S.ACCENT, 16, 160, 44));
        lastMapButton = S.Button("Edit Last Map", openLast, new Color(1, 1, 1, 0.12f), 16, 160, 44);
        actions.AddChild(lastMapButton);
        actions.AddChild(S.Button("Import & Edit", () => importDialog.Show(), new Color(1, 1, 1, 0.12f), 16, 160, 44));
        column.AddChild(actions);

        column.AddChild(S.Label("YOUR MAPS", 12, S.BOLD, S.FAINT));
        search = S.SharpInput(
            new LineEdit
            {
                PlaceholderText = "Search maps",
                CustomMinimumSize = new Vector2(0, 38),
                ClearButtonEnabled = true,
            },
            15
        );
        search.TextChanged += _ => refresh();
        column.AddChild(search);

        list = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill, SelectMode = ItemList.SelectModeEnum.Single };
        list.AddThemeFontOverride("font", S.REGULAR);
        list.AddThemeFontSizeOverride("font_size", 15);
        list.ItemActivated += index => open((int)index);
        column.AddChild(list);

        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 10);
        footer.AddChild(
            S.Button(
                "Back",
                () => (SceneManager.Scene as MainMenu)?.Transition((SceneManager.Scene as MainMenu).HomeMenu),
                new Color(1, 1, 1, 0.12f),
                15,
                110,
                40
            )
        );
        footer.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        footer.AddChild(S.Button("Edit Selected", openSelected, S.ACCENT, 15, 160, 40));
        column.AddChild(footer);

        importDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = ["*.sspm, *.phxm, *.txt, *.rhm ; Maps"],
            Title = "Pick a map file to import and edit",
            UseNativeDialog = true,
        };
        importDialog.FileSelected += importAndEdit;
        AddChild(importDialog);

        VisibilityChanged += () =>
        {
            if (Visible)
                refresh();
        };

        Resized += updateLayout;
        Callable.From(updateLayout).CallDeferred();
    }

    private LineEdit nameInput;
    private SpinBox portInput;
    private LineEdit addressInput;
    private LineEdit codeInput;

    // Collab: host a mapping session with a map from the list, or join someone's with their address and code
    private void buildCollab(HBoxContainer columns)
    {
        var config = new ConfigFile();
        config.Load($"{Constants.USER_FOLDER}/multiplayer.cfg");

        var column = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) };
        column.AddThemeConstantOverride("separation", 10);
        columns.AddChild(column);

        column.AddChild(S.Label("COLLAB", 24, S.BLACK));
        column.AddChild(wrapped("Map together with friends. Everyone edits the same map live.", S.DIM));

        column.AddChild(S.Label("YOUR NAME", 12, S.BOLD, S.FAINT));
        nameInput = S.SharpInput(
            new LineEdit
            {
                Text = config.GetValue("multiplayer", "name", "Player").AsString(),
                MaxLength = 24,
                CustomMinimumSize = new Vector2(0, 36),
            },
            15
        );
        column.AddChild(nameInput);

        column.AddChild(S.Label("HOST", 12, S.BOLD, S.FAINT));
        column.AddChild(
            wrapped(
                "Hosts the map selected in the list, or a new map if none is selected. You'll get a 4-digit code to share with your IP. Forward the port to map over the internet.",
                S.FAINT
            )
        );
        var hostRow = new HBoxContainer();
        hostRow.AddThemeConstantOverride("separation", 8);
        portInput = S.SharpInput(
            new SpinBox
            {
                MinValue = 1024,
                MaxValue = 65535,
                Value = MapEditorCollab.DEFAULT_PORT,
                CustomMinimumSize = new Vector2(110, 38),
                TooltipText = "Port",
            },
            14
        );
        hostRow.AddChild(portInput);
        var hostButton = S.Button("Host session", hostSelected, S.ACCENT, 15, 0, 38);
        hostButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        hostRow.AddChild(hostButton);
        column.AddChild(hostRow);

        column.AddChild(S.Label("JOIN", 12, S.BOLD, S.FAINT));
        addressInput = S.SharpInput(
            new LineEdit { PlaceholderText = $"Host IP, like 192.168.1.20:{MapEditorCollab.DEFAULT_PORT}", CustomMinimumSize = new Vector2(0, 36) },
            14
        );
        column.AddChild(addressInput);
        var joinRow = new HBoxContainer();
        joinRow.AddThemeConstantOverride("separation", 8);
        codeInput = S.SharpInput(
            new LineEdit
            {
                PlaceholderText = "Code",
                MaxLength = 4,
                CustomMinimumSize = new Vector2(110, 38),
            },
            16
        );
        joinRow.AddChild(codeInput);
        var joinButton = S.Button("Join session", join, new Color(1, 1, 1, 0.12f), 15, 0, 38);
        joinButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        joinRow.AddChild(joinButton);
        column.AddChild(joinRow);
    }

    private static Label wrapped(string text, Color color)
    {
        var label = S.Label(text, 13, S.REGULAR, color);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        return label;
    }

    private string playerName() => string.IsNullOrWhiteSpace(nameInput.Text) ? "Player" : nameInput.Text.Trim();

    private void hostSelected()
    {
        int[] selected = list.GetSelectedItems();

        // Nothing picked: make a new map and host it, both at once
        if (selected.Length == 0 || selected[0] >= shown.Count)
        {
            MapEditor.NewMapAndHost(playerName(), (int)portInput.Value);
            return;
        }

        MapEditor.HostSession(shown[selected[0]], playerName(), (int)portInput.Value);
    }

    private void join()
    {
        string code = codeInput.Text.Trim();

        if (code.Length != 4 || !code.All(char.IsDigit))
        {
            _ = ToastNotification.Notify("The session code is 4 digits", 1);
            return;
        }

        string address = addressInput.Text.Trim();
        int port = MapEditorCollab.DEFAULT_PORT;
        int colon = address.LastIndexOf(':');

        if (colon > 0 && int.TryParse(address[(colon + 1)..], out int parsed))
        {
            port = parsed;
            address = address[..colon];
        }

        if (address == "")
        {
            _ = ToastNotification.Notify("Enter the host's IP address", 1);
            return;
        }

        MapEditor.JoinSession(playerName(), address, port, code);
    }

    private void updateLayout()
    {
        if (content == null || Size.X <= 0 || Size.Y <= 0)
            return;

        float scale = S.UiScale(Size);
        content.Position = Vector2.Zero;
        content.Scale = new Vector2(scale, scale);
        content.Size = Size / scale;
    }

    private void refresh()
    {
        string query = search.Text.Trim();

        shown = MapManager
            .Maps.Where(map =>
                query == "" || $"{map.PrettyTitle} {map.PrettyMappers} {map.DifficultyName}".Contains(query, StringComparison.OrdinalIgnoreCase)
            )
            .OrderBy(map => map.PrettyTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();

        list.Clear();

        foreach (var map in shown)
            list.AddItem($"{map.PrettyTitle}   ·   {map.DifficultyName}   ·   {map.PrettyMappers}");

        string last = MapEditor.LastMapName;
        lastMapButton.Disabled = string.IsNullOrEmpty(last) || MapManager.Maps.All(map => map.Name != last);
    }

    private void open(int index)
    {
        if (index >= 0 && index < shown.Count)
            MapEditor.OpenMap(shown[index]);
    }

    private void openSelected()
    {
        int[] selected = list.GetSelectedItems();

        if (selected.Length == 0)
        {
            _ = ToastNotification.Notify("Pick a map from the list first", 1);
            return;
        }

        open(selected[0]);
    }

    private void openLast()
    {
        string last = MapEditor.LastMapName;
        var map = MapManager.Maps.FirstOrDefault(listed => listed.Name == last);

        if (map != null)
            MapEditor.OpenMap(map);
    }

    private void importAndEdit(string path)
    {
        try
        {
            var map = MapParser.Decode(path, null, false, true);

            if (map == null)
                return;

            MapParser.Instance.EmitSignal(MapParser.SignalName.MapsImportFinished, new Map[] { map });
            MapEditor.OpenMap(map);
        }
        catch (Exception exception)
        {
            _ = ToastNotification.Notify("Couldn't import that map", 2);
            Logger.Error(exception);
        }
    }
}
