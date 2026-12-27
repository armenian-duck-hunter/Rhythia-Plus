using System.Linq;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// Main menu page for multiplayer: host/join when offline, the room lobby when connected
/// </summary>
public partial class MultiplayerMenu : Panel
{
    private static string configPath => $"{Constants.USER_FOLDER}/multiplayer.cfg";

    private Control offlineView;
    private Control connectingView;
    private Control roomView;
    private bool refreshQueued = false;

    private const float top_bar_height = 72;
    private const float bottom_bar_height = 72;

    private Control content;
    private MarginContainer margin;
    private Control leavePrompt;
    private Label leavePromptText;

    // Offline
    private LineEdit nameInput;
    private LineEdit addressInput;
    private SpinBox portInput;
    private LineEdit steamLobbyInput;

    // Room, Steam only
    private Button copyLobbyButton;
    private Button inviteButton;
    private SteamFriendsPanel friendsPanel;
    private SteamInvitesPanel invitesPanel;
    private Button invitesButton;

    // Connecting
    private Label connectingLabel;

    // Room
    private Label roomTitle;
    private Label roomSubtitle;
    private Label playerCount;
    private HBoxContainer modeSwitch;
    private Control queueCard;
    private Label queueCaption;
    private VBoxContainer queueRows;
    private Label mapCaption;
    private VBoxContainer playerRows;
    private TextureRect mapCover;
    private TextureRect mapCoverFrame;
    private Label mapTitle;
    private Label mapMappers;
    private HBoxContainer mapDetails;
    private Button changeMapButton;
    private Button removeCurrentButton;
    private HBoxContainer settingsRow;
    private RichTextLabel chatLog;
    private LineEdit chatInput;
    private Label footerStatus;
    private Button actionButton;

    public override void _Ready()
    {
        Name = "Multiplayer";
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

        margin = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", 32);
        margin.AddThemeConstantOverride("margin_right", 32);
        content.AddChild(margin);

        Resized += updateLayout;
        Callable.From(updateLayout).CallDeferred();

        offlineView = buildOfflineView();
        connectingView = buildConnectingView();
        roomView = buildRoomView();

        margin.AddChild(offlineView);
        margin.AddChild(connectingView);
        margin.AddChild(roomView);

        leavePrompt = buildLeavePrompt();
        content.AddChild(leavePrompt);

        friendsPanel = new SteamFriendsPanel();
        content.AddChild(friendsPanel);

        invitesPanel = new SteamInvitesPanel();
        invitesPanel.Accepted += lobbyId =>
        {
            invitesPanel.Close();
            saveConfig();
            Lobby.JoinSteam(nameInput.Text, lobbyId);
        };
        content.AddChild(invitesPanel);

        Lobby.Instance.MapChanged += _ => queueRefresh();
        Lobby.Instance.SpeedChanged += _ => queueRefresh();
        Lobby.Instance.StartFromChanged += _ => queueRefresh();
        Lobby.Instance.CameraModeChanged += _ => queueRefresh();
        Lobby.Instance.ModifiersChanged += _ => queueRefresh();

        refresh();
    }

    // The main menu leaves the tree during matches and is reused after, so (re)subscribe on every entry
    public override void _EnterTree()
    {
        Lobby.RoomUpdated += queueRefresh;
        Lobby.ChatReceived += appendChat;
        SteamNet.AvatarLoaded += onAvatarLoaded;
        SteamNet.InvitesChanged += updateInvitesButton;
        updateInvitesButton();

        if (chatLog == null)
            return;

        // Catch up on anything that happened while we were away
        chatLog.Clear();

        foreach (var message in Lobby.Chat)
            appendChat(message);

        queueRefresh();
    }

    public override void _ExitTree()
    {
        Lobby.RoomUpdated -= queueRefresh;
        Lobby.ChatReceived -= appendChat;
        SteamNet.AvatarLoaded -= onAvatarLoaded;
        SteamNet.InvitesChanged -= updateInvitesButton;
    }

    private void updateLayout()
    {
        if (Size.X <= 0 || Size.Y <= 0)
            return;

        float scale = S.UiScale(Size);

        content.Position = Vector2.Zero;
        content.Scale = new Vector2(scale, scale);
        content.Size = Size / scale;

        // The top bar and jukebox bar aren't scaled, so keep clear of their real height
        margin.AddThemeConstantOverride("margin_top", Mathf.CeilToInt((top_bar_height + 16) / scale));
        margin.AddThemeConstantOverride("margin_bottom", Mathf.CeilToInt((bottom_bar_height + 16) / scale));
    }

    private void onAvatarLoaded(long steamId)
    {
        if (Lobby.Players.Any(p => p.SteamId == steamId))
            queueRefresh();
    }

    // Deferred so we never free a button from inside its own Pressed handler
    private void queueRefresh()
    {
        if (refreshQueued)
            return;

        refreshQueued = true;
        Callable.From(refresh).CallDeferred();
    }

    private void refresh()
    {
        refreshQueued = false;

        if (Lobby.State != Lobby.NetState.Connected)
            leavePrompt.Visible = false;

        // Don't carry the last room's chat into the next one
        if (Lobby.State != Lobby.NetState.Connected)
            chatLog.Clear();

        offlineView.Visible = Lobby.State == Lobby.NetState.Offline;
        connectingView.Visible = Lobby.State == Lobby.NetState.Connecting;
        roomView.Visible = Lobby.State == Lobby.NetState.Connected;

        switch (Lobby.State)
        {
            case Lobby.NetState.Connecting:
                connectingLabel.Text = Lobby.HostAddress == "Steam" ? "Creating Steam lobby..." : $"Connecting to {Lobby.HostAddress}...";
                break;
            case Lobby.NetState.Connected:
                refreshRoom();
                break;
        }
    }

    #region Leave prompt

    /// <summary>
    /// Escape in the lobby asks before leaving, pressing it again cancels
    /// </summary>
    public void ToggleLeavePrompt()
    {
        if (leavePrompt.Visible)
        {
            leavePrompt.Visible = false;
            return;
        }

        if (!Lobby.InRoom)
            return;

        leavePromptText.Text = Lobby.IsHost ? "The room will close for everyone." : "";
        leavePromptText.Visible = Lobby.IsHost;
        leavePrompt.Visible = true;
    }

    private Control buildLeavePrompt()
    {
        var root = new Control { Visible = false };
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        // Swallows clicks so the lobby underneath can't be used while asking
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.6f), MouseFilter = MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        root.AddChild(dim);

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        root.AddChild(center);

        var card = S.Card(S.BACKGROUND, 28, 24);
        card.CustomMinimumSize = new Vector2(460, 0);
        center.AddChild(card);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 16);
        card.AddChild(column);

        column.AddChild(S.Label("Leave the lobby?", 24, S.BLACK));

        leavePromptText = S.Label("", 15, S.REGULAR, S.DIM);
        leavePromptText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(leavePromptText);

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 12);
        column.AddChild(buttons);

        var stay = S.Button("Stay", () => leavePrompt.Visible = false, new Color(1, 1, 1, 0.12f), height: 44);
        stay.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(stay);

        var leave = S.Button(
            "Leave",
            () =>
            {
                leavePrompt.Visible = false;
                Lobby.Disconnect();
            },
            S.RED.Darkened(0.25f),
            height: 44
        );
        leave.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(leave);

        return root;
    }

    #endregion

    #region Offline

    private Control buildOfflineView()
    {
        var config = new ConfigFile();
        config.Load(configPath);

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        var card = S.Card(padX: 40, padY: 32);
        card.CustomMinimumSize = new Vector2(860, 0);
        center.AddChild(card);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 18);
        card.AddChild(column);

        column.AddChild(S.Label("MULTIPLAYER", 30, S.BLACK));

        var nameColumn = new VBoxContainer();
        nameColumn.AddChild(S.Label("YOUR NAME", 12, S.BOLD, S.FAINT));
        nameInput = new LineEdit
        {
            Text = config.GetValue("multiplayer", "name", "Player").AsString(),
            MaxLength = 24,
            CustomMinimumSize = new Vector2(0, 40),
        };
        nameColumn.AddChild(S.SharpInput(nameInput));
        column.AddChild(nameColumn);

        var options = new HBoxContainer();
        options.AddThemeConstantOverride("separation", 16);
        column.AddChild(options);

        // Join
        var joinCard = S.Card(S.CARD_LIGHT, 20, 18);
        joinCard.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var join = new VBoxContainer();
        join.AddThemeConstantOverride("separation", 10);
        joinCard.AddChild(join);

        join.AddChild(S.Label("Join a room", 20, S.BOLD));
        addressInput = new LineEdit
        {
            Text = config.GetValue("multiplayer", "address", $"127.0.0.1:{Lobby.DEFAULT_PORT}").AsString(),
            PlaceholderText = $"127.0.0.1:{Lobby.DEFAULT_PORT}",
            CustomMinimumSize = new Vector2(0, 40),
        };
        addressInput.TextSubmitted += _ => joinPressed();
        join.AddChild(S.SharpInput(addressInput));
        join.AddChild(S.Button("Join", joinPressed, S.ACCENT));
        options.AddChild(joinCard);

        // Host
        var hostCard = S.Card(S.CARD_LIGHT, 20, 18);
        hostCard.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var host = new VBoxContainer();
        host.AddThemeConstantOverride("separation", 10);
        hostCard.AddChild(host);

        host.AddChild(S.Label("Host a room", 20, S.BOLD));

        var portRow = new HBoxContainer();
        portRow.AddChild(S.Label("Port", 16, S.MEDIUM, S.DIM));
        portRow.GetChild<Label>(0).SizeFlagsHorizontal = SizeFlags.ExpandFill;
        portInput = new SpinBox
        {
            MinValue = 1024,
            MaxValue = 65535,
            Value = config.GetValue("multiplayer", "port", Lobby.DEFAULT_PORT).AsInt32(),
            CustomMinimumSize = new Vector2(120, 40),
        };
        portRow.AddChild(S.SharpInput(portInput));
        host.AddChild(portRow);
        host.AddChild(S.Button("Host", hostPressed, new Color(1, 1, 1, 0.12f)));
        options.AddChild(hostCard);

        column.AddChild(buildSteamCard());

        return center;
    }

    private Control buildSteamCard()
    {
        var card = S.Card(S.CARD_LIGHT, 20, 18);
        var steam = new VBoxContainer();
        steam.AddThemeConstantOverride("separation", 10);
        card.AddChild(steam);

        var header = new HBoxContainer();
        header.AddChild(S.Label("Steam", 20, S.BOLD));
        var status = S.Label(SteamNet.Available ? $"Signed in as {SteamNet.PersonaName}" : "Steam isn't running", 14, S.MEDIUM, S.DIM);
        status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        status.HorizontalAlignment = HorizontalAlignment.Right;
        status.VerticalAlignment = VerticalAlignment.Center;
        status.SizeFlagsVertical = SizeFlags.Fill;
        header.AddChild(status);
        steam.AddChild(header);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        steam.AddChild(row);

        steamLobbyInput = new LineEdit
        {
            PlaceholderText = "Lobby ID",
            CustomMinimumSize = new Vector2(0, 40),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Editable = SteamNet.Available,
        };
        steamLobbyInput.TextSubmitted += _ => steamJoinPressed();
        row.AddChild(S.SharpInput(steamLobbyInput));

        var join = S.Button("Join", steamJoinPressed, S.ACCENT, minWidth: 120);
        invitesButton = S.Button("Invites", () => invitesPanel.Open(), new Color(1, 1, 1, 0.12f), minWidth: 130);
        var host = S.Button("Host on Steam", steamHostPressed, new Color(1, 1, 1, 0.12f), minWidth: 180);
        join.Disabled = invitesButton.Disabled = host.Disabled = !SteamNet.Available;
        row.AddChild(join);
        row.AddChild(invitesButton);
        row.AddChild(host);
        updateInvitesButton();

        return card;
    }

    /// <summary>
    /// The name saved from the multiplayer menu, for joins that start outside it (Steam invites)
    /// </summary>
    public static string SavedName()
    {
        var config = new ConfigFile();
        config.Load(configPath);

        return config.GetValue("multiplayer", "name", "").AsString();
    }

    private void updateInvitesButton()
    {
        if (invitesButton == null || !IsInstanceValid(invitesButton))
            return;

        int count = SteamNet.Invites.Count;
        invitesButton.Text = count > 0 ? $"Invites ({count})" : "Invites";
        S.Colorize(invitesButton, count > 0 ? S.BLUE : new Color(1, 1, 1, 0.12f));
    }

    private void steamHostPressed()
    {
        saveConfig();
        Lobby.HostSteam(nameInput.Text);
    }

    private void steamJoinPressed()
    {
        if (!SteamNet.TryParseLobbyId(steamLobbyInput.Text, out long lobbyId))
        {
            _ = ToastNotification.Notify("Paste a Steam lobby ID first", 1);
            return;
        }

        saveConfig();
        Lobby.JoinSteam(nameInput.Text, lobbyId);
    }

    private void saveConfig()
    {
        var config = new ConfigFile();
        config.Load(configPath);
        config.SetValue("multiplayer", "name", nameInput.Text);
        config.SetValue("multiplayer", "address", addressInput.Text);
        config.SetValue("multiplayer", "port", (int)portInput.Value);
        config.Save(configPath);
    }

    private void hostPressed()
    {
        saveConfig();
        Lobby.Host(nameInput.Text, (int)portInput.Value);
    }

    private void joinPressed()
    {
        saveConfig();
        Lobby.Join(nameInput.Text, addressInput.Text);
    }

    private Control buildConnectingView()
    {
        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 16);
        center.AddChild(column);

        connectingLabel = S.Label("Connecting...", 24, S.BOLD);
        connectingLabel.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(connectingLabel);
        column.AddChild(S.Button("Cancel", () => Lobby.Disconnect(false), new Color(1, 1, 1, 0.12f), minWidth: 160));

        return center;
    }

    #endregion

    #region Room

    private Control buildRoomView()
    {
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 16);

        // Header
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 12);
        root.AddChild(header);

        var titles = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        titles.AddThemeConstantOverride("separation", 0);
        roomTitle = S.Label("Room", 30, S.BLACK);
        roomSubtitle = S.Label("", 14, S.REGULAR, S.DIM);
        titles.AddChild(roomTitle);
        titles.AddChild(roomSubtitle);
        header.AddChild(titles);

        modeSwitch = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        modeSwitch.AddThemeConstantOverride("separation", 4);
        header.AddChild(modeSwitch);

        playerCount = S.Pill("1 / 16", S.DIM, 14);
        header.AddChild(playerCount);

        // Body
        var body = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 16);
        root.AddChild(body);

        var left = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 16);
        left.AddChild(buildPlayersCard());
        left.AddChild(queueCard = buildQueueCard());
        body.AddChild(left);

        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.4f };
        right.AddThemeConstantOverride("separation", 16);
        right.AddChild(buildMapCard());
        right.AddChild(buildSettingsCard());
        right.AddChild(buildChatCard());
        body.AddChild(right);

        // Footer
        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 16);
        root.AddChild(footer);

        footer.AddChild(S.Button("Leave room", () => Lobby.Disconnect(), new Color(1, 1, 1, 0.1f), minWidth: 140, height: 48));

        copyLobbyButton = S.Button(
            "Copy lobby ID",
            () =>
            {
                SteamNet.CopyLobbyId();
                _ = ToastNotification.Notify("Lobby ID copied");
            },
            new Color(1, 1, 1, 0.1f),
            minWidth: 160,
            height: 48
        );
        footer.AddChild(copyLobbyButton);

        inviteButton = S.Button("Invite", () => friendsPanel.Open(), new Color(1, 1, 1, 0.1f), minWidth: 120, height: 48);
        footer.AddChild(inviteButton);

        footerStatus = S.Label("", 15, S.MEDIUM, S.DIM);
        footerStatus.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        footerStatus.HorizontalAlignment = HorizontalAlignment.Right;
        footerStatus.VerticalAlignment = VerticalAlignment.Center;
        footerStatus.SizeFlagsVertical = SizeFlags.Fill;
        footer.AddChild(footerStatus);

        actionButton = S.Button("Ready", Lobby.ReadyOrStart, S.GREEN, 18, 260, 48);
        footer.AddChild(actionButton);

        return root;
    }

    private Control buildPlayersCard()
    {
        var card = S.Card();
        card.SizeFlagsVertical = SizeFlags.ExpandFill;

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 10);
        card.AddChild(column);

        column.AddChild(S.Label("PLAYERS", 12, S.BOLD, S.FAINT));

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        playerRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        playerRows.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(playerRows);
        column.AddChild(scroll);

        return card;
    }

    private Control buildQueueCard()
    {
        var card = S.Card();
        card.SizeFlagsVertical = SizeFlags.ExpandFill;

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 10);
        card.AddChild(column);

        queueCaption = S.Label("UP NEXT", 12, S.BOLD, S.FAINT);
        column.AddChild(queueCaption);

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        queueRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        queueRows.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(queueRows);
        column.AddChild(scroll);

        return card;
    }

    private Control buildMapCard()
    {
        var card = S.Card(padX: 12, padY: 12);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 16);
        card.AddChild(row);

        // Same as song select: the skin's cover frame tinted to the difficulty, the cover inset inside it (the
        // placeholder logo when a map has no cover art)
        mapCoverFrame = new TextureRect
        {
            CustomMinimumSize = new Vector2(112, 112),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            Texture = SkinManager.Instance.Skin.MapInfoCoverBackgroundImage,
        };
        row.AddChild(mapCoverFrame);

        mapCover = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            ClipContents = true,
        };
        mapCover.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 4);
        mapCoverFrame.AddChild(mapCover);

        var info = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center };
        info.AddThemeConstantOverride("separation", 4);
        row.AddChild(info);

        mapCaption = S.Label("MAP", 12, S.BOLD, S.FAINT);
        info.AddChild(mapCaption);

        mapTitle = S.Label("", 22, S.BOLD);
        mapTitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        mapTitle.MaxLinesVisible = 2;
        mapTitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        info.AddChild(mapTitle);

        mapMappers = S.Label("", 14, S.REGULAR, S.DIM);
        mapMappers.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        info.AddChild(mapMappers);

        mapDetails = new HBoxContainer();
        mapDetails.AddThemeConstantOverride("separation", 6);
        info.AddChild(mapDetails);

        var actions = new VBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkEnd };
        actions.AddThemeConstantOverride("separation", 6);
        row.AddChild(actions);

        removeCurrentButton = S.Button(
            "Remove",
            () =>
            {
                if (Lobby.Room?.Current is QueueItem current)
                    Lobby.RemoveFromQueue(current.Id);
            },
            S.RED.Darkened(0.4f),
            14,
            height: 36
        );
        removeCurrentButton.TooltipText = "Remove this map from the queue";
        actions.AddChild(removeCurrentButton);

        changeMapButton = S.Button("Change map", openSongSelect, new Color(1, 1, 1, 0.12f), 14, height: 36);
        actions.AddChild(changeMapButton);

        return card;
    }

    private Control buildSettingsCard()
    {
        var card = S.Card(padX: 20, padY: 12);

        settingsRow = new HBoxContainer();
        settingsRow.AddThemeConstantOverride("separation", 32);
        card.AddChild(settingsRow);

        return card;
    }

    private Control buildChatCard()
    {
        var card = S.Card();
        card.SizeFlagsVertical = SizeFlags.ExpandFill;

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 8);
        card.AddChild(column);

        column.AddChild(S.Label("CHAT", 12, S.BOLD, S.FAINT));

        chatLog = new RichTextLabel
        {
            BbcodeEnabled = true,
            ScrollFollowing = true,
            SelectionEnabled = true,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 80),
        };
        chatLog.AddThemeFontOverride("normal_font", S.REGULAR);
        chatLog.AddThemeFontOverride("bold_font", S.BOLD);
        chatLog.AddThemeFontOverride("italics_font", S.REGULAR);
        chatLog.AddThemeFontSizeOverride("normal_font_size", 15);
        chatLog.AddThemeFontSizeOverride("bold_font_size", 15);
        chatLog.AddThemeFontSizeOverride("italics_font_size", 14);
        column.AddChild(chatLog);

        chatInput = new LineEdit
        {
            PlaceholderText = "Message",
            MaxLength = 300,
            CustomMinimumSize = new Vector2(0, 38),
        };
        chatInput.TextSubmitted += text =>
        {
            Lobby.SendChat(text);
            chatInput.Clear();
        };
        column.AddChild(S.SharpInput(chatInput, 15));

        return card;
    }

    private void refreshRoom()
    {
        var host = Lobby.Players.FirstOrDefault(p => p.Id == 1);
        var local = Lobby.LocalPlayer;

        roomTitle.Text = host != null ? $"{host.Name}'s room" : "Room";
        bool onSteam = SteamNet.LobbyId != 0;
        copyLobbyButton.Visible = inviteButton.Visible = onSteam;

        if (onSteam)
            roomSubtitle.Text = Lobby.IsHost ? "Friends join from Steam or with your lobby ID" : "Connected through Steam";
        else
            roomSubtitle.Text = Lobby.IsHost ? $"Friends join with your IP address on {Lobby.HostAddress}" : $"Connected to {Lobby.HostAddress}";
        playerCount.Text = $"{Lobby.Players.Count} / {Lobby.MAX_PLAYERS}";

        // Players
        S.Clear(playerRows);

        foreach (var player in Lobby.Players)
        {
            playerRows.AddChild(buildPlayerRow(player));
        }

        refreshModeSwitch();
        refreshQueue();
        refreshMap(Lobby.Room?.Current);
        refreshSettings(Lobby.Room?.Current);

        // Footer
        refreshAction(local);
    }

    private void refreshModeSwitch()
    {
        S.Clear(modeSwitch);

        if (!Lobby.IsHost)
        {
            modeSwitch.AddChild(S.Pill(Lobby.ModeName(Lobby.Mode).ToUpperInvariant(), S.DIM, 13));
            return;
        }

        foreach (var mode in new[] { QueueMode.HostOnly, QueueMode.AllPlayers, QueueMode.RoundRobin })
        {
            bool selected = Lobby.Mode == mode;
            var button = S.Button(
                Lobby.ModeName(mode),
                () => Lobby.SetQueueMode(mode),
                selected ? S.ACCENT : new Color(1, 1, 1, 0.08f),
                13,
                height: 34
            );
            button.TooltipText = mode switch
            {
                QueueMode.AllPlayers => "Anyone can queue maps, played in the order they're added",
                QueueMode.RoundRobin => "Anyone can queue maps, players take turns",
                _ => "Only the host picks maps",
            };
            modeSwitch.AddChild(button);
        }
    }

    private void refreshQueue()
    {
        queueCard.Visible = Lobby.Mode != QueueMode.HostOnly;

        if (!queueCard.Visible)
            return;

        var upcoming = Lobby.Room?.Upcoming ?? [];
        queueCaption.Text = upcoming.Count > 0 ? $"UP NEXT  ·  {upcoming.Count}" : "UP NEXT";

        S.Clear(queueRows);

        if (upcoming.Count == 0)
        {
            var empty = S.Label("Queue empty", 14, S.REGULAR, S.FAINT);
            empty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            queueRows.AddChild(empty);
            return;
        }

        for (int i = 0; i < upcoming.Count; i++)
        {
            queueRows.AddChild(buildQueueRow(upcoming[i], i + 1));
        }
    }

    private static Control buildQueueRow(QueueItem item, int position)
    {
        var card = new PanelContainer { CustomMinimumSize = new Vector2(0, 48) };
        card.AddThemeStyleboxOverride("panel", S.Box(S.CARD_LIGHT, 4, 12, 6));

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        card.AddChild(row);

        var index = S.Label($"{position}", 16, S.BLACK, S.FAINT);
        index.VerticalAlignment = VerticalAlignment.Center;
        index.SizeFlagsVertical = SizeFlags.Fill;
        row.AddChild(index);

        var info = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center };
        info.AddThemeConstantOverride("separation", 0);
        row.AddChild(info);

        var title = S.Label(item.Title, 15, S.MEDIUM);
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        title.ClipText = true;
        info.AddChild(title);

        string mods = item.Mods.Length > 0 ? $"  ·  {string.Join(", ", item.Mods)}" : "";
        string stars = item.Stars > 0 ? $"{PerformanceCalculator.StarsAtSpeed(item.Stars, item.Speed):F2}★  ·  " : "";
        var details = S.Label($"{stars}picked by {item.OwnerName}  ·  {item.Speed:0.00}x{mods}", 12, S.REGULAR, S.DIM);
        details.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        details.ClipText = true;
        info.AddChild(details);

        if (Lobby.CanRemove(item))
        {
            var remove = S.Button("✕", () => Lobby.RemoveFromQueue(item.Id), new Color(1, 1, 1, 0.06f), 14, 32, 32);
            remove.TooltipText = "Remove from queue";
            remove.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            row.AddChild(remove);
        }

        return card;
    }

    private void refreshMap(QueueItem item)
    {
        bool queueMode = Lobby.Mode != QueueMode.HostOnly;

        mapCaption.Text = queueMode ? "NOW UP" : "MAP";
        changeMapButton.Visible = queueMode || Lobby.IsHost;
        changeMapButton.Text = queueMode ? "Add map" : "Change map";

        // The host (or whoever queued it) can drop the map that's up next, the next queued one moves up
        removeCurrentButton.Visible = queueMode && item != null && Lobby.CanRemove(item);

        S.Clear(mapDetails);

        if (item == null)
        {
            mapCover.Texture = Map.DefaultCover;
            mapCoverFrame.SelfModulate = S.DIM;

            if (queueMode)
            {
                mapTitle.Text = "The queue is empty";
                mapMappers.Text = "No map queued";
            }
            else
            {
                mapTitle.Text = Lobby.IsHost ? "No map selected" : "Waiting for the host to pick a map";
                mapMappers.Text = Lobby.IsHost ? "Press Change map to pick one" : "";
            }

            return;
        }

        mapCover.Texture = Lobby.FindMap(item)?.Cover ?? Map.DefaultCover;
        mapCoverFrame.SelfModulate = Constants.DIFFICULTY_COLORS[System.Math.Clamp(item.Difficulty, 0, Constants.DIFFICULTY_COLORS.Length - 1)];
        mapTitle.Text = item.Title;
        mapMappers.Text = queueMode ? $"mapped by {item.Mappers}  ·  picked by {item.OwnerName}" : $"mapped by {item.Mappers}";

        var diffColor = Constants.DIFFICULTY_COLORS[System.Math.Clamp(item.Difficulty, 0, Constants.DIFFICULTY_COLORS.Length - 1)];
        mapDetails.AddChild(S.Pill(item.DifficultyName.ToUpperInvariant(), diffColor));
        mapDetails.AddChild(S.Pill(Util.String.FormatTime(item.Length / 1000.0 / item.Speed), S.DIM));

        // At the speed it was picked with, same as song select
        if (item.Stars > 0)
            mapDetails.AddChild(S.Pill($"{PerformanceCalculator.StarsAtSpeed(item.Stars, item.Speed):F2}★", S.YELLOW));
    }

    private void refreshSettings(QueueItem item)
    {
        S.Clear(settingsRow);

        if (item == null)
        {
            settingsRow.AddChild(setting("SPEED", "-"));
            settingsRow.AddChild(setting("MODS", "-"));
            return;
        }

        settingsRow.AddChild(setting("SPEED", $"{item.Speed:0.00}x"));
        settingsRow.AddChild(setting("CAMERA", item.CameraMode));

        if (item.StartFrom > 0)
            settingsRow.AddChild(setting("START FROM", Util.String.FormatTime(item.StartFrom / 1000)));

        var mods = new VBoxContainer();
        mods.AddThemeConstantOverride("separation", 2);
        mods.AddChild(S.Label("MODS", 11, S.BOLD, S.FAINT));

        if (item.Mods.Length == 0)
        {
            mods.AddChild(S.Label("None", 18, S.BOLD));
        }
        else
        {
            var icons = new HBoxContainer();
            icons.AddThemeConstantOverride("separation", 4);

            foreach (string name in item.Mods)
            {
                icons.AddChild(
                    new TextureRect
                    {
                        Texture = Util.Misc.GetModIcon(name),
                        CustomMinimumSize = new Vector2(26, 26),
                        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                        TooltipText = name,
                        Modulate = Rhythia.Modifiers.FirstOrDefault(mod => mod.Name == name)?.Color ?? Colors.White,
                    }
                );
            }

            mods.AddChild(icons);
        }

        settingsRow.AddChild(mods);
    }

    private void refreshAction(Player local)
    {
        int others = Lobby.Players.Count(p => p.Id != 1);
        int ready = others - Lobby.WaitingFor.Length;

        var current = Lobby.Room?.Current;

        if (Lobby.IsHost)
        {
            if (current == null)
            {
                setAction(Lobby.Mode == QueueMode.HostOnly ? "Pick a map first" : "Queue a map first", S.ACCENT, true);
                footerStatus.Text = "";
            }
            else if (local?.HasMap != true)
            {
                bool downloading = local?.Download >= 0;
                setAction(downloading ? $"Downloading {local.Download * 100:F0}%" : "Missing map", S.BLUE, true);
                footerStatus.Text = downloading ? $"Getting the map from {current.OwnerName}" : "";
            }
            else if (ready < others)
            {
                // The host can start anyway, players without the map sit the match out
                setAction($"Force start ({ready}/{others} ready)", S.ACCENT.Darkened(0.25f), false);
                footerStatus.Text = $"Not ready: {string.Join(", ", Lobby.WaitingFor.Select(p => p.Name))}";
            }
            else
            {
                setAction("Start match", S.ACCENT, false);
                footerStatus.Text = others == 0 ? "You're alone in here. Start anyway?" : "Everyone's ready!";
            }

            return;
        }

        if (local == null)
        {
            setAction("Ready", S.GREEN, true);
            footerStatus.Text = "";
        }
        else if (current == null)
        {
            setAction("Waiting for a map", S.BLUE, true);
            footerStatus.Text = Lobby.Mode == QueueMode.HostOnly ? "The host is picking a map" : "Queue a map with Add map";
        }
        else if (!local.HasMap)
        {
            bool downloading = local.Download >= 0;
            setAction(
                downloading ? $"Downloading {local.Download * 100:F0}%"
                    : current == null ? "Waiting for a map"
                    : "Missing map",
                S.BLUE,
                true
            );
            footerStatus.Text = downloading && current != null ? $"Getting the map from {current.OwnerName}" : "";
        }
        else if (local.Ready)
        {
            setAction("Not ready", new Color(1, 1, 1, 0.15f), false);
            footerStatus.Text = "Waiting for the host to start";
        }
        else
        {
            setAction("Ready", S.GREEN, false);
            footerStatus.Text = "Ready up when you're set";
        }
    }

    private void setAction(string text, Color color, bool disabled)
    {
        actionButton.Text = text;
        actionButton.Disabled = disabled;
        S.Colorize(actionButton, color);
    }

    private static Control setting(string caption, string value)
    {
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 2);
        column.AddChild(S.Label(caption, 11, S.BOLD, S.FAINT));
        column.AddChild(S.Label(value, 18, S.BOLD));

        return column;
    }

    private static Control buildPlayerRow(Player player)
    {
        string status;
        Color color;

        if (player.Playing && !player.Finished)
        {
            (status, color) = ("PLAYING", S.YELLOW);
        }
        else if (player.Id == 1)
        {
            (status, color) = ("", S.ACCENT);
        }
        else if (!player.HasMap && player.Download >= 0)
        {
            (status, color) = ($"DOWNLOADING {player.Download * 100:F0}%", S.BLUE);
        }
        else if (!player.HasMap)
        {
            (status, color) = ("NO MAP", S.RED);
        }
        else if (player.Ready)
        {
            (status, color) = ("READY", S.GREEN);
        }
        else
        {
            (status, color) = ("NOT READY", S.FAINT);
        }

        var card = new PanelContainer { CustomMinimumSize = new Vector2(0, 48) };
        card.AddThemeStyleboxOverride("panel", S.Box(S.CARD_LIGHT, 4, 0, 0));

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        card.AddChild(row);

        row.AddChild(new ColorRect { Color = color, CustomMinimumSize = new Vector2(4, 0) });

        // Steam players get their profile picture, it fills in on a later refresh if it's still downloading
        var avatar = SteamNet.Avatar(player.SteamId);

        if (avatar != null)
        {
            row.AddChild(
                new TextureRect
                {
                    Texture = avatar,
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                    CustomMinimumSize = new Vector2(32, 32),
                    SizeFlagsVertical = SizeFlags.ShrinkCenter,
                }
            );
        }

        var name = S.Label(player.Name, 17, S.MEDIUM);
        name.VerticalAlignment = VerticalAlignment.Center;
        name.SizeFlagsVertical = SizeFlags.Fill;
        row.AddChild(name);

        var pp = S.Label($"{player.TotalPP:N0}pp", 14, S.BOLD, S.DIM);
        pp.VerticalAlignment = VerticalAlignment.Center;
        pp.SizeFlagsVertical = SizeFlags.Fill;
        row.AddChild(pp);

        if (player.Id == 1)
            row.AddChild(S.Pill("HOST", S.ACCENT));

        if (player.Id == Lobby.LocalId)
            row.AddChild(S.Pill("YOU", S.YELLOW));

        row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

        if (status != "")
            row.AddChild(S.Pill(status, color));

        row.AddChild(new Control { CustomMinimumSize = new Vector2(4, 0) });

        return card;
    }

    private void appendChat(Lobby.ChatMessage message)
    {
        string text = message.Text.Replace("[", "[lb]");

        if (message.System)
        {
            chatLog.AppendText($"[i][color=#ffffff66]{text}[/color][/i]\n");
            return;
        }

        string name = message.Sender.Replace("[", "[lb]");
        chatLog.AppendText($"[b][color=#{nameColor(message.Sender).ToHtml(false)}]{name}[/color][/b]  {text}\n");
    }

    private static Color nameColor(string name)
    {
        // Stable per-name hue so people are easy to tell apart
        uint hash = 2166136261;

        foreach (char c in name)
            hash = (hash ^ c) * 16777619;

        return Color.FromHsv(hash % 360 / 360f, 0.55f, 1f);
    }

    private void openSongSelect()
    {
        if (SceneManager.Scene is MainMenu menu)
            menu.Transition(menu.PlayMenu);
    }

    #endregion
}
