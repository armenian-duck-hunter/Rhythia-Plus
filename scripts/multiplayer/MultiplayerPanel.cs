using Godot;

/// <summary>
/// Host/join popup and room view for the main menu
/// </summary>
public partial class MultiplayerPanel : PanelContainer
{
    private static string configPath => $"{Constants.USER_FOLDER}/multiplayer.cfg";

    private VBoxContainer content;
    private bool rebuildQueued = false;

    // Offline view
    private LineEdit nameInput;
    private LineEdit addressInput;
    private SpinBox portInput;

    // Room view
    private Label statusLabel;
    private Label mapLabel;
    private VBoxContainer playerList;
    private Button actionButton;

    public override void _Ready()
    {
        AnchorLeft = 1;
        AnchorRight = 1;
        OffsetLeft = -340;
        OffsetRight = -16;
        OffsetTop = 80;
        GrowHorizontal = GrowDirection.Begin;
        Visible = false;

        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.06f, 0.06f, 0.92f),
            ContentMarginLeft = 16,
            ContentMarginRight = 16,
            ContentMarginTop = 12,
            ContentMarginBottom = 12,
        };
        style.SetCornerRadiusAll(10);
        AddThemeStyleboxOverride("panel", style);

        content = new VBoxContainer();
        content.AddThemeConstantOverride("separation", 8);
        AddChild(content);

        Lobby.RoomUpdated += queueRebuild;
        TreeExiting += () => Lobby.RoomUpdated -= queueRebuild;

        Lobby.Instance.MapChanged += _ =>
        {
            if (Lobby.InRoom)
                queueRebuild();
        };

        rebuild();
    }

    // Deferred so we never free a button from inside its own Pressed handler
    private void queueRebuild()
    {
        if (rebuildQueued)
            return;

        rebuildQueued = true;
        Callable.From(rebuild).CallDeferred();
    }

    private void rebuild()
    {
        rebuildQueued = false;

        foreach (var child in content.GetChildren())
        {
            content.RemoveChild(child);
            child.QueueFree();
        }

        switch (Lobby.State)
        {
            case Lobby.NetState.Offline:
                buildOffline();
                break;
            case Lobby.NetState.Connecting:
                content.AddChild(header("Multiplayer"));
                content.AddChild(new Label { Text = $"Connecting to {Lobby.HostAddress}..." });
                content.AddChild(button("Cancel", () => Lobby.Disconnect(false)));
                break;
            case Lobby.NetState.Connected:
                buildRoom();
                break;
        }
    }

    private void buildOffline()
    {
        var config = new ConfigFile();
        config.Load(configPath);

        content.AddChild(header("Multiplayer"));

        content.AddChild(new Label { Text = "Name" });
        nameInput = new LineEdit { Text = config.GetValue("multiplayer", "name", "Player").AsString(), MaxLength = 24 };
        content.AddChild(nameInput);

        content.AddChild(new HSeparator());

        content.AddChild(new Label { Text = "Join (ip:port)" });
        addressInput = new LineEdit
        {
            Text = config.GetValue("multiplayer", "address", $"127.0.0.1:{Lobby.DEFAULT_PORT}").AsString(),
            PlaceholderText = $"127.0.0.1:{Lobby.DEFAULT_PORT}",
        };
        addressInput.TextSubmitted += _ => join();
        content.AddChild(addressInput);
        content.AddChild(button("Join", join));

        content.AddChild(new HSeparator());

        var hostRow = new HBoxContainer();
        hostRow.AddChild(new Label { Text = "Host on port", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        portInput = new SpinBox
        {
            MinValue = 1024,
            MaxValue = 65535,
            Value = config.GetValue("multiplayer", "port", Lobby.DEFAULT_PORT).AsInt32(),
        };
        hostRow.AddChild(portInput);
        content.AddChild(hostRow);
        content.AddChild(button("Host", host));

        content.AddChild(
            new Label
            {
                Text = "Hosting needs the port forwarded (UDP), or everyone on the same LAN / VPN (Tailscale, ZeroTier, Radmin).",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                Modulate = new Color(1, 1, 1, 0.6f),
                CustomMinimumSize = new Vector2(280, 0),
            }
        );
    }

    private void buildRoom()
    {
        content.AddChild(header(Lobby.IsHost ? "Hosting" : "In room"));

        statusLabel = new Label { Text = Lobby.IsHost ? $"Others join on your IP, {Lobby.HostAddress}" : $"Connected to {Lobby.HostAddress}" };
        statusLabel.Modulate = new Color(1, 1, 1, 0.6f);
        content.AddChild(statusLabel);

        mapLabel = new Label
        {
            Text = Lobby.Map != null ? $"Map: {Lobby.Map.PrettyTitle}" : "Map: (host hasn't picked one)",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(280, 0),
        };
        content.AddChild(mapLabel);

        content.AddChild(new HSeparator());

        playerList = new VBoxContainer();
        content.AddChild(playerList);

        foreach (var player in Lobby.Players)
        {
            string status;

            if (player.Id == 1)
                status = "host";
            else if (player.Download >= 0 && !player.HasMap)
                status = $"downloading {player.Download * 100:F0}%";
            else if (!player.HasMap)
                status = "no map";
            else
                status = player.Ready ? "ready" : "not ready";

            var row = new HBoxContainer();
            var nameLabel = new Label { Text = player.Name, SizeFlagsHorizontal = SizeFlags.ExpandFill };

            if (player.Id == Lobby.LocalId)
                nameLabel.AddThemeColorOverride("font_color", new Color(1, 0.85f, 0.4f));

            var statusText = new Label { Text = status };
            statusText.AddThemeColorOverride(
                "font_color",
                status == "ready" || status == "host" ? new Color(0.5f, 1, 0.6f) : new Color(1, 1, 1, 0.6f)
            );

            row.AddChild(nameLabel);
            row.AddChild(statusText);
            playerList.AddChild(row);
        }

        content.AddChild(new HSeparator());

        string actionText;

        if (Lobby.IsHost)
        {
            actionText = "Start match";
        }
        else
        {
            actionText = Lobby.LocalPlayer?.Ready == true ? "Unready" : "Ready";
        }

        actionButton = button(actionText, Lobby.PlayPressed);
        content.AddChild(actionButton);

        content.AddChild(
            new Label
            {
                Text = Lobby.IsHost
                    ? "Pick a map and mods as usual. Pressing play starts the match once everyone is ready."
                    : "The host picks the map and mods. Press play (or Ready) when you're set.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                Modulate = new Color(1, 1, 1, 0.6f),
                CustomMinimumSize = new Vector2(280, 0),
            }
        );

        content.AddChild(button("Leave", () => Lobby.Disconnect()));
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

    private void host()
    {
        saveConfig();
        Lobby.Host(nameInput.Text, (int)portInput.Value);
    }

    private void join()
    {
        saveConfig();
        Lobby.Join(nameInput.Text, addressInput.Text);
    }

    private static Label header(string text)
    {
        var label = new Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", 20);
        return label;
    }

    private static Button button(string text, System.Action onPressed)
    {
        var button = new Button { Text = text, MouseDefaultCursorShape = CursorShape.PointingHand };
        button.Pressed += onPressed;
        return button;
    }
}
