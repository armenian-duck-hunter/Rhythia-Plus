using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>
/// Everything that talks to Steam (GodotSteam GDExtension). Lobby only ever gets a MultiplayerPeer from here,
/// so the rest of the game doesn't know whether a room runs over Steam or direct IP.
/// If Steam isn't installed or running this stays unavailable and the game works as before.
/// </summary>
public partial class SteamNet : Node
{
    // Valve's public test app (Spacewar), until Rhythia+ has its own app ID
    public const long APP_ID = 480;

    public const string GAME_TAG = "Rhythia+";

    public static SteamNet Instance;

    public static bool Available { get; private set; }

    /// <summary>
    /// The Steam lobby we're in, 0 if none
    /// </summary>
    public static long LobbyId { get; private set; }

    public static string PersonaName => Available ? steam.Call("getPersonaName").AsString() : "";

    /// <summary>
    /// A friend's invite was accepted in Steam, or the game was launched from one. Lobby ID and the friend's name (may be empty)
    /// </summary>
    public static event Action<long, string> JoinRequested;

    /// <summary>
    /// A profile picture Steam was still downloading is ready, by Steam ID
    /// </summary>
    public static event Action<long> AvatarLoaded;

    private static readonly Dictionary<long, Texture2D> avatars = [];

    public record IncomingInvite(long FromId, string FromName, long LobbyId, ulong ReceivedAt);

    /// <summary>
    /// Invites received this session, the newest one from each friend, newest first
    /// </summary>
    public static List<IncomingInvite> Invites => [.. invites.Values.OrderByDescending(i => i.ReceivedAt)];

    public static event Action InvitesChanged;

    private static readonly Dictionary<long, IncomingInvite> invites = [];
    private const double invite_check_interval = 15;
    private static double inviteCheckTimer = 0;

    // GodotSteam constants, checked against the 4.24 GDExtension
    private const int lobby_type_friends_only = 1;
    private const int result_ok = 1;
    private const int enter_success = 1;

    private static GodotObject steam;

    // The host/join in flight. Cleared by Leave, so a late Steam callback after a cancel is ignored
    private static Action<MultiplayerPeer> pendingReady;
    private static Action<string> pendingFail;
    private static bool creating = false;
    private static long joining = 0;
    private static int pendingMaxPlayers = 0;
    private static string pendingVersion = "";
    private static int pendingProtocol = 0;

    private static long launchLobby = 0;

    public override void _Ready()
    {
        Instance = this;
        ProcessMode = ProcessModeEnum.Always;

        // Never let Steam stop the game from starting
        try
        {
            init();
        }
        catch (Exception exception)
        {
            Available = false;
            Logger.Log($"Steam: unavailable ({exception.Message})");
        }
    }

    private void init()
    {
        if (!Engine.HasSingleton("Steam") || !ClassDB.ClassExists("SteamMultiplayerPeer"))
        {
            Logger.Log("Steam: GodotSteam isn't loaded");
            return;
        }

        steam = Engine.GetSingleton("Steam");

        if (!steam.Call("isSteamRunning").AsBool())
        {
            Logger.Log("Steam: client isn't running");
            return;
        }

        // Callbacks are pumped from _Process, so they keep running while the game is paused
        var result = steam.Call("steamInitEx", APP_ID, false).AsGodotDictionary();
        int status = result.TryGetValue("status", out var s) ? s.AsInt32() : -1;

        if (status != 0)
        {
            Logger.Log($"Steam: init failed ({status}: {(result.TryGetValue("verbal", out var v) ? v.AsString() : "")})");
            return;
        }

        steam.Connect("lobby_created", Callable.From<long, long>(onLobbyCreated));
        steam.Connect("lobby_joined", Callable.From<long, long, bool, long>(onLobbyJoined));
        steam.Connect("join_requested", Callable.From<long, long>(onJoinRequested));
        steam.Connect("avatar_image_loaded", Callable.From<long, long, long, long>(onAvatarImageLoaded));
        steam.Connect("lobby_invite", Callable.From<long, long, long>(onLobbyInvite));
        steam.Connect("lobby_data_update", Callable.From<long, long, long>(onLobbyDataUpdate));

        Available = true;
        Logger.Log($"Steam: ready as {PersonaName}");

        launchLobby = findLaunchLobby();
    }

    public override void _Process(double delta)
    {
        if (!Available)
            return;

        steam.Call("run_callbacks");

        // Invites go stale when their room closes, ask Steam about them now and then
        inviteCheckTimer += delta;

        if (inviteCheckTimer >= invite_check_interval)
        {
            inviteCheckTimer = 0;
            CheckInvites();
        }

        // Launched from an invite: wait for the main menu before joining
        if (launchLobby != 0 && SceneManager.Scene is MainMenu)
        {
            long lobby = launchLobby;
            launchLobby = 0;
            JoinRequested?.Invoke(lobby, "");
        }
    }

    public override void _ExitTree()
    {
        if (!Available)
            return;

        Leave();
        steam.Call("steamShutdown");
        Available = false;
    }

    #region Host and join

    /// <summary>
    /// Make a friends-only lobby, then a host peer. Calls back once with the peer or a reason it failed
    /// </summary>
    public static void Host(int maxPlayers, string version, int protocol, Action<MultiplayerPeer> ready, Action<string> fail)
    {
        Leave();

        if (!Available)
        {
            fail("Steam isn't running");
            return;
        }

        creating = true;
        pendingReady = ready;
        pendingFail = fail;
        pendingMaxPlayers = maxPlayers;
        pendingVersion = version;
        pendingProtocol = protocol;

        steam.Call("createLobby", lobby_type_friends_only, maxPlayers);
    }

    /// <summary>
    /// Join a lobby, check it's a compatible Rhythia+ room, then connect to its owner
    /// </summary>
    public static void Join(long lobbyId, int protocol, Action<MultiplayerPeer> ready, Action<string> fail)
    {
        Leave();

        if (!Available)
        {
            fail("Steam isn't running");
            return;
        }

        if (lobbyId <= 0)
        {
            fail("That isn't a lobby ID");
            return;
        }

        joining = lobbyId;
        pendingReady = ready;
        pendingFail = fail;
        pendingProtocol = protocol;

        steam.Call("joinLobby", lobbyId);
    }

    /// <summary>
    /// Leave the Steam lobby and drop anything in flight. Safe to call any time
    /// </summary>
    public static void Leave()
    {
        creating = false;
        joining = 0;
        pendingReady = null;
        pendingFail = null;

        if (LobbyId != 0 && Available)
            steam.Call("leaveLobby", LobbyId);

        LobbyId = 0;
    }

    public static void CopyLobbyId()
    {
        if (LobbyId != 0)
            DisplayServer.ClipboardSet(LobbyId.ToString());
    }

    public static bool TryParseLobbyId(string text, out long lobbyId) => long.TryParse(text?.Trim(), out lobbyId) && lobbyId > 0;

    private static void finish(MultiplayerPeer peer)
    {
        var ready = pendingReady;
        pendingReady = null;
        pendingFail = null;
        ready?.Invoke(peer);
    }

    private static void failPending(string reason)
    {
        var fail = pendingFail;
        Leave();
        Logger.Log($"Steam: {reason}");
        fail?.Invoke(reason);
    }

    private static MultiplayerPeer newPeer() => ClassDB.Instantiate("SteamMultiplayerPeer").As<MultiplayerPeer>();

    private static void onLobbyCreated(long result, long lobbyId)
    {
        if (!creating)
        {
            // Cancelled while Steam was making it
            if (result == result_ok && lobbyId != 0)
                steam.Call("leaveLobby", lobbyId);

            return;
        }

        creating = false;

        if (result != result_ok || lobbyId == 0)
        {
            failPending($"Couldn't create a Steam lobby (code {result})");
            return;
        }

        LobbyId = lobbyId;

        steam.Call("setLobbyData", lobbyId, "game", GAME_TAG);
        steam.Call("setLobbyData", lobbyId, "version", pendingVersion);
        steam.Call("setLobbyData", lobbyId, "protocol", pendingProtocol.ToString());
        steam.Call("setLobbyData", lobbyId, "host", PersonaName);
        steam.Call("setLobbyJoinable", lobbyId, true);

        var peer = newPeer();
        var error = (Error)peer.Call("create_host", 0).AsInt32();

        if (error != Error.Ok)
        {
            failPending($"Couldn't host over Steam ({error})");
            return;
        }

        Logger.Log($"Steam: hosting lobby {lobbyId} (up to {pendingMaxPlayers})");
        finish(peer);
    }

    private static void onLobbyJoined(long lobbyId, long permissions, bool locked, long response)
    {
        // Creating a lobby also joins it
        if (lobbyId == LobbyId)
            return;

        if (lobbyId != joining)
        {
            // A join we gave up on
            if (response == enter_success)
                steam.Call("leaveLobby", lobbyId);

            return;
        }

        joining = 0;

        if (response != enter_success)
        {
            failPending(
                response switch
                {
                    2 => "That lobby doesn't exist anymore",
                    3 => "You're not allowed into that lobby",
                    4 => "That lobby is full",
                    _ => $"Couldn't join the lobby (code {response})",
                }
            );
            return;
        }

        LobbyId = lobbyId;

        string game = steam.Call("getLobbyData", lobbyId, "game").AsString();
        string version = steam.Call("getLobbyData", lobbyId, "version").AsString();
        string protocol = steam.Call("getLobbyData", lobbyId, "protocol").AsString();

        if (game != GAME_TAG)
        {
            failPending("That lobby isn't a Rhythia+ room");
            return;
        }

        if (protocol != pendingProtocol.ToString())
        {
            failPending($"Version mismatch (host is on {version})");
            return;
        }

        long owner = steam.Call("getLobbyOwner", lobbyId).AsInt64();

        if (owner == 0 || owner == steam.Call("getSteamID").AsInt64())
        {
            failPending("That's your own lobby");
            return;
        }

        var peer = newPeer();
        var error = (Error)peer.Call("create_client", owner, 0).AsInt32();

        if (error != Error.Ok)
        {
            failPending($"Couldn't connect over Steam ({error})");
            return;
        }

        dropInvites(lobbyId);
        Logger.Log($"Steam: joined lobby {lobbyId}, connecting to {owner}");
        finish(peer);
    }

    private static void onJoinRequested(long lobbyId, long friendId)
    {
        string name = friendId != 0 ? steam.Call("getFriendPersonaName", friendId).AsString() : "";
        Logger.Log($"Steam: join requested for lobby {lobbyId}");
        JoinRequested?.Invoke(lobbyId, name);
    }

    #endregion

    #region Avatars

    /// <summary>
    /// Someone's Steam profile picture (64px), or null if they have none or it's still loading.
    /// AvatarLoaded fires when a loading one arrives
    /// </summary>
    public static Texture2D Avatar(long steamId)
    {
        if (!Available || steamId == 0)
            return null;

        if (avatars.TryGetValue(steamId, out var cached))
            return cached;

        // -1 means Steam is fetching it and will tell us through avatar_image_loaded
        int handle = steam.Call("getMediumFriendAvatar", steamId).AsInt32();

        if (handle <= 0)
            return null;

        var texture = avatarTexture(handle);

        if (texture != null)
            avatars[steamId] = texture;

        return texture;
    }

    private static Texture2D avatarTexture(int handle)
    {
        var size = steam.Call("getImageSize", handle).AsGodotDictionary();
        var rgba = steam.Call("getImageRGBA", handle).AsGodotDictionary();

        if (!size["success"].AsBool() || !rgba["success"].AsBool())
            return null;

        int width = size["width"].AsInt32();
        int height = size["height"].AsInt32();
        byte[] buffer = rgba["buffer"].AsByteArray();

        if (width <= 0 || height <= 0 || buffer.Length != width * height * 4)
            return null;

        var image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, buffer);
        image.GenerateMipmaps();

        return ImageTexture.CreateFromImage(image);
    }

    private static void onAvatarImageLoaded(long steamId, long handle, long width, long height)
    {
        var texture = avatarTexture((int)handle);

        if (texture == null)
            return;

        avatars[steamId] = texture;
        AvatarLoaded?.Invoke(steamId);
    }

    /// <summary>
    /// The Steam ID behind a multiplayer peer ID, 0 if the room isn't on Steam
    /// </summary>
    public static long SteamIdFor(MultiplayerPeer peer, long peerId)
    {
        if (!Available || peer == null || peer.GetClass() != "SteamMultiplayerPeer")
            return 0;

        if (peerId == peer.GetUniqueId())
            return steam.Call("getSteamID").AsInt64();

        return peer.Call("get_steam_id_for_peer_id", peerId).AsInt64();
    }

    #endregion

    #region Invites

    private static void onLobbyInvite(long inviter, long lobbyId, long game)
    {
        if (game != APP_ID || lobbyId == 0 || lobbyId == LobbyId)
            return;

        string name = steam.Call("getFriendPersonaName", inviter).AsString();
        invites[inviter] = new(inviter, name, lobbyId, Time.GetTicksMsec());

        // Make sure it's a live Rhythia+ room, the answer comes back through lobby_data_update
        steam.Call("requestLobbyData", lobbyId);

        Logger.Log($"Steam: invite from {name} to lobby {lobbyId}");
        _ = ToastNotification.Notify($"{name} invited you to their room");
        InvitesChanged?.Invoke();
    }

    private static void onLobbyDataUpdate(long success, long lobbyId, long memberId)
    {
        // Only the lobby's own data, not a member's
        if (lobbyId != memberId || !invites.Values.Any(i => i.LobbyId == lobbyId))
            return;

        bool alive = success != 0 && steam.Call("getLobbyData", lobbyId, "game").AsString() == GAME_TAG;

        if (!alive)
            dropInvites(lobbyId);
    }

    /// <summary>
    /// Ask Steam whether each invite's room still exists, dead ones are dropped when it answers
    /// </summary>
    public static void CheckInvites()
    {
        if (!Available)
            return;

        foreach (long lobbyId in invites.Values.Select(i => i.LobbyId).Distinct().ToList())
        {
            if (!steam.Call("requestLobbyData", lobbyId).AsBool())
                dropInvites(lobbyId);
        }
    }

    public static void DismissInvite(long fromId)
    {
        if (invites.Remove(fromId))
            InvitesChanged?.Invoke();
    }

    /// <summary>
    /// The version the room's host is on, empty if Steam hasn't told us yet
    /// </summary>
    public static string InviteVersion(IncomingInvite invite) => Available ? steam.Call("getLobbyData", invite.LobbyId, "version").AsString() : "";

    private static void dropInvites(long lobbyId)
    {
        int removed = 0;

        foreach (var invite in invites.Values.Where(i => i.LobbyId == lobbyId).ToList())
        {
            invites.Remove(invite.FromId);
            removed++;
        }

        if (removed > 0)
            InvitesChanged?.Invoke();
    }

    #endregion

    #region Friends

    public enum FriendStatus
    {
        InYourRoom,
        InGame,
        Online,
    }

    public record Friend(long Id, string Name, FriendStatus Status, string Detail);

    private const int friend_flag_immediate = 4;

    /// <summary>
    /// Online Steam friends, the ones in your room first, then the ones playing on our app ID, then everyone else online
    /// </summary>
    public static List<Friend> Friends()
    {
        var friends = new List<Friend>();

        if (!Available)
            return friends;

        int count = steam.Call("getFriendCount", friend_flag_immediate).AsInt32();

        for (int i = 0; i < count; i++)
        {
            long id = steam.Call("getFriendByIndex", i, friend_flag_immediate).AsInt64();
            int state = steam.Call("getFriendPersonaState", id).AsInt32();

            if (id == 0 || state == 0)
                continue;

            string name = steam.Call("getFriendPersonaName", id).AsString();
            var game = steam.Call("getFriendGamePlayed", id).AsGodotDictionary();
            long appId = game.TryGetValue("id", out var g) ? g.AsInt64() : 0;
            long lobby = game.TryGetValue("lobby", out var l) ? l.AsInt64() : 0;

            if (LobbyId != 0 && lobby == LobbyId)
                friends.Add(new(id, name, FriendStatus.InYourRoom, "In your room"));
            else if (appId == APP_ID)
                friends.Add(new(id, name, FriendStatus.InGame, "Playing Spacewar (Rhythia+)"));
            else
                friends.Add(new(id, name, FriendStatus.Online, appId != 0 ? "In another game" : personaText(state)));
        }

        friends.Sort((a, b) => a.Status != b.Status ? a.Status.CompareTo(b.Status) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        return friends;
    }

    private static string personaText(int state) =>
        state switch
        {
            2 => "Busy",
            3 => "Away",
            4 => "Snooze",
            _ => "Online",
        };

    /// <summary>
    /// Send a Steam invite to our lobby. They get it in Steam chat, or in game if they're playing
    /// </summary>
    public static bool Invite(long friendId)
    {
        if (!Available || LobbyId == 0)
            return false;

        return steam.Call("inviteUserToLobby", LobbyId, friendId).AsBool();
    }

    #endregion

    // Steam starts the game with "+connect_lobby <id>" when an invite is accepted while it's closed
    private static long findLaunchLobby()
    {
        var args = OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs()).ToList();
        args.AddRange(steam.Call("getLaunchCommandLine").AsString().Split(' ', StringSplitOptions.RemoveEmptyEntries));

        int index = args.IndexOf("+connect_lobby");

        if (index >= 0 && index + 1 < args.Count && TryParseLobbyId(args[index + 1], out long lobbyId))
        {
            Logger.Log($"Steam: launched to join lobby {lobbyId}");
            return lobbyId;
        }

        return 0;
    }
}
