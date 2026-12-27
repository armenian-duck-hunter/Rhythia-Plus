using System;
using System.Collections.Generic;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// Steam invites received this session, the newest from each friend. Rooms that closed drop out on their own.
/// Placeholder styling
/// </summary>
public partial class SteamInvitesPanel : Control
{
    /// <summary>
    /// The player picked an invite to accept: lobby ID
    /// </summary>
    public event Action<long> Accepted;

    private const double refresh_interval = 5;

    private VBoxContainer rows;
    private Label emptyLabel;
    private double refreshTimer = 0;
    private readonly Dictionary<long, TextureRect> avatars = [];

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
        var title = S.Label("Invites", 24, S.BLACK);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);
        header.AddChild(S.Button("Close", Close, new Color(1, 1, 1, 0.1f), minWidth: 90, height: 36));
        column.AddChild(header);

        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, 320),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        column.AddChild(scroll);

        rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(rows);

        emptyLabel = S.Label("No invites yet. When a Steam friend invites you, it shows up here", 15, S.MEDIUM, S.DIM);
        emptyLabel.HorizontalAlignment = HorizontalAlignment.Center;
        emptyLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(emptyLabel);
    }

    public override void _EnterTree()
    {
        SteamNet.InvitesChanged += onInvitesChanged;
        SteamNet.AvatarLoaded += onAvatarLoaded;
    }

    public override void _ExitTree()
    {
        SteamNet.InvitesChanged -= onInvitesChanged;
        SteamNet.AvatarLoaded -= onAvatarLoaded;
    }

    public void Open()
    {
        Visible = true;
        refreshTimer = 0;
        SteamNet.CheckInvites();
        refresh();
    }

    public void Close() => Visible = false;

    public override void _Process(double delta)
    {
        if (!Visible)
            return;

        // Keeps the "x minutes ago" current
        refreshTimer += delta;

        if (refreshTimer >= refresh_interval)
        {
            refreshTimer = 0;
            refresh();
        }
    }

    // Before the menu's own input, so Escape closes this instead of going back
    public override void _Input(InputEvent @event)
    {
        if (Visible && @event is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    private void onInvitesChanged()
    {
        if (Visible)
            Callable.From(refresh).CallDeferred();
    }

    private void onAvatarLoaded(long steamId)
    {
        if (avatars.TryGetValue(steamId, out var avatar) && IsInstanceValid(avatar))
            avatar.Texture = SteamNet.Avatar(steamId);
    }

    private void refresh()
    {
        S.Clear(rows);
        avatars.Clear();

        var invites = SteamNet.Invites;

        foreach (var invite in invites)
            rows.AddChild(buildRow(invite));

        emptyLabel.Visible = invites.Count == 0;
    }

    private static string ago(ulong receivedAt)
    {
        double seconds = (Time.GetTicksMsec() - receivedAt) / 1000.0;

        if (seconds < 60)
            return "just now";

        if (seconds < 3600)
            return $"{(int)(seconds / 60)}m ago";

        return $"{(int)(seconds / 3600)}h ago";
    }

    private Control buildRow(SteamNet.IncomingInvite invite)
    {
        var card = S.Card(S.CARD_LIGHT, 14, 8);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        card.AddChild(row);

        var avatar = new TextureRect
        {
            Texture = SteamNet.Avatar(invite.FromId),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            CustomMinimumSize = new Vector2(40, 40),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        var placeholder = new ColorRect { Color = new Color(1, 1, 1, 0.08f), MouseFilter = MouseFilterEnum.Ignore, ShowBehindParent = true };
        placeholder.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        avatar.AddChild(placeholder);
        row.AddChild(avatar);
        avatars[invite.FromId] = avatar;

        var text = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        text.AddThemeConstantOverride("separation", 0);
        var name = S.Label(invite.FromName, 17, S.BOLD);
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        name.ClipText = true;
        text.AddChild(name);

        string version = SteamNet.InviteVersion(invite);
        string current = ProjectSettings.GetSetting("application/config/version").AsString();
        bool mismatch = version != "" && version != current;
        text.AddChild(S.Label(mismatch ? $"Their room is on {version}, you're on {current}" : $"Invited you {ago(invite.ReceivedAt)}", 13, S.MEDIUM, mismatch ? S.YELLOW : S.DIM));
        row.AddChild(text);

        var join = S.Button("Join", () => Accepted?.Invoke(invite.LobbyId), S.ACCENT, minWidth: 90, height: 36);
        join.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(join);

        var dismiss = S.Button("✕", () => SteamNet.DismissInvite(invite.FromId), new Color(1, 1, 1, 0.1f), minWidth: 36, height: 36);
        dismiss.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        dismiss.TooltipText = "Dismiss";
        row.AddChild(dismiss);

        return card;
    }
}
