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
    private const int PROTOCOL_VERSION = 1;
    private const int CHUNK_SIZE = 64 * 1024;
    private const int CHUNKS_PER_FRAME = 8;
    private const long MAX_MAP_BYTES = 512L * 1024 * 1024;
    private const double STATS_INTERVAL = 0.1;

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

    private static readonly JsonSerializerOptions jsonOptions = new() { IncludeFields = true };

    private record RoomState(string MapName, string MapHash, double Speed, double StartFrom, string CameraMode, string[] Mods);

    private static RoomState room;
    private static bool applyingRemote = false;
    private static bool broadcastQueued = false;
    private static bool revertQueued = false;
    private static ulong lastRevertToast = 0;
    private static string localName = "Player";
    private static string requestedMap = null;
    private static ulong matchStartedAt = 0;
    private static double statsTimer = 0;
    private static string lastStatsKey = "";

    private class IncomingMap(string name, int total)
    {
        public string Name = name;
        public byte[][] Chunks = new byte[total][];
        public int Received = 0;
    }

    private static IncomingMap incoming;
    private static float lastReportedDownload = 0;

    private static readonly Queue<(long Peer, string Name, int Index, int Total, byte[] Data)> outgoingChunks = [];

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

        // MapParser is autoloaded after us
        Callable.From(() => MapParser.Instance.MapsImportFinished += _ => Callable.From(onMapsImported).CallDeferred()).CallDeferred();

        AddChild(new Scoreboard());
    }

    public override void _Process(double delta)
    {
        if (!InRoom)
            return;

        // Stream queued map chunks a few at a time so we don't stall a frame or flood ENet
        for (int i = 0; i < CHUNKS_PER_FRAME && outgoingChunks.Count > 0; i++)
        {
            var chunk = outgoingChunks.Dequeue();

            if (Multiplayer.GetPeers().Contains((int)chunk.Peer))
            {
                RpcId(chunk.Peer, MethodName.ReceiveMapChunk, chunk.Name, chunk.Index, chunk.Total, chunk.Data);
            }
        }

        statsTimer += delta;

        if (statsTimer >= STATS_INTERVAL)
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

        Instance.Multiplayer.MultiplayerPeer = peer;
        localName = sanitizeName(name);
        HostAddress = $"port {port}";
        State = NetState.Connected;
        Players = [new(localName) { Id = 1, HasMap = Map != null }];
        room = currentRoomState();

        Logger.Log($"Multiplayer: hosting on port {port}");
        _ = ToastNotification.Notify($"Hosting on port {port}");
        RoomUpdated?.Invoke();

        return Error.Ok;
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

        Instance.Multiplayer.MultiplayerPeer = peer;
        localName = sanitizeName(name);
        HostAddress = $"{ip}:{port}";
        State = NetState.Connecting;

        Logger.Log($"Multiplayer: connecting to {ip}:{port}");
        RoomUpdated?.Invoke();

        return Error.Ok;
    }

    public static void Disconnect(bool notify = true)
    {
        if (State == NetState.Offline)
            return;

        // Go offline first, closing the peer can emit disconnect signals that call back into us
        State = NetState.Offline;

        Instance.Multiplayer.MultiplayerPeer?.Close();
        Instance.Multiplayer.MultiplayerPeer = new OfflineMultiplayerPeer();

        Players = [];
        room = null;
        incoming = null;
        requestedMap = null;
        outgoingChunks.Clear();

        if (notify)
            _ = ToastNotification.Notify("Left the room");

        RoomUpdated?.Invoke();
    }

    private void onConnectedToServer()
    {
        RpcId(1, MethodName.Hello, localName, PROTOCOL_VERSION, ProjectSettings.GetSetting("application/config/version").AsString());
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
        }

        RoomUpdated?.Invoke();
    }

    #endregion

    #region Room sync

    private static RoomState currentRoomState() =>
        new(Map?.Name ?? "", Map?.MetadataObjectHash ?? "", Speed, StartFrom, CameraMode.Name, [.. Modifiers.Select(mod => mod.Name)]);

    private static void onRoomSettingChanged()
    {
        if (!InRoom || applyingRemote)
            return;

        if (IsHost)
        {
            if (!broadcastQueued)
            {
                broadcastQueued = true;
                Callable.From(broadcastRoom).CallDeferred();
            }
        }
        else if (!revertQueued)
        {
            // Clients can't change room settings, snap back to the host's
            revertQueued = true;
            Callable
                .From(() =>
                {
                    revertQueued = false;

                    if (!InRoom || room == null || matchesRoom())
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
        var current = currentRoomState();

        return current.MapName == room.MapName
            && current.Speed == room.Speed
            && current.StartFrom == room.StartFrom
            && current.CameraMode == room.CameraMode
            && current.Mods.Order().SequenceEqual(room.Mods.Order());
    }

    private static void broadcastRoom()
    {
        broadcastQueued = false;

        if (!IsHost)
            return;

        var next = currentRoomState();

        if (room == null || room.MapName != next.MapName)
        {
            foreach (var player in Players)
            {
                player.Ready = false;
                player.HasMap = player.Id == 1;
                player.Download = -1;
            }

            broadcastRoster();
        }

        room = next;
        Instance.Rpc(MethodName.SyncRoom, room.MapName, room.MapHash, room.Speed, room.StartFrom, room.CameraMode, room.Mods);
        RoomUpdated?.Invoke();
    }

    private static void broadcastRoster()
    {
        if (!IsHost)
            return;

        Instance.Rpc(MethodName.SyncRoster, JsonSerializer.Serialize(Players, jsonOptions));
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
        if (room == null || IsHost)
            return;

        var map = findMap(room.MapName, room.MapHash);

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

            SetSpeed(room.Speed);
            SetStartFrom(room.StartFrom);

            var cameraMode = Rhythia.CameraModes.FirstOrDefault(mode => mode.Name == room.CameraMode);

            if (cameraMode != null)
                SetCameraMode(cameraMode);

            foreach (var mod in Rhythia.Modifiers)
            {
                SetModifier(mod, room.Mods.Contains(mod.Name));
            }
        }
        finally
        {
            applyingRemote = false;
        }

        if (map != null)
        {
            requestedMap = null;
            reportMapStatus(true, -1);
        }
        else if (!string.IsNullOrEmpty(room.MapName) && requestedMap != room.MapName)
        {
            requestedMap = room.MapName;
            incoming = null;
            lastReportedDownload = 0;
            reportMapStatus(false, 0);
            Instance.RpcId(1, MethodName.RequestMap, room.MapName);
            _ = ToastNotification.Notify("Downloading map from host...");
        }

        RoomUpdated?.Invoke();
    }

    private static void reportMapStatus(bool hasMap, float download)
    {
        var local = LocalPlayer;

        if (local != null)
        {
            local.HasMap = hasMap;
            local.Download = download;
        }

        Instance.RpcId(1, MethodName.UpdateMapStatus, hasMap, download);
    }

    private static string sanitizeName(string name)
    {
        name = (name ?? "").Trim().StripEscapes();

        if (name == "")
            name = "Player";

        return name.Length > 24 ? name[..24] : name;
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void Hello(string name, int protocol, string gameVersion)
    {
        if (!IsHost)
            return;

        long sender = Multiplayer.GetRemoteSenderId();

        if (protocol != PROTOCOL_VERSION)
        {
            RpcId(sender, MethodName.Kicked, $"Version mismatch (host is on {ProjectSettings.GetSetting("application/config/version")})");
            (Multiplayer.MultiplayerPeer as ENetMultiplayerPeer)?.GetPeer((int)sender)?.PeerDisconnectLater();
            return;
        }

        name = sanitizeName(name);
        string unique = name;

        for (int i = 2; Players.Any(p => p.Name == unique); i++)
        {
            unique = $"{name} ({i})";
        }

        Players.Add(new(unique) { Id = sender, HasMap = false });

        _ = ToastNotification.Notify($"{unique} joined");
        Logger.Log($"Multiplayer: {unique} joined (peer {sender}, v{gameVersion})");

        broadcastRoster();

        room = currentRoomState();
        RpcId(sender, MethodName.SyncRoom, room.MapName, room.MapHash, room.Speed, room.StartFrom, room.CameraMode, room.Mods);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void Kicked(string reason)
    {
        _ = ToastNotification.Notify(reason, 2);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void SyncRoster(string json)
    {
        var roster = JsonSerializer.Deserialize<List<Player>>(json, jsonOptions) ?? [];

        // Keep our own live stats, they're fresher than the host's copy
        var local = LocalPlayer;
        var self = roster.FirstOrDefault(p => p.Id == LocalId);

        if (local != null && self != null && local.Playing)
        {
            self.Playing = local.Playing;
            self.Finished = local.Finished;
            self.Alive = local.Alive;
            self.Score = local.Score;
            self.Combo = local.Combo;
            self.Misses = local.Misses;
            self.Accuracy = local.Accuracy;
            self.Progress = local.Progress;
        }

        Players = roster;

        if (State == NetState.Connecting && self != null)
        {
            State = NetState.Connected;
            _ = ToastNotification.Notify($"Joined room as {self.Name}");
        }

        RoomUpdated?.Invoke();
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void SyncRoom(string mapName, string mapHash, double speed, double startFrom, string cameraMode, string[] mods)
    {
        room = new(mapName, mapHash, speed, startFrom, cameraMode, mods);

        if (!MapManager.Initialized)
        {
            MapManager.MapsInitialized += _ => Callable.From(applyRoom).CallDeferred();
            return;
        }

        applyRoom();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void UpdateMapStatus(bool hasMap, float download)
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

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void SetReady(bool ready)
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

    #region Match

    /// <summary>
    /// Called instead of Game.Play when in a room. Host starts the match, clients toggle ready
    /// </summary>
    public static void PlayPressed()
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

            Instance.RpcId(1, MethodName.SetReady, !local.Ready);
            return;
        }

        if (Map == null)
        {
            _ = ToastNotification.Notify("Pick a map first", 1);
            return;
        }

        // Make sure clients have the exact settings we're about to play with
        broadcastRoom();

        var waiting = Players.Where(p => p.Id != 1 && (!p.Ready || !p.HasMap)).Select(p => p.Name).ToArray();

        if (waiting.Length > 0)
        {
            _ = ToastNotification.Notify($"Waiting for: {string.Join(", ", waiting)}", 1);
            return;
        }

        Instance.Rpc(MethodName.StartMatch, room.MapName, room.MapHash, room.Speed, room.StartFrom, room.CameraMode, room.Mods);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void StartMatch(string mapName, string mapHash, double speed, double startFrom, string cameraMode, string[] mods)
    {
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
        lastStatsKey = "";

        // A stale queued start from a previous scene shouldn't block the match
        Game.StartQueued = false;
        SoundManager.Song.Stop();
        Game.Play(map, speed, startFrom, cam, modifiers, [.. Players.Select(p => p.Name)]);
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
        bool finished = attempt.Stopped || leftGame;
        double progress = attempt.Map.Length > 0 ? Math.Clamp(attempt.Progress / attempt.Map.Length, 0, 1) : 0;

        string key = $"{attempt.Score}|{attempt.Combo}|{attempt.Misses}|{attempt.Alive}|{finished}|{progress:F2}";

        if (key == lastStatsKey)
            return;

        lastStatsKey = key;

        var method = finished ? MethodName.ReportFinalStats : MethodName.ReportStats;
        Rpc(method, attempt.Score, attempt.Combo, attempt.Misses, attempt.Accuracy, progress, attempt.Alive, finished);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    private void ReportStats(uint score, uint combo, uint misses, double accuracy, double progress, bool alive, bool finished)
    {
        applyStats(score, combo, misses, accuracy, progress, alive, finished);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReportFinalStats(uint score, uint combo, uint misses, double accuracy, double progress, bool alive, bool finished)
    {
        applyStats(score, combo, misses, accuracy, progress, alive, finished);
    }

    private void applyStats(uint score, uint combo, uint misses, double accuracy, double progress, bool alive, bool finished)
    {
        long sender = Multiplayer.GetRemoteSenderId();

        if (sender == 0)
            sender = LocalId;

        var player = Players.FirstOrDefault(p => p.Id == sender);

        if (player == null || player.Finished)
            return;

        player.Playing = true;
        player.Score = score;
        player.Combo = combo;
        player.Misses = misses;
        player.Accuracy = accuracy;
        player.Progress = progress;
        player.Alive = alive;
        player.Finished = finished;
    }

    #endregion

    #region Map transfer

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void RequestMap(string mapName)
    {
        if (!IsHost)
            return;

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
                int total = (int)Math.Ceiling(data.Length / (double)CHUNK_SIZE);

                Callable
                    .From(() =>
                    {
                        for (int i = 0; i < total; i++)
                        {
                            int start = i * CHUNK_SIZE;
                            outgoingChunks.Enqueue((sender, mapName, i, total, data[start..Math.Min(start + CHUNK_SIZE, data.Length)]));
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

        string folder = Directory.Exists(folderPath) ? folderPath : $"{MapUtil.MapsFolder}/{mapName}";

        using var stream = new MemoryStream();
        ZipFile.CreateFromDirectory(folder, stream, CompressionLevel.Fastest, false);

        return stream.ToArray();
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    private void ReceiveMapChunk(string mapName, int index, int total, byte[] data)
    {
        // The name becomes a path on disk, don't let the host write outside the maps folder
        if (mapName != requestedMap || mapName.IndexOfAny(['/', '\\']) >= 0 || mapName.Contains("..") || total <= 0)
            return;

        if ((long)total * CHUNK_SIZE > MAX_MAP_BYTES || index < 0 || index >= total)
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
            if (local != null)
                local.Download = progress;

            // Don't spam the host with every chunk
            if (progress - lastReportedDownload >= 0.1f || progress < lastReportedDownload)
            {
                lastReportedDownload = progress;
                reportMapStatus(false, progress);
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
        if (!InRoom || IsHost || room == null || LocalPlayer?.HasMap == true)
            return;

        if (findMap(room.MapName, room.MapHash) == null)
        {
            MapCache.Load(false);
        }

        if (findMap(room.MapName, room.MapHash) == null)
        {
            // Leave requestedMap set so we don't re-request in a loop
            _ = ToastNotification.Notify("Couldn't import the host's map", 2);
            reportMapStatus(false, -1);
            return;
        }

        _ = ToastNotification.Notify("Map downloaded!");
        requestedMap = null;
        applyRoom();
    }

    #endregion
}
