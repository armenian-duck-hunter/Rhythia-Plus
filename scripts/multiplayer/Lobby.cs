using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

public partial class Lobby : Node
{
    public static Lobby Instance;

    public static List<Player> Players = [];

    public static int PlayersReady = 0;

    /// <summary>
    /// Parsed map reference
    /// </summary>
    public static Map Map;

    public static double Speed = 1;

    /// <summary>
    /// Millisecond timestamp to start the map from
    /// </summary>
    public static double StartFrom = 0;

    public static CameraMode CameraMode = new CameraLock();

    public static List<Modifier> Modifiers = [];

    [Signal]
    public delegate void AllReadyEventHandler();

    [Signal]
    public delegate void MapChangedEventHandler(Map map);

    [Signal]
    public delegate void SpeedChangedEventHandler(double speed);

    [Signal]
    public delegate void StartFromChangedEventHandler(double startFrom);

    [Signal]
    public delegate void CameraModeChangedEventHandler(string cameraMode);

    [Signal]
    public delegate void ModifiersChangedEventHandler(string[] mods);

    #region Networking state

    public enum NetState
    {
        Offline,
        Connecting,
        Connected,
    }

    public const int DEFAULT_PORT = 7777;
    public const int MAX_PLAYERS = 16;
    private const int protocol_version = 9;
    private const int chunk_size = 64 * 1024;
    private const int chunks_per_frame = 8;
    private const long max_map_bytes = 512L * 1024 * 1024;
    private const double stats_interval = 0.1;

    public static NetState State { get; private set; } = NetState.Offline;

    public static bool InRoom => State == NetState.Connected;

    public static bool IsHost => InRoom && Instance.Multiplayer.IsServer();

    public static long LocalId => Instance.Multiplayer.GetUniqueId();

    public static Player LocalPlayer => Players.FirstOrDefault(p => p.Id == LocalId);

    public static string HostAddress { get; private set; } = "";

    /// <summary>
    /// Fired whenever the roster, room settings or connection state changes
    /// </summary>
    public static event Action RoomUpdated;

    private static readonly JsonSerializerOptions json_options = new() { IncludeFields = true };

    private static bool applyingRemote = false;
    private static bool broadcastQueued = false;
    private static bool revertQueued = false;
    private static ulong lastRevertToast = 0;
    private static string localName = "Player";
    private static string requestedMap = null;
    private static long mapSource = 0;
    private static ulong matchStartedAt = 0;

    // Identifies the match in progress. Stats carry it, so late packets from a previous match are ignored
    // instead of freezing players at stale scores
    private static long currentMatchId = 0;
    private static long matchCounter = 0;
    private static double statsTimer = 0;
    private static string lastStatsKey = "";
    private static uint localMaxCombo = 0;

    // Match start: everyone's map loads frozen at the start, the host says go once all have loaded (or after a
    // timeout so one slow player can't stall it), then everyone counts down 3 seconds together
    private const double countdown_ms = 3000;
    private const double load_timeout_ms = 8000;
    private static ulong countdownEndsAt = 0;
    private static ulong hostMatchStartedAt = 0;
    private static bool countdownSent = false;
    private static readonly HashSet<long> loaded_players = [];

    // Cursor positions streamed during a match, for spectating. Kept with arrival times because the
    // spectator plays a beat behind the player and the cursor has to be delayed to match
    private const double cursor_interval = 1.0 / 60;
    private const int cursor_history_ms = 1500;
    private static double cursorTimer = 0;
    private static readonly Dictionary<long, Queue<(ulong Time, Vector2 Position)>> cursors = [];
    private static Vector2 spectateDisplay = Vector2.Zero;

    // Judgments streamed during a match: the real hit/miss of every note as it happens, so a
    // spectator applies them as truth instead of judging notes against a laggy cursor
    private const double judgment_interval = 1.0 / 60;
    private static double judgmentTimer = 0;
    private static readonly List<(int Index, byte Result)> pending_judgments = [];

    // Vote to skip: everyone still playing has to press space, then the host tells everyone to skip together.
    // Votes are tied to the note the skip lands on, so a vote from an earlier break can't skip a later one
    private static readonly Dictionary<int, HashSet<long>> skip_votes = [];
    private static int localSkipVote = -1;
    private static int skipVoteTarget = -1;
    private static int skipVoteCount = 0;
    private static int skipVoteNeeded = 0;

    /// <summary>
    /// The player being spectated after giving up, 0 if none
    /// </summary>
    public static long SpectatedId { get; private set; } = 0;

    public record ChatMessage(string Sender, string Text, bool System);

    public static List<ChatMessage> Chat { get; private set; } = [];

    public static event Action<ChatMessage> ChatReceived;

    private const int max_chat_history = 200;
    private const int max_chat_length = 300;

    private class IncomingMap(string name, int total)
    {
        public string Name = name;
        public byte[][] Chunks = new byte[total][];
        public int Received = 0;
    }

    private static IncomingMap incoming;
    private static float lastReportedDownload = 0;

    private static readonly Queue<(long Peer, string Name, int Index, int Total, byte[] Data)> outgoing_chunks = [];

    #endregion

    public override void _Ready()
    {
        Instance = this;

        MapManager.Selected.ValueChanged += (_, _) =>
        {
            var map = MapManager.Selected.Value;

            if (map != null && (Map == null || Map.Name != map.Name))
            {
                SetMap(map);
            }
        };

        Multiplayer.PeerConnected += onPeerConnected;
        Multiplayer.PeerDisconnected += onPeerDisconnected;
        Multiplayer.ConnectedToServer += onConnectedToServer;
        Multiplayer.ConnectionFailed += onConnectionFailed;
        Multiplayer.ServerDisconnected += onServerDisconnected;

        SteamNet.JoinRequested += onSteamJoinRequested;

        // MapParser is autoloaded after us
        Callable.From(() => MapParser.Instance.MapsImportFinished += _ => Callable.From(onMapsImported).CallDeferred()).CallDeferred();

        PPDatabase.Changed += reportTotalPP;

        // The live leaderboard lives in the game scene's playfield now (see Game), the results overlay stays here
        AddChild(new MatchResults());
    }

    public override void _Process(double delta)
    {
        if (!InRoom)
            return;

        // Stream queued map chunks a few at a time so we don't stall a frame or flood ENet
        for (int i = 0; i < chunks_per_frame && outgoing_chunks.Count > 0; i++)
        {
            var chunk = outgoing_chunks.Dequeue();

            // Clients only see the host in GetPeers, other players are reached through it
            if (Players.Any(p => p.Id == chunk.Peer))
            {
                RpcId(chunk.Peer, MethodName.receiveMapChunk, chunk.Name, chunk.Index, chunk.Total, chunk.Data);
            }
        }

        if (LocalPlayer?.Playing == true && Game.Attempt != null)
            localMaxCombo = Math.Max(localMaxCombo, Game.Attempt.Combo);

        // Don't let a player who never finished loading hold the match up
        if (IsHost && hostMatchStartedAt > 0 && !countdownSent && Time.GetTicksMsec() - hostMatchStartedAt > load_timeout_ms)
            sendCountdown();

        cursorTimer += delta;

        if (cursorTimer >= cursor_interval)
        {
            cursorTimer = 0;
            sendCursor();
        }

        judgmentTimer += delta;

        if (judgmentTimer >= judgment_interval)
        {
            judgmentTimer = 0;
            sendJudgments();
        }

        statsTimer += delta;

        if (statsTimer >= stats_interval)
        {
            statsTimer = 0;
            sendLocalStats();
        }
    }

    #region Local (single player) API

    public static void Enter()
    {
        AddPlayer(new("You"));
    }

    public static void Leave()
    {
        Players = [];
    }

    public static void PlayerReady(string name, bool ready = true)
    {
        PlayersReady += ready ? 1 : -1;

        if (PlayersReady == Players.Count)
        {
            Instance.EmitSignal(SignalName.AllReady);
        }
    }

    public static void PlayerUnready(string name)
    {
        PlayerReady(name, false);
    }

    public static void AddPlayer(Player player)
    {
        Players.Add(player);
    }

    public static void RemovePlayer(Player player)
    {
        Players.Remove(player);
    }

    public static void SetMap(Map map)
    {
        Map = map;

        SetStartFrom(0);

        Instance.EmitSignal(SignalName.MapChanged, Map);

        onRoomSettingChanged();
    }

    public static void SetSpeed(double speed)
    {
        Speed = speed;

        Instance.EmitSignal(SignalName.SpeedChanged, Speed);

        onRoomSettingChanged();
    }

    public static void SetStartFrom(double startFrom)
    {
        StartFrom = startFrom;

        Instance.EmitSignal(SignalName.StartFromChanged, StartFrom);

        onRoomSettingChanged();
    }

    public static void SetCameraMode(CameraMode camMode)
    {
        if (CameraMode.Name == camMode.Name)
            return;

        CameraMode = camMode;

        Instance.EmitSignal(SignalName.CameraModeChanged, CameraMode.Name);

        onRoomSettingChanged();
    }

    public static void SetModifier(Modifier mod, bool active)
    {
        if (active == Modifiers.Select(mod => mod.Name).Contains(mod.Name))
            return;

        if (active)
        {
            Modifiers.Add(mod);
        }
        else
        {
            Modifiers.Remove(Modifiers.Find(x => x.Name == mod.Name));
        }

        Instance.EmitSignal(SignalName.ModifiersChanged, Modifiers.Select(mod => mod.Name).ToArray());

        onRoomSettingChanged();
    }

    #endregion

    #region Connection

    public static Error Host(string name, int port = DEFAULT_PORT)
    {
        Disconnect(false);

        var peer = new ENetMultiplayerPeer();
        var error = peer.CreateServer(port, MAX_PLAYERS);

        if (error != Error.Ok)
        {
            _ = ToastNotification.Notify($"Couldn't host on port {port} ({error})", 2);
            return error;
        }

        startHosting(peer, name, $"port {port}");
        _ = ToastNotification.Notify($"Hosting on port {port}");

        return Error.Ok;
    }

    /// <summary>
    /// Host through a friends-only Steam lobby. Finishes asynchronously once Steam has made it
    /// </summary>
    public static void HostSteam(string name)
    {
        Disconnect(false);

        if (string.IsNullOrWhiteSpace(name))
            name = SteamNet.PersonaName;

        HostAddress = "Steam";
        State = NetState.Connecting;
        RoomUpdated?.Invoke();

        SteamNet.Host(
            MAX_PLAYERS,
            ProjectSettings.GetSetting("application/config/version").AsString(),
            protocol_version,
            peer =>
            {
                startHosting(peer, name, "Steam");
                _ = ToastNotification.Notify("Hosting on Steam");
            },
            steamFailed
        );
    }

    /// <summary>
    /// Join a Steam lobby by its ID (from an invite or pasted)
    /// </summary>
    public static void JoinSteam(string name, long lobbyId)
    {
        Disconnect(false);

        if (string.IsNullOrWhiteSpace(name))
            name = SteamNet.PersonaName;

        HostAddress = "Steam lobby";
        State = NetState.Connecting;
        RoomUpdated?.Invoke();

        SteamNet.Join(lobbyId, protocol_version, peer => startJoining(peer, name, "Steam lobby"), steamFailed);
    }

    private static void steamFailed(string reason)
    {
        _ = ToastNotification.Notify(reason, 2);
        Callable.From(() => Disconnect(false)).CallDeferred();
    }

    private static void startHosting(MultiplayerPeer peer, string name, string address)
    {
        Instance.Multiplayer.MultiplayerPeer = peer;
        localName = sanitizeName(name);
        HostAddress = address;
        State = NetState.Connected;
        Players =
        [
            new(localName)
            {
                Id = 1,
                HasMap = Map != null,
                SteamId = SteamNet.SteamIdFor(peer, 1),
                TotalPP = PPDatabase.TotalPP(),
            },
        ];
        hostMode = QueueMode.HostOnly;
        queue.Clear();
        last_played.Clear();
        hostPick = itemFromSelection(1, localName);
        Room = buildRoom();

        Logger.Log($"Multiplayer: hosting on {address}");
        RoomUpdated?.Invoke();
    }

    public static Error Join(string name, string address)
    {
        Disconnect(false);

        string ip = address.Trim();
        int port = DEFAULT_PORT;
        int colon = ip.LastIndexOf(':');

        // Treat a single colon as host:port; leave bare IPv6 addresses alone
        if (colon > 0 && ip.IndexOf(':') == colon && int.TryParse(ip[(colon + 1)..], out int parsedPort))
        {
            port = parsedPort;
            ip = ip[..colon];
        }

        if (ip == "")
            ip = "127.0.0.1";

        var peer = new ENetMultiplayerPeer();
        var error = peer.CreateClient(ip, port);

        if (error != Error.Ok)
        {
            _ = ToastNotification.Notify($"Couldn't connect to {ip}:{port} ({error})", 2);
            return error;
        }

        startJoining(peer, name, $"{ip}:{port}");

        return Error.Ok;
    }

    private static void startJoining(MultiplayerPeer peer, string name, string address)
    {
        Instance.Multiplayer.MultiplayerPeer = peer;
        localName = sanitizeName(name);
        HostAddress = address;
        State = NetState.Connecting;

        Logger.Log($"Multiplayer: connecting to {address}");
        RoomUpdated?.Invoke();
    }

    public static void Disconnect(bool notify = true)
    {
        // Also drops a Steam lobby that's still being made or joined
        SteamNet.Leave();

        if (State == NetState.Offline)
            return;

        // Go offline first, closing the peer can emit disconnect signals that call back into us
        State = NetState.Offline;

        Instance.Multiplayer.MultiplayerPeer?.Close();
        Instance.Multiplayer.MultiplayerPeer = new OfflineMultiplayerPeer();

        Players = [];
        Room = null;
        hostPick = null;
        queue.Clear();
        last_played.Clear();
        incoming = null;
        requestedMap = null;
        outgoing_chunks.Clear();
        Chat = [];

        if (notify)
            _ = ToastNotification.Notify("Left the room");

        RoomUpdated?.Invoke();
    }

    private void onConnectedToServer()
    {
        RpcId(1, MethodName.hello, localName, protocol_version, ProjectSettings.GetSetting("application/config/version").AsString());
    }

    private void onConnectionFailed()
    {
        _ = ToastNotification.Notify($"Couldn't connect to {HostAddress}", 2);
        Callable.From(() => Disconnect(false)).CallDeferred();
    }

    private void onServerDisconnected()
    {
        _ = ToastNotification.Notify("Disconnected from host", 1);
        Callable.From(() => Disconnect(false)).CallDeferred();
    }

    // Give the toast a moment to arrive before dropping them
    private void kickLater(long peerId)
    {
        if (Multiplayer.MultiplayerPeer is ENetMultiplayerPeer enet)
        {
            enet.GetPeer((int)peerId)?.PeerDisconnectLater();
            return;
        }

        var peer = Multiplayer.MultiplayerPeer;
        GetTree()
            .CreateTimer(0.5)
            .Timeout += () =>
        {
            if (Multiplayer.MultiplayerPeer == peer && InRoom)
                peer.DisconnectPeer((int)peerId);
        };
    }

    private static void onSteamJoinRequested(long lobbyId, string friend)
    {
        if (InRoom && SteamNet.LobbyId == lobbyId)
        {
            OpenLobby();
            return;
        }

        // Don't yank anyone out of a song
        if (SceneManager.Scene is not MainMenu)
        {
            _ = ToastNotification.Notify(friend != "" ? $"{friend} invited you, leave the song and accept again to join" : "Leave the song to join the lobby", 1);
            return;
        }

        JoinSteam(MultiplayerMenu.SavedName(), lobbyId);
        OpenLobby();
    }

    private void onPeerConnected(long id)
    {
        Logger.Log($"Multiplayer: peer {id} connected");
    }

    private void onPeerDisconnected(long id)
    {
        var player = Players.FirstOrDefault(p => p.Id == id);

        if (player == null)
            return;

        Players.Remove(player);

        if (IsHost)
        {
            _ = ToastNotification.Notify($"{player.Name} left");
            broadcastRoster();
            Rpc(MethodName.receiveChat, "", $"{player.Name} left the room", true);

            // Nobody else is guaranteed to have their maps
            if (queue.RemoveAll(item => item.OwnerId == id) > 0)
                broadcastRoom();

            checkAllLoaded();
            recheckSkipVotes();
        }

        RoomUpdated?.Invoke();
    }

    #endregion

    #region Room sync

    /// <summary>
    /// What the room plays next and what's queued after it. Decided by the host
    /// </summary>
    public static RoomInfo Room { get; private set; }

    public static QueueMode Mode => Room?.Mode ?? QueueMode.HostOnly;

    // Host only
    private static readonly List<QueueItem> queue = [];
    private static readonly Dictionary<long, int> last_played = [];
    private static QueueMode hostMode = QueueMode.HostOnly;

    /// <summary>
    /// Host only mode: the map the host confirmed. Browsing song select doesn't change it until they press play
    /// </summary>
    private static QueueItem hostPick;
    private static int nextItemId = 1;
    private static int playCounter = 0;

    public static string ModeName(QueueMode mode) =>
        mode switch
        {
            QueueMode.AllPlayers => "All players",
            QueueMode.RoundRobin => "Round robin",
            _ => "Host only",
        };

    public static Map FindMap(QueueItem item) => item == null ? null : findMap(item.MapName, item.MapHash);

    public static bool CanRemove(QueueItem item) => IsHost || item.OwnerId == LocalId;

    /// <summary>
    /// Re-check the room after coming back to the menu (e.g. fetch a map we skipped during a match)
    /// </summary>
    public static void RefreshRoom()
    {
        if (InRoom)
            applyRoom();
    }

    private static QueueItem itemFromSelection(long ownerId, string ownerName)
    {
        if (Map == null)
            return null;

        return new QueueItem
        {
            OwnerId = ownerId,
            OwnerName = ownerName,
            MapName = Map.Name,
            MapHash = Map.MetadataObjectHash ?? "",
            Title = Map.PrettyTitle,
            Mappers = Map.PrettyMappers,
            DifficultyName = Map.DifficultyName,
            Difficulty = Map.Difficulty,
            Length = Map.Length,
            Stars = StarRatingCache.Peek(Map) ?? PerformanceCalculator.StarRating(Map),
            Speed = Speed,
            StartFrom = StartFrom,
            CameraMode = CameraMode.Name,
            Mods = [.. Modifiers.Select(mod => mod.Name)],
        };
    }

    private static List<QueueItem> orderedQueue()
    {
        if (hostMode != QueueMode.RoundRobin)
            return [.. queue];

        // Everyone's first pick before anyone's second, whoever played least recently goes first
        return
        [
            .. queue
                .Select((item, index) => (item, index, round: queue.Take(index).Count(other => other.OwnerId == item.OwnerId)))
                .OrderBy(entry => entry.round)
                .ThenBy(entry => last_played.GetValueOrDefault(entry.item.OwnerId, -1))
                .ThenBy(entry => entry.index)
                .Select(entry => entry.item),
        ];
    }

    private static RoomInfo buildRoom()
    {
        if (hostMode == QueueMode.HostOnly)
            return new RoomInfo { Mode = hostMode, Current = hostPick };

        var ordered = orderedQueue();

        return new RoomInfo
        {
            Mode = hostMode,
            Current = ordered.FirstOrDefault(),
            Upcoming = [.. ordered.Skip(1)],
        };
    }

    private static bool sameItem(QueueItem a, QueueItem b) => a?.Id == b?.Id && a?.MapName == b?.MapName;

    private static void onRoomSettingChanged()
    {
        // In queue modes everyone browses freely, a pick only counts once it's added to the queue
        if (!InRoom || applyingRemote || Mode != QueueMode.HostOnly)
            return;

        // The host is just browsing, their pick goes out when they confirm it with play (see PlayPressed)
        if (IsHost)
            return;

        if (!revertQueued)
        {
            // Clients can't change room settings, snap back to the host's
            revertQueued = true;
            Callable
                .From(() =>
                {
                    revertQueued = false;

                    if (!InRoom || Mode != QueueMode.HostOnly || matchesRoom())
                        return;

                    if (Time.GetTicksMsec() - lastRevertToast > 2000)
                    {
                        lastRevertToast = Time.GetTicksMsec();
                        _ = ToastNotification.Notify("Only the host can change room settings", 1);
                    }

                    applyRoom();
                })
                .CallDeferred();
        }
    }

    private static bool matchesRoom()
    {
        var current = Room?.Current;

        if (current == null)
            return true;

        return Map?.Name == current.MapName
            && Speed == current.Speed
            && StartFrom == current.StartFrom
            && CameraMode.Name == current.CameraMode
            && Modifiers.Select(mod => mod.Name).Order().SequenceEqual(current.Mods.Order());
    }

    private static void broadcastRoom()
    {
        broadcastQueued = false;

        if (!IsHost)
            return;

        var previous = Room?.Current;
        Room = buildRoom();

        if (!sameItem(previous, Room.Current))
        {
            // New map, everyone has to confirm they have it and ready up again
            foreach (var player in Players)
            {
                player.Ready = false;
                player.HasMap = false;
                player.Download = -1;
            }

            broadcastRoster();
        }

        Instance.Rpc(MethodName.syncRoom, JsonSerializer.Serialize(Room, json_options));
        applyRoom();
    }

    private static void broadcastRoster()
    {
        if (!IsHost)
            return;

        Instance.Rpc(MethodName.syncRoster, JsonSerializer.Serialize(Players, json_options));
        RoomUpdated?.Invoke();
    }

    /// <summary>
    /// Look up a local map, preferring an exact content match
    /// </summary>
    private static Map findMap(string name, string hash)
    {
        if (string.IsNullOrEmpty(name))
            return null;

        return MapManager.Maps.FirstOrDefault(m => m.Name == name && m.MetadataObjectHash == hash)
            ?? MapManager.Maps.FirstOrDefault(m => m.Name == name);
    }

    private static void applyRoom()
    {
        if (!InRoom && State != NetState.Connecting)
            return;

        var current = Room?.Current;

        if (!IsHost && Mode == QueueMode.HostOnly && current != null)
            syncSelection(current);

        ensureMap(current);
        RoomUpdated?.Invoke();
    }

    /// <summary>
    /// Host only mode: mirror the host's map and settings in our own menus
    /// </summary>
    private static void syncSelection(QueueItem current)
    {
        var map = FindMap(current);

        applyingRemote = true;

        try
        {
            if (map != null && (Map == null || Map.Name != map.Name || MapManager.Selected.Value?.Name != map.Name))
            {
                MapManager.Select(map);

                // Select may be a no-op if this exact map was already selected
                if (Map == null || Map.Name != map.Name)
                    SetMap(map);
            }

            SetSpeed(current.Speed);
            SetStartFrom(current.StartFrom);

            var cameraMode = Rhythia.CameraModes.FirstOrDefault(mode => mode.Name == current.CameraMode);

            if (cameraMode != null)
                SetCameraMode(cameraMode);

            foreach (var mod in Rhythia.Modifiers)
            {
                SetModifier(mod, current.Mods.Contains(mod.Name));
            }
        }
        finally
        {
            applyingRemote = false;
        }
    }

    /// <summary>
    /// Make sure we have the current map, downloading it from whoever picked it if not
    /// </summary>
    private static void ensureMap(QueueItem current)
    {
        if (current == null)
        {
            reportMapStatus(true, -1);
            return;
        }

        if (FindMap(current) != null)
        {
            if (requestedMap == current.MapName)
                requestedMap = null;

            reportMapStatus(true, -1);
            return;
        }

        // Don't download in the middle of a song, we'll pick it up once we're done
        if (LocalPlayer is { Playing: true, Finished: false })
            return;

        // Already downloading it, or it failed and we don't want to loop
        if (requestedMap == current.MapName)
            return;

        if (current.OwnerId == LocalId || !Players.Any(p => p.Id == current.OwnerId))
        {
            reportMapStatus(false, -1);
            return;
        }

        requestedMap = current.MapName;
        mapSource = current.OwnerId;
        incoming = null;
        lastReportedDownload = 0;

        reportMapStatus(false, 0);
        Instance.RpcId(current.OwnerId, MethodName.requestMap, current.MapName);
        _ = ToastNotification.Notify($"Downloading map from {current.OwnerName}...");
    }

    private static void reportMapStatus(bool hasMap, float download, bool force = false)
    {
        var local = LocalPlayer;

        if (local != null)
        {
            if (!force && local.HasMap == hasMap && local.Download == download)
                return;

            local.HasMap = hasMap;
            local.Download = download;
        }

        if (IsHost)
        {
            if (!hasMap && local != null)
                local.Ready = false;

            broadcastRoster();
        }
        else
        {
            Instance.RpcId(1, MethodName.updateMapStatus, hasMap, download);
        }
    }

    private static string sanitizeName(string name)
    {
        name = (name ?? "").Trim().StripEscapes();

        if (name == "")
            name = "Player";

        return name.Length > 24 ? name[..24] : name;
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void hello(string name, int protocol, string gameVersion)
    {
        if (!IsHost)
            return;

        long sender = Multiplayer.GetRemoteSenderId();

        if (protocol != protocol_version)
        {
            RpcId(sender, MethodName.showToast, $"Version mismatch (host is on {ProjectSettings.GetSetting("application/config/version")})");
            kickLater(sender);
            return;
        }

        name = sanitizeName(name);
        string unique = name;

        for (int i = 2; Players.Any(p => p.Name == unique); i++)
        {
            unique = $"{name} ({i})";
        }

        Players.Add(new(unique) { Id = sender, HasMap = false, SteamId = SteamNet.SteamIdFor(Multiplayer.MultiplayerPeer, sender) });

        _ = ToastNotification.Notify($"{unique} joined");
        Logger.Log($"Multiplayer: {unique} joined (peer {sender}, v{gameVersion})");

        broadcastRoster();
        Rpc(MethodName.receiveChat, "", $"{unique} joined the room", true);

        Room ??= buildRoom();
        RpcId(sender, MethodName.syncRoom, JsonSerializer.Serialize(Room, json_options));
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void showToast(string message)
    {
        _ = ToastNotification.Notify(message, 2);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void syncRoster(string json)
    {
        var roster = JsonSerializer.Deserialize<List<Player>>(json, json_options) ?? [];

        // Live match stats reach us directly from each player and are fresher than the host's copy (the host
        // only sees the unreliable stats stream and can be a packet or two behind, or worse), so keep whatever
        // we already have for players still in the roster and only take the lobby-side fields from the host
        foreach (var incoming in roster)
        {
            var existing = Players.FirstOrDefault(p => p.Id == incoming.Id);

            if (existing == null)
                continue;

            incoming.Playing = existing.Playing;
            incoming.Finished = existing.Finished;
            incoming.Alive = existing.Alive;
            incoming.Score = existing.Score;
            incoming.Combo = existing.Combo;
            incoming.MaxCombo = existing.MaxCombo;
            incoming.Misses = existing.Misses;
            incoming.Accuracy = existing.Accuracy;
            incoming.Progress = existing.Progress;
            incoming.PP = existing.PP;
            incoming.AimAccuracy = existing.AimAccuracy;
        }

        Players = roster;

        var self = roster.FirstOrDefault(p => p.Id == LocalId);

        if (State == NetState.Connecting && self != null)
        {
            State = NetState.Connected;
            _ = ToastNotification.Notify($"Joined room as {self.Name}");
            reportTotalPP();
        }

        RoomUpdated?.Invoke();
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void syncRoom(string json)
    {
        try
        {
            Room = JsonSerializer.Deserialize<RoomInfo>(json, json_options);
        }
        catch (JsonException e)
        {
            Logger.Error($"Multiplayer: bad room state from host: {e.Message}");
            return;
        }

        if (!MapManager.Initialized)
        {
            MapManager.MapsInitialized += _ => Callable.From(applyRoom).CallDeferred();
            return;
        }

        applyRoom();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void updateMapStatus(bool hasMap, float download)
    {
        if (!IsHost)
            return;

        var player = Players.FirstOrDefault(p => p.Id == Multiplayer.GetRemoteSenderId());

        if (player == null)
            return;

        player.HasMap = hasMap;
        player.Download = download;

        if (!hasMap)
            player.Ready = false;

        broadcastRoster();
    }

    /// <summary>
    /// Tell the room our total pp, on joining and whenever it changes (e.g. a new best play after a match)
    /// </summary>
    private static void reportTotalPP()
    {
        if (!InRoom)
            return;

        double total = PPDatabase.TotalPP();

        if (IsHost)
        {
            var local = LocalPlayer;

            if (local != null && local.TotalPP != total)
            {
                local.TotalPP = total;
                broadcastRoster();
            }
        }
        else
        {
            Instance.RpcId(1, MethodName.updateTotalPP, total);
        }
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void updateTotalPP(double total)
    {
        if (!IsHost)
            return;

        var player = Players.FirstOrDefault(p => p.Id == Multiplayer.GetRemoteSenderId());

        if (player == null || player.TotalPP == total)
            return;

        player.TotalPP = Math.Max(0, total);
        broadcastRoster();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void setReady(bool ready)
    {
        if (!IsHost)
            return;

        var player = Players.FirstOrDefault(p => p.Id == Multiplayer.GetRemoteSenderId());

        if (player == null)
            return;

        player.Ready = ready && player.HasMap;
        broadcastRoster();
    }

    #endregion

    #region Queue

    public static void SetQueueMode(QueueMode mode)
    {
        if (!IsHost || mode == hostMode)
            return;

        if (hostMode == QueueMode.HostOnly)
        {
            // Carry the host's current pick over as the first queued map
            queue.Clear();

            var seed = hostPick?.Clone();

            if (seed != null)
            {
                seed.Id = nextItemId++;
                queue.Add(seed);
            }
        }
        else if (mode == QueueMode.HostOnly)
        {
            queue.Clear();
        }

        hostMode = mode;
        Instance.Rpc(MethodName.receiveChat, "", $"Queue mode changed to {ModeName(mode)}", true);
        broadcastRoom();
    }

    /// <summary>
    /// Queue whatever we have selected in song select, with our current speed and mods
    /// </summary>
    public static void AddSelectionToQueue()
    {
        var item = itemFromSelection(LocalId, LocalPlayer?.Name ?? localName);

        if (item == null)
        {
            _ = ToastNotification.Notify("Pick a map first", 1);
            return;
        }

        if (IsHost)
            Instance.addItem(item, LocalId);
        else
            Instance.RpcId(1, MethodName.requestAddItem, JsonSerializer.Serialize(item, json_options));
    }

    public static void RemoveFromQueue(int itemId)
    {
        if (IsHost)
            Instance.removeItem(itemId, LocalId);
        else
            Instance.RpcId(1, MethodName.requestRemoveItem, itemId);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void requestAddItem(string json)
    {
        if (!IsHost)
            return;

        QueueItem item;

        try
        {
            item = JsonSerializer.Deserialize<QueueItem>(json, json_options);
        }
        catch (JsonException)
        {
            return;
        }

        if (item != null)
            addItem(item, Multiplayer.GetRemoteSenderId());
    }

    private void addItem(QueueItem item, long ownerId)
    {
        var owner = Players.FirstOrDefault(p => p.Id == ownerId);

        // The name becomes a folder on everyone's disk, so reject anything path-like
        if (owner == null || hostMode == QueueMode.HostOnly || string.IsNullOrEmpty(item.MapName))
            return;

        if (item.MapName.IndexOfAny(['/', '\\']) >= 0 || item.MapName.Contains(".."))
            return;

        item.Id = nextItemId++;
        item.OwnerId = ownerId;
        item.OwnerName = owner.Name;
        item.Mods ??= [];
        item.Speed = Math.Clamp(item.Speed, 0.05, 10);

        queue.Add(item);
        Rpc(MethodName.receiveChat, "", $"{owner.Name} queued {item.Title}", true);
        broadcastRoom();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void requestRemoveItem(int itemId)
    {
        if (IsHost)
            removeItem(itemId, Multiplayer.GetRemoteSenderId());
    }

    private void removeItem(int itemId, long requester)
    {
        var item = queue.Find(i => i.Id == itemId);

        // Only the host or whoever queued it
        if (item == null || (requester != 1 && item.OwnerId != requester))
            return;

        queue.Remove(item);
        Rpc(MethodName.receiveChat, "", $"{item.Title} was removed from the queue", true);
        broadcastRoom();
    }

    #endregion

    #region Match

    /// <summary>
    /// Called instead of Game.Play when in a room. Song select only picks the map, matches start from the lobby
    /// </summary>
    public static void PlayPressed()
    {
        if (!InRoom)
            return;

        if (Mode != QueueMode.HostOnly)
        {
            AddSelectionToQueue();
        }
        else if (IsHost)
        {
            // Double click or play confirms the host's pick, browsing alone doesn't change the room
            if (Map == null)
            {
                _ = ToastNotification.Notify("Pick a map first", 1);
                return;
            }

            hostPick = itemFromSelection(1, LocalPlayer?.Name ?? localName);
            broadcastRoom();
        }

        OpenLobby();
    }

    /// <summary>
    /// Switch the main menu to the multiplayer lobby, if we're on it
    /// </summary>
    public static void OpenLobby()
    {
        if (SceneManager.Scene is MainMenu menu && menu.MultiplayerMenu != null)
            menu.Transition(menu.MultiplayerMenu);
    }

    /// <summary>
    /// Players in the room who still need to ready up or get the map before the host can start
    /// </summary>
    public static Player[] WaitingFor => [.. Players.Where(p => p.Id != 1 && (!p.Ready || !p.HasMap))];

    /// <summary>
    /// The lobby's main button. Host starts the match, clients toggle ready
    /// </summary>
    public static void ReadyOrStart()
    {
        if (!InRoom)
            return;

        if (!IsHost)
        {
            var local = LocalPlayer;

            if (local == null)
                return;

            if (!local.HasMap)
            {
                _ = ToastNotification.Notify("You don't have this map yet", 1);
                return;
            }

            Instance.RpcId(1, MethodName.setReady, !local.Ready);
            return;
        }

        // Make sure clients have the exact settings we're about to play with
        broadcastRoom();

        var current = Room?.Current;

        if (current == null)
        {
            _ = ToastNotification.Notify(Mode == QueueMode.HostOnly ? "Pick a map first" : "Add a map to the queue first", 1);
            return;
        }

        if (LocalPlayer?.HasMap != true)
        {
            _ = ToastNotification.Notify("You don't have this map yet", 1);
            return;
        }

        // The host can force start: anyone not ready still plays if they have the map, otherwise they sit it out

        Instance.Rpc(
            MethodName.startMatch,
            ++matchCounter,
            current.MapName,
            current.MapHash,
            current.Speed,
            current.StartFrom,
            current.CameraMode,
            current.Mods
        );

        // Played items leave the queue, the next one comes up for after this match
        if (hostMode != QueueMode.HostOnly)
        {
            queue.RemoveAll(item => item.Id == current.Id);
            last_played[current.OwnerId] = ++playCounter;
            broadcastRoom();
        }
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void startMatch(long matchId, string mapName, string mapHash, double speed, double startFrom, string cameraMode, string[] mods)
    {
        currentMatchId = matchId;

        foreach (var player in Players)
        {
            player.ResetStats();
            player.Ready = false;
            player.Playing = player.HasMap;
        }

        RoomUpdated?.Invoke();

        var map = findMap(mapName, mapHash);

        if (map == null)
        {
            _ = ToastNotification.Notify("Match started, but you don't have the map", 2);
            return;
        }

        var cam = Rhythia.CameraModes.FirstOrDefault(mode => mode.Name == cameraMode) ?? new CameraLock();
        var modifiers = Rhythia.Modifiers.Where(mod => mods.Contains(mod.Name)).ToList();

        matchStartedAt = Time.GetTicksMsec();
        countdownEndsAt = 0;
        cursors.Clear();
        pending_judgments.Clear();
        SpectatedId = 0;
        skip_votes.Clear();
        localSkipVote = -1;
        skipVoteTarget = -1;

        if (IsHost)
        {
            hostMatchStartedAt = Time.GetTicksMsec();
            countdownSent = false;
            loaded_players.Clear();
        }
        lastStatsKey = "";
        localMaxCombo = 0;

        // A stale queued start from a previous scene shouldn't block the match
        Game.StartQueued = false;
        SoundManager.Song.Stop();
        Game.Play(map, speed, startFrom, cam, modifiers, [.. Players.Select(p => p.Name)]);
        Game.Attempt.Multiplayer = true;
    }

    private void sendLocalStats()
    {
        var local = LocalPlayer;

        if (local == null || !local.Playing || local.Finished)
            return;

        var attempt = Game.Attempt;

        if (attempt == null)
            return;

        bool leftGame = SceneManager.Scene is MainMenu && Time.GetTicksMsec() - matchStartedAt > 3000;

        // Giving up keeps the map running to spectate, but this player's play is over. Only count it when the
        // spectating runner belongs to this attempt: during the transition into a new match the old runner is
        // still flagged Spectating, and reporting that as finished would freeze the player at the new
        // attempt's zero score for the whole next round
        var runner = Game.Instance?.Runner;
        bool spectating = runner != null && runner.Spectating && ReferenceEquals(runner.Attempt, attempt);
        bool finished = attempt.Stopped || leftGame || spectating;

        double progress = attempt.Map.Length > 0 ? Math.Clamp(attempt.Progress / attempt.Map.Length, 0, 1) : 0;

        double pp = attempt.PP;
        string key =
            $"{currentMatchId}|{attempt.Score}|{attempt.Combo}|{localMaxCombo}|{attempt.Misses}|{attempt.Alive}|{finished}|{progress:F2}|{pp:F1}|{attempt.AimAccuracy:F2}";

        if (key == lastStatsKey)
            return;

        lastStatsKey = key;

        var method = finished ? MethodName.reportFinalStats : MethodName.reportStats;
        Rpc(
            method,
            currentMatchId,
            attempt.Score,
            attempt.Combo,
            localMaxCombo,
            attempt.Misses,
            attempt.Accuracy,
            progress,
            attempt.Alive,
            finished,
            pp,
            attempt.AimAccuracy
        );

        // Downloads wait until we're done playing, catch up on the next map now
        if (finished)
            Callable.From(applyRoom).CallDeferred();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    private void reportStats(
        long matchId,
        uint score,
        uint combo,
        uint maxCombo,
        uint misses,
        double accuracy,
        double progress,
        bool alive,
        bool finished,
        double pp,
        double aim
    )
    {
        applyStats(matchId, score, combo, maxCombo, misses, accuracy, progress, alive, finished, pp, aim);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void reportFinalStats(
        long matchId,
        uint score,
        uint combo,
        uint maxCombo,
        uint misses,
        double accuracy,
        double progress,
        bool alive,
        bool finished,
        double pp,
        double aim
    )
    {
        applyStats(matchId, score, combo, maxCombo, misses, accuracy, progress, alive, finished, pp, aim);
    }

    private void applyStats(
        long matchId,
        uint score,
        uint combo,
        uint maxCombo,
        uint misses,
        double accuracy,
        double progress,
        bool alive,
        bool finished,
        double pp,
        double aim
    )
    {
        // Stats from a previous match can still be in flight when a new one starts; applying them would
        // freeze the player at their old (often zero) score for the rest of this round
        if (matchId != currentMatchId)
            return;

        long sender = Multiplayer.GetRemoteSenderId();

        if (sender == 0)
            sender = LocalId;

        var player = Players.FirstOrDefault(p => p.Id == sender);

        if (player == null || player.Finished)
            return;

        player.Playing = true;
        player.Score = score;
        player.Combo = combo;
        player.MaxCombo = Math.Max(player.MaxCombo, maxCombo);
        player.Misses = misses;
        player.Accuracy = accuracy;
        player.Progress = progress;
        player.Alive = alive;
        player.Finished = finished;
        player.PP = pp;
        player.AimAccuracy = aim;

        if (finished)
            recheckSkipVotes();
    }

    #endregion

    #region Countdown and spectating

    /// <summary>
    /// Whether the match clock can run: true once the countdown has finished (or outside a room)
    /// </summary>
    public static bool CountdownFinished => !InRoom || (countdownEndsAt > 0 && Time.GetTicksMsec() >= countdownEndsAt);

    /// <summary>
    /// What to show over the playfield while a match starts, or null once it's going
    /// </summary>
    public static string CountdownText
    {
        get
        {
            if (!InRoom)
                return null;

            if (countdownEndsAt == 0)
                return "Waiting for players...";

            long remaining = (long)countdownEndsAt - (long)Time.GetTicksMsec();

            if (remaining > 0)
                return $"{Math.Ceiling(remaining / 1000.0)}";

            return remaining > -600 ? "GO!" : null;
        }
    }

    /// <summary>
    /// Our map has loaded and is waiting at the start
    /// </summary>
    public static void MatchLoaded()
    {
        if (!InRoom)
            return;

        if (IsHost)
            Instance.markLoaded(LocalId);
        else
            Instance.RpcId(1, MethodName.matchLoaded);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void matchLoaded()
    {
        if (IsHost)
            markLoaded(Multiplayer.GetRemoteSenderId());
    }

    private void markLoaded(long id)
    {
        loaded_players.Add(id);
        checkAllLoaded();
    }

    private static void checkAllLoaded()
    {
        if (!IsHost || countdownSent || hostMatchStartedAt == 0)
            return;

        if (Players.Where(p => p.Playing).All(p => loaded_players.Contains(p.Id)))
            sendCountdown();
    }

    private static void sendCountdown()
    {
        countdownSent = true;
        hostMatchStartedAt = 0;
        Instance.Rpc(MethodName.beginCountdown);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void beginCountdown()
    {
        countdownEndsAt = Time.GetTicksMsec() + (ulong)countdown_ms;
    }

    private void sendCursor()
    {
        var local = LocalPlayer;
        var attempt = Game.Attempt;

        if (local == null || !local.Playing || local.Finished || attempt == null || SceneManager.Scene is not Game)
            return;

        Rpc(MethodName.reportCursor, attempt.CursorPosition.X, attempt.CursorPosition.Y);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    private void reportCursor(float x, float y)
    {
        long sender = Multiplayer.GetRemoteSenderId();

        if (!cursors.TryGetValue(sender, out var history))
            cursors[sender] = history = new();

        history.Enqueue((Time.GetTicksMsec(), new Vector2(x, y)));

        ulong cutoff = Time.GetTicksMsec() - (ulong)cursor_history_ms;

        while (history.Count > 2 && history.Peek().Time < cutoff)
            history.Dequeue();
    }

    private void sendJudgments()
    {
        var local = LocalPlayer;

        if (local == null || !local.Playing || pending_judgments.Count == 0)
            return;

        var hits = new List<int>();
        var misses = new List<int>();

        foreach (var (index, result) in pending_judgments)
        {
            if (result == 1)
                hits.Add(index);
            else
                misses.Add(index);
        }

        pending_judgments.Clear();

        Rpc(MethodName.reportJudgments, currentMatchId, hits.ToArray(), misses.ToArray());
    }

    /// <summary>
    /// Remember a judgment from our own play until the next flush
    /// </summary>
    public static void QueueJudgment(int noteIndex, byte result)
    {
        pending_judgments.Add((noteIndex, result));
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    private void reportJudgments(long matchId, int[] hits, int[] misses)
    {
        // Late packets from a previous match shouldn't leak into this one
        if (matchId != currentMatchId)
            return;

        // Everyone plays the same notes, so only the player we're watching matters: anyone else's
        // judgments would just pile up and overwrite the ones we apply
        long sender = Multiplayer.GetRemoteSenderId();

        if (sender != SpectatedId)
            return;

        var attempt = Game.Attempt;

        if (attempt == null || attempt.Map == null)
            return;

        attempt.RemoteJudgments ??= [];

        foreach (int index in hits)
        {
            if (index >= 0 && index < attempt.Map.Notes.Length)
                attempt.RemoteJudgments[index] = (sender, 1);
        }

        foreach (int index in misses)
        {
            if (index >= 0 && index < attempt.Map.Notes.Length)
                attempt.RemoteJudgments[index] = (sender, 2);
        }
    }

    /// <summary>
    /// Players we could spectate: still playing, not us
    /// </summary>
    public static List<Player> Spectatable => [.. Players.Where(p => p.Playing && !p.Finished && p.Id != LocalId).OrderBy(p => p.Name)];

    public static Player SpectatedPlayer => Players.FirstOrDefault(p => p.Id == SpectatedId);

    /// <summary>
    /// Switch to the next (or previous) player still playing. Also used to pick someone when the current one finishes
    /// </summary>
    public static void CycleSpectate(int direction = 1)
    {
        var candidates = Spectatable;

        if (candidates.Count == 0)
        {
            SpectatedId = 0;
            return;
        }

        int index = candidates.FindIndex(p => p.Id == SpectatedId);
        index = index < 0 ? 0 : (index + direction + candidates.Count) % candidates.Count;

        // Jump straight to their cursor rather than sliding across from the last one
        if (SpectatedId != candidates[index].Id && tryGetDelayedCursor(candidates[index].Id, out var position))
            spectateDisplay = position;

        SpectatedId = candidates[index].Id;
    }

    /// <summary>
    /// Where the player's cursor was SPECTATE_DELAY ago, interpolated between samples, so it lines up
    /// with the spectator's delayed playback instead of running ahead of it
    /// </summary>
    private static bool tryGetDelayedCursor(long id, out Vector2 position)
    {
        position = Vector2.Zero;

        if (!cursors.TryGetValue(id, out var history) || history.Count == 0)
            return false;

        ulong now = Time.GetTicksMsec();
        ulong target = now > (ulong)Constants.SPECTATE_DELAY ? now - (ulong)Constants.SPECTATE_DELAY : 0;

        (ulong Time, Vector2 Position) before = default,
            after = default;
        bool hasBefore = false,
            hasAfter = false;

        foreach (var sample in history)
        {
            if (sample.Time <= target)
            {
                before = sample;
                hasBefore = true;
            }
            else
            {
                after = sample;
                hasAfter = true;
                break;
            }
        }

        if (!hasBefore)
        {
            // every sample is newer than the target: play back the oldest we have
            position = history.Peek().Position;
            return true;
        }

        if (!hasAfter)
        {
            position = before.Position;
            return true;
        }

        float t = (float)((double)(target - before.Time) / (double)(after.Time - before.Time));
        position = before.Position.Lerp(after.Position, Mathf.Clamp(t, 0f, 1f));
        return true;
    }

    /// <summary>
    /// Cursor position of the spectated player, played back a beat behind them so it lines up with the
    /// spectator's delayed playback. The delayed lookup already interpolates between streamed samples,
    /// so the result is smooth on its own: layering extra smoothing on top would only add lag and
    /// low-pass fast cursor movement, shrinking a wide spin down into a small blob near the middle
    /// </summary>
    public static Vector2 SpectatedCursor()
    {
        if (SpectatedPlayer is not { Playing: true, Finished: false })
            CycleSpectate();

        // Only move when there's a fresh sample; otherwise hold the last position so the cursor
        // freezes instead of vanishing if the stream briefly stalls
        if (tryGetDelayedCursor(SpectatedId, out var target))
            spectateDisplay = target;

        return spectateDisplay;
    }

    /// <summary>
    /// Keeps a spectator following someone: moves to the next player still playing when the one being watched
    /// gives up or finishes, or reports that nobody is left to watch so the run can end. Checked every frame
    /// while spectating, not just when the cursor is read
    /// </summary>
    public static bool SpectateStillValid()
    {
        if (SpectatedPlayer is { Playing: true, Finished: false })
            return true;

        CycleSpectate();

        return SpectatedPlayer is { Playing: true, Finished: false };
    }

    /// <summary>
    /// Vote to skip to the given note (the one after the break). Skips for everyone once all players still playing
    /// have voted for it
    /// </summary>
    public static void VoteSkip(int target)
    {
        if (!InRoom || localSkipVote == target)
            return;

        localSkipVote = target;

        if (IsHost)
            Instance.countSkipVote(LocalId, target);
        else
            Instance.RpcId(1, MethodName.voteSkip, target);
    }

    /// <summary>
    /// Text for the skip prompt, e.g. "Skip 1/2  ·  press Space to vote"
    /// </summary>
    public static string SkipVoteText(int target, bool complete)
    {
        int votes = skipVoteTarget == target ? skipVoteCount : 0;
        int needed = Math.Max(skipVoteTarget == target ? skipVoteNeeded : Players.Count(p => p.Playing && !p.Finished), 1);
        string action = complete ? "Complete" : "Skip";

        return localSkipVote == target ? $"{action} {votes}/{needed}  ·  waiting for others" : $"{action} {votes}/{needed}  ·  press Space to vote";
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void voteSkip(int target)
    {
        if (IsHost)
            countSkipVote(Multiplayer.GetRemoteSenderId(), target);
    }

    private void countSkipVote(long id, int target)
    {
        if (!skip_votes.TryGetValue(target, out var votes))
            skip_votes[target] = votes = [];

        votes.Add(id);
        resolveSkipVote(target);
    }

    /// <summary>
    /// Someone stopped playing (gave up, finished, left): the votes already in may now be enough
    /// </summary>
    private static void recheckSkipVotes()
    {
        if (!IsHost)
            return;

        foreach (int target in skip_votes.Keys.ToList())
            Instance.resolveSkipVote(target);
    }

    private void resolveSkipVote(int target)
    {
        if (!skip_votes.TryGetValue(target, out var votes))
            return;

        // Only players still playing need to agree, spectators and finished players don't hold it up
        var voters = Players.Where(p => p.Playing && !p.Finished).Select(p => p.Id).ToHashSet();
        int count = votes.Count(voters.Contains);

        Rpc(MethodName.skipVoteUpdate, target, count, voters.Count);

        if (count >= voters.Count)
        {
            skip_votes.Remove(target);
            Rpc(MethodName.skipNow, target);
        }
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void skipVoteUpdate(int target, int count, int needed)
    {
        skipVoteTarget = target;
        skipVoteCount = count;
        skipVoteNeeded = needed;
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void skipNow(int target)
    {
        skipVoteTarget = -1;

        var runner = Game.Instance?.Runner;

        // Only if we're still at the same break (everyone is, the map plays in sync)
        if (
            SceneManager.Scene is Game
            && runner?.Attempt != null
            && runner.ObjectIndicesStart.TryGetValue(typeof(Note), out int next)
            && next == target
        )
            runner.Skip();
    }

    #endregion

    #region Chat

    public static void SendChat(string text)
    {
        text = (text ?? "").Trim();

        if (!InRoom || text == "")
            return;

        if (text.Length > max_chat_length)
            text = text[..max_chat_length];

        if (IsHost)
            Instance.Rpc(MethodName.receiveChat, LocalPlayer?.Name ?? "Host", text, false);
        else
            Instance.RpcId(1, MethodName.relayChat, text);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void relayChat(string text)
    {
        if (!IsHost)
            return;

        // Use the name the host knows, so clients can't speak as someone else
        var player = Players.FirstOrDefault(p => p.Id == Multiplayer.GetRemoteSenderId());
        text = (text ?? "").Trim();

        if (player == null || text == "")
            return;

        Rpc(MethodName.receiveChat, player.Name, text.Length > max_chat_length ? text[..max_chat_length] : text, false);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void receiveChat(string sender, string text, bool system)
    {
        var message = new ChatMessage(sender, text, system);

        Chat.Add(message);

        if (Chat.Count > max_chat_history)
            Chat.RemoveAt(0);

        ChatReceived?.Invoke(message);
    }

    #endregion

    #region Map transfer

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void requestMap(string mapName)
    {
        // Whoever picked a map serves it, so this isn't host only
        long sender = Multiplayer.GetRemoteSenderId();
        var map = MapManager.Maps.FirstOrDefault(m => m.Name == mapName);

        if (map == null)
            return;

        string folder = map.FolderPath;

        Task.Run(() =>
        {
            try
            {
                byte[] data = packMap(folder, mapName);
                int total = (int)Math.Ceiling(data.Length / (double)chunk_size);

                Callable
                    .From(() =>
                    {
                        for (int i = 0; i < total; i++)
                        {
                            int start = i * chunk_size;
                            outgoing_chunks.Enqueue((sender, mapName, i, total, data[start..Math.Min(start + chunk_size, data.Length)]));
                        }

                        Logger.Log($"Multiplayer: sending {mapName} to peer {sender} ({data.Length / 1024}KB, {total} chunks)");
                    })
                    .CallDeferred();
            }
            catch (Exception e)
            {
                Logger.Error($"Multiplayer: couldn't pack {mapName}: {e.Message}");
            }
        });
    }

    /// <summary>
    /// Produce a .phxm archive (zip) for a map, whether it's stored extracted or as a file
    /// </summary>
    private static byte[] packMap(string folderPath, string mapName)
    {
        if (File.Exists(folderPath) && folderPath.GetExtension() == "phxm")
            return File.ReadAllBytes(folderPath);

        string folder = Directory.Exists(folderPath) ? folderPath : MapUtil.FolderOf(mapName);

        using var stream = new MemoryStream();
        ZipFile.CreateFromDirectory(folder, stream, CompressionLevel.Fastest, false);

        return stream.ToArray();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    private void receiveMapChunk(string mapName, int index, int total, byte[] data)
    {
        if (Multiplayer.GetRemoteSenderId() != mapSource)
            return;

        // The name becomes a path on disk, don't let the sender write outside the maps folder
        if (mapName != requestedMap || mapName.IndexOfAny(['/', '\\']) >= 0 || mapName.Contains("..") || total <= 0)
            return;

        if ((long)total * chunk_size > max_map_bytes || index < 0 || index >= total)
            return;

        if (incoming == null || incoming.Name != mapName || incoming.Chunks.Length != total)
            incoming = new(mapName, total);

        if (incoming.Chunks[index] != null)
            return;

        incoming.Chunks[index] = data;
        incoming.Received++;

        float progress = incoming.Received / (float)total;
        var local = LocalPlayer;

        if (incoming.Received < total)
        {
            local?.Download = progress;

            // Don't spam the host with every chunk
            if (progress - lastReportedDownload >= 0.1f || progress < lastReportedDownload)
            {
                lastReportedDownload = progress;
                reportMapStatus(false, progress, true);
            }

            RoomUpdated?.Invoke();
            return;
        }

        var finished = incoming;
        incoming = null;

        string dir = $"{Constants.USER_FOLDER}/cache/multiplayer";
        Directory.CreateDirectory(dir);

        string path = $"{dir}/{finished.Name}.phxm";
        File.WriteAllBytes(path, [.. finished.Chunks.SelectMany(chunk => chunk)]);

        reportMapStatus(false, 1);
        Logger.Log($"Multiplayer: received {finished.Name}, importing");

        _ = importDownloadedMap(path);
    }

    private static async Task importDownloadedMap(string path)
    {
        await MapParser.BulkImport([path]);

        try
        {
            File.Delete(path);
        }
        catch { }
    }

    private void onMapsImported()
    {
        var current = Room?.Current;

        if (!InRoom || current == null || LocalPlayer?.HasMap == true)
            return;

        if (FindMap(current) == null)
        {
            MapCache.Load(false);
        }

        if (FindMap(current) == null)
        {
            // Leave requestedMap set so we don't re-request in a loop
            _ = ToastNotification.Notify("Couldn't import the downloaded map", 2);
            reportMapStatus(false, -1);
            return;
        }

        _ = ToastNotification.Notify("Map downloaded!");
        requestedMap = null;
        applyRoom();
    }

    #endregion
}
