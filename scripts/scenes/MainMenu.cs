using System.Collections.Generic;
using System.Linq;
using Godot;

public partial class MainMenu : BaseScene
{
    public Panel CurrentMenu;
    public Panel LastMenu;

    public Panel HomeMenu;
    public Panel PlayMenu;
    public Panel ModeSelectMenu;
    public MultiplayerMenu MultiplayerMenu;
    public MapEditorMenu MapEditorMenu;
    public PPProfilePanel PPPanel;

    /// <summary>
    /// A full screen panel (like your pp plays) is covering the menus, so they shouldn't take input
    /// </summary>
    public static bool OverlayOpen =>
        ChangelogPanel.IsOpen || MapEditor.IsOpen || DifficultyGraph.IsOpen || (SceneManager.Scene is MainMenu menu && menu.PPPanel?.Shown == true);
    private Button ppButton;
    public Panel TopBar;
    public JukeboxPanel Jukebox;
    public MapList MapList;
    public MapInfo MapInfo;

    private Panel menuHolder;
    private Node topBarButtonsContainer;

    public override void _Ready()
    {
        base._Ready();

        // The menu's see-through buttons blur what's behind them, like its panels
        Callable.From(() => MultiplayerStyle.BlurBehindButtons(this)).CallDeferred();

        menuHolder = GetNode<Panel>("Menus");

        HomeMenu = menuHolder.GetNode<Panel>("Home");
        PlayMenu = menuHolder.GetNode<Panel>("Play");
        ModeSelectMenu = menuHolder.GetNode<Panel>("ModeSelect");
        LastMenu = HomeMenu;

        TopBar = GetNode<Panel>("TopBar");
        topBarButtonsContainer = TopBar.GetNode("MenuButtons");
        Jukebox = GetNode<JukeboxPanel>("JukeboxPanel");
        MapList = PlayMenu.GetNode<MapList>("MapList");
        MapInfo = PlayMenu.GetNode<MapInfo>("MapInfo");

        CurrentMenu = HomeMenu;

        // Created in code, so FindChild in the wiring below (owned nodes only) won't see it. Wired up directly instead
        MultiplayerMenu = new MultiplayerMenu { Name = "Multiplayer" };
        menuHolder.AddChild(MultiplayerMenu);

        MapEditorMenu = new MapEditorMenu { Name = "MapEditor" };
        menuHolder.AddChild(MapEditorMenu);

        // Total pp in the top right, opens your best plays
        PPPanel = new PPProfilePanel();
        AddChild(PPPanel);

        ppButton = new Button
        {
            Flat = true,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            TooltipText = "Your best plays",
        };
        ppButton.AddThemeFontSizeOverride("font_size", 18);
        ppButton.Pressed += PPPanel.Open;

        var linkButtons = TopBar.GetNode("LinkButtons");
        linkButtons.AddChild(ppButton);
        linkButtons.MoveChild(ppButton, 0);

        updatePPButton();
        PPDatabase.Changed += updatePPButton;

        // New Map, next to Import in song select, styled like it
        var subTopBar = PlayMenu.GetNode("SubTopBar/HBoxContainer");
        var importButton = subTopBar.GetNode<Button>("Import");
        var newMapButton = new Button
        {
            Text = "New Map",
            TooltipText = "Make a map in the editor",
            CustomMinimumSize = importButton.CustomMinimumSize,
            FocusMode = Control.FocusModeEnum.None,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            Theme = importButton.Theme,
            Icon = importButton.Icon,
        };
        newMapButton.AddThemeColorOverride("font_color", Colors.White);
        newMapButton.Pressed += MapEditor.OpenNew;
        subTopBar.AddChild(newMapButton);
        subTopBar.MoveChild(newMapButton, importButton.GetIndex() + 1);

        // Switch the map list between finished maps and work in progress ones
        var wipButton = new Button
        {
            Text = "WIP Maps",
            ToggleMode = true,
            TooltipText = "Show work in progress maps. They give no pp until marked complete",
            CustomMinimumSize = importButton.CustomMinimumSize,
            FocusMode = Control.FocusModeEnum.None,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            Theme = importButton.Theme,
        };
        wipButton.AddThemeColorOverride("font_color", Colors.White);
        wipButton.AddThemeColorOverride("font_pressed_color", MultiplayerStyle.YELLOW);
        wipButton.Toggled += showWip =>
        {
            MapList.ShowWip = showWip;
            wipButton.Text = showWip ? "WIP Maps  ·  on" : "WIP Maps";
            MapList.UpdateMaps();
        };
        subTopBar.AddChild(wipButton);
        subTopBar.MoveChild(wipButton, newMapButton.GetIndex() + 1);

        Input.MouseMode = SettingsManager.Instance.Settings.UseCursorInMenus ? Input.MouseModeEnum.Hidden : Input.MouseModeEnum.Visible;

        // Play opens the solo/multiplayer choice instead of a menu of its own
        ModeSelectMenu.GetNode<Button>("Center/Card/Solo").Pressed += () => Transition(PlayMenu);
        ModeSelectMenu.GetNode<Button>("Center/Card/Multiplayer").Pressed += () => Transition(MultiplayerMenu);
        ModeSelectMenu.GetNode<Button>("Center/Card/Back").Pressed += () => Transition(HomeMenu);

        List<Node> menuButtons = [.. topBarButtonsContainer.GetChildren()];

        foreach (var container in HomeMenu.GetNode("Buttons").GetChildren())
        {
            menuButtons.Add(container.GetChild<Button>(0));
        }

        foreach (Button button in menuButtons.Cast<Button>())
        {
            if (button.Name == "Play")
            {
                // Both the home and top bar play buttons open the solo/multiplayer choice
                button.Pressed += () => Transition(ModeSelectMenu);
                continue;
            }

            var menu = (Panel)menuHolder.FindChild(button.Name, false);

            if (menu != null)
            {
                button.Pressed += () => Transition(menu);
            }
        }

        addMapEditorButton();
    }

    /// <summary>
    /// MAP EDITOR on the main menu, between Play and Settings, copied from Play so it looks the same
    /// </summary>
    private void addMapEditorButton()
    {
        var buttons = HomeMenu.GetNode("Buttons");
        var playContainer = buttons.GetChild(0);
        var container = (Control)playContainer.Duplicate();
        container.Name = "MapEditorContainer";

        var button = container.GetChild<Button>(0);
        button.Name = "MapEditor";
        button.Text = "MAP EDITOR";
        button.Pressed += () => Transition(MapEditorMenu);

        buttons.AddChild(container);
        buttons.MoveChild(container, playContainer.GetIndex() + 1);
    }

    public override void _Input(InputEvent @event)
    {
        if (ChangelogPanel.IsOpen || MapEditor.IsOpen)
            return;

        if (@event is InputEventMouseButton mouseButton && mouseButton.Pressed)
        {
            switch (mouseButton.ButtonIndex)
            {
                case MouseButton.Xbutton1:
                    goBack();
                    break;
                case MouseButton.Xbutton2:
                    Transition(LastMenu);
                    break;
            }
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey key && key.Pressed)
        {
            switch (key.Keycode)
            {
                case Key.Escape:
                    goBack();
                    break;
            }
        }
    }

    private void updatePPButton() => ppButton.Text = $"{PPDatabase.TotalPP():N0}pp";

    private void goBack()
    {
        if (PPPanel.Shown)
        {
            PPPanel.Back();
            return;
        }

        // In a room, osu!-style: song select goes back to the lobby, and the lobby asks before leaving
        if (Lobby.InRoom && CurrentMenu == MultiplayerMenu)
        {
            MultiplayerMenu.ToggleLeavePrompt();
            return;
        }

        if (Lobby.InRoom && CurrentMenu == PlayMenu)
        {
            Transition(MultiplayerMenu);
            return;
        }

        Transition(HomeMenu);
    }

    public override void Load()
    {
        base.Load();

        DisplayServer.WindowSetVsyncMode(
            SettingsManager.Instance.Settings.VSyncMenus ? DisplayServer.VSyncMode.Adaptive : DisplayServer.VSyncMode.Disabled
        );

        // Apply any map selection that was deferred while menu was off-tree (e.g. import from another scene)
        MapInfo.ApplyPendingSelection();

        MapInfo.InfoContainer?.Refresh();
        SceneManager.Space?.UpdateState(false);

        // Gameplay and the results screen play the song at the play's speed, back here it follows the chosen speed
        SoundManager.Song.PitchScale = (float)Lobby.Speed;

        var map = MapManager.Selected.Value;

        if (map != null)
        {
            SceneManager.Space?.UpdateMap(map);
        }

        SoundManager.RefreshMenuMusicPlayback();

        updatePPButton();

        // Coming back from a match lands in the lobby, like osu!
        if (Lobby.InRoom)
        {
            Transition(MultiplayerMenu, true);
            Lobby.RefreshRoom();
        }

        // Patch notes for a new version, once
        if (!Lobby.InRoom)
            Callable.From(ChangelogPanel.ShowIfUnread).CallDeferred();

        // Back from gameplay the mouse may still be hidden or captured (a playtest skips the results screen)
        MenuCursor.Instance?.UpdateVisible(SettingsManager.Instance.Settings.UseCursorInMenus.Value);

        // Back from a playtest started in the map editor
        Callable.From(MapEditor.ReturnFromPlaytest).CallDeferred();

        if (SettingsManager.Instance.Settings.AutoplayJukebox.Value && !SoundManager.Song.Playing && SoundManager.Map != null)
        {
            SoundManager.PlayJukebox(SoundManager.JukeboxIndex);
        }
    }

    public override void _Process(double delta)
    {
        if (Rhythia.Quitting && SoundManager.Song.VolumeDb > float.NegativeInfinity)
        {
            SoundManager.Song.VolumeDb = Mathf.Lerp(SoundManager.Song.VolumeDb, -80f, (float)delta * 2);
        }
    }

    public void Transition(Panel menu, bool instant = false)
    {
        if (CurrentMenu == menu)
        {
            return;
        }

        LastMenu = CurrentMenu;
        CurrentMenu = menu;

        // Grey out the top bar button of the menu we're on, if it has one
        if (topBarButtonsContainer.HasNode(new(LastMenu.Name)))
        {
            topBarButtonsContainer.GetNode<Button>(new(LastMenu.Name)).Disabled = false;
        }

        if (topBarButtonsContainer.HasNode(new(CurrentMenu.Name)))
        {
            topBarButtonsContainer.GetNode<Button>(new(CurrentMenu.Name)).Disabled = true;
        }

        double tweenTime = instant ? 0 : 0.15;

        Tween outTween = CreateTween().SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
        outTween.TweenProperty(LastMenu, "modulate", Color.Color8(255, 255, 255, 0), tweenTime);
        outTween.TweenCallback(
            Callable.From(() =>
            {
                LastMenu.Visible = false;
            })
        );

        CurrentMenu.Visible = true;

        Tween inTween = CreateTween().SetTrans(Tween.TransitionType.Quad);
        inTween.TweenProperty(CurrentMenu, "modulate", Color.Color8(255, 255, 255), tweenTime);

        SoundManager.RefreshMenuMusicPlayback();
    }
}
