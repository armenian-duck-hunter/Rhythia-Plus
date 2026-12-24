using System.Collections.Generic;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// Our own Steam friends list, so nobody needs the Steam overlay. Online friends only, the ones in your room and
/// playing Rhythia+ first. Click a friend to invite them to your room. Placeholder styling
/// </summary>
public partial class SteamFriendsPanel : Control
{
    private const double refresh_interval = 3;

    private VBoxContainer rows;
    private Label emptyLabel;
    private LineEdit search;
    private double refreshTimer = 0;

    // Rows currently shown, so a picture that finishes downloading can drop into place
    private readonly Dictionary<long, (TextureRect Avatar, ColorRect Placeholder)> avatars = [];

    // Who we've invited this session, so the row says so instead of inviting again by accident
    private static readonly HashSet<long> invited = [];
    private static long invitedForLobby = 0;

    public override void _Ready()
    {
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.6f), MouseFilter = MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        dim.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
                Close();
        };
        AddChild(dim);

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);

        var card = S.Card(S.BACKGROUND, 24, 20);
        card.CustomMinimumSize = new Vector2(520, 0);
        center.AddChild(card);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 12);
        card.AddChild(column);

        var header = new HBoxContainer();
        var title = S.Label("Invite friends", 24, S.BLACK);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);
        header.AddChild(S.Button("Close", Close, new Color(1, 1, 1, 0.1f), minWidth: 90, height: 36));
        column.AddChild(header);

        search = new LineEdit { PlaceholderText = "Search friends", CustomMinimumSize = new Vector2(0, 38) };
        search.TextChanged += _ => refresh();
        column.AddChild(S.SharpInput(search));

        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, 380),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        column.AddChild(scroll);

        rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(rows);

        emptyLabel = S.Label("", 15, S.MEDIUM, S.DIM);
        emptyLabel.HorizontalAlignment = HorizontalAlignment.Center;
        emptyLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(emptyLabel);
    }

    public void Open()
    {
        if (invitedForLobby != SteamNet.LobbyId)
        {
            invited.Clear();
            invitedForLobby = SteamNet.LobbyId;
        }

        search.Text = "";
        Visible = true;
        refreshTimer = 0;
        refresh();
        search.GrabFocus();
    }

    public void Close()
    {
        Visible = false;
        search.ReleaseFocus();
    }

    public override void _Process(double delta)
    {
        if (!Visible)
            return;

        // The room can go away underneath us
        if (SteamNet.LobbyId == 0)
        {
            Close();
            return;
        }

        refreshTimer += delta;

        if (refreshTimer >= refresh_interval)
        {
            refreshTimer = 0;
            refresh();
        }
    }

    // Before the menu's own input, so Escape closes this instead of leaving the room
    public override void _Input(InputEvent @event)
    {
        if (Visible && @event is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _EnterTree() => SteamNet.AvatarLoaded += onAvatarLoaded;

    public override void _ExitTree() => SteamNet.AvatarLoaded -= onAvatarLoaded;

    private void onAvatarLoaded(long steamId)
    {
        if (!avatars.TryGetValue(steamId, out var row) || !IsInstanceValid(row.Avatar))
            return;

        row.Avatar.Texture = SteamNet.Avatar(steamId);
        row.Placeholder.Visible = row.Avatar.Texture == null;
    }

    private void refresh()
    {
        S.Clear(rows);
        avatars.Clear();

        string filter = search.Text.Trim();
        int shown = 0;

        foreach (var friend in SteamNet.Friends())
        {
            if (filter != "" && !friend.Name.Contains(filter, System.StringComparison.OrdinalIgnoreCase))
                continue;

            rows.AddChild(buildRow(friend));
            shown++;
        }

        emptyLabel.Visible = shown == 0;
        emptyLabel.Text = filter != "" ? "No friends match that" : "None of your Steam friends are online";
    }

    private Control buildRow(SteamNet.Friend friend)
    {
        var card = S.Card(S.CARD_LIGHT, 14, 8);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        card.AddChild(row);

        var statusColor = friend.Status switch
        {
            SteamNet.FriendStatus.InYourRoom => S.GREEN,
            SteamNet.FriendStatus.InGame => S.BLUE,
            _ => S.DIM,
        };

        // Profile picture with a status-colored strip under it, a placeholder until Steam has the picture
        var avatarBox = new VBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        avatarBox.AddThemeConstantOverride("separation", 0);
        var avatar = new TextureRect
        {
            Texture = SteamNet.Avatar(friend.Id),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            CustomMinimumSize = new Vector2(40, 40),
        };
        var placeholder = new ColorRect { Color = new Color(1, 1, 1, 0.08f), MouseFilter = MouseFilterEnum.Ignore };
        placeholder.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        placeholder.Visible = avatar.Texture == null;
        avatar.AddChild(placeholder);
        avatarBox.AddChild(avatar);
        avatarBox.AddChild(new ColorRect { Color = statusColor, CustomMinimumSize = new Vector2(40, 3) });
        row.AddChild(avatarBox);
        avatars[friend.Id] = (avatar, placeholder);

        var text = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        text.AddThemeConstantOverride("separation", 0);
        var name = S.Label(friend.Name, 17, S.BOLD);
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        name.ClipText = true;
        text.AddChild(name);
        text.AddChild(S.Label(friend.Detail, 13, S.MEDIUM, statusColor));
        row.AddChild(text);

        bool inRoom = friend.Status == SteamNet.FriendStatus.InYourRoom;
        bool sent = invited.Contains(friend.Id);
        var button = S.Button(inRoom ? "Joined" : sent ? "Invited" : "Invite", null, inRoom || sent ? new Color(1, 1, 1, 0.1f) : S.ACCENT, minWidth: 110, height: 36);
        button.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        button.Disabled = inRoom || sent;
        button.Pressed += () =>
        {
            if (SteamNet.Invite(friend.Id))
            {
                invited.Add(friend.Id);
                button.Text = "Invited";
                button.Disabled = true;
                _ = ToastNotification.Notify($"Invited {friend.Name}");
            }
            else
            {
                _ = ToastNotification.Notify($"Couldn't invite {friend.Name}", 1);
            }
        };
        row.AddChild(button);

        return card;
    }
}
