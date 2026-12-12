using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;

/// <summary>
/// Collaborative mapping: one person hosts a session for the map they have open, others join with the host's
/// address and a 4-digit code, and everyone edits the same map live. Note edits travel as small add/remove changes
/// so two people editing at once don't overwrite each other; timing points and song details sync as a whole.
/// Everyone's selection and playhead show on the overview timeline. Runs on its own connection (port 7778 by
/// default), separate from multiplayer lobbies
/// </summary>
public partial class MapEditorCollab : Node
{
    public const int DEFAULT_PORT = 7778;
    private const int protocol_version = 1;
    private const int chunk_size = 64 * 1024;

    private static readonly Color[] player_colors =
    [
        new(1f, 0.45f, 0.45f),
        new(0.45f, 0.75f, 1f),
        new(0.5f, 0.95f, 0.55f),
        new(1f, 0.82f, 0.35f),
        new(0.8f, 0.55f, 1f),
        new(1f, 0.6f, 0.85f),
        new(0.4f, 0.95f, 0.9f),
        new(1f, 0.65f, 0.35f),
    ];

    public sealed class Collaborator
    {
        public int Peer;
        public string Name = "";
        public Color Color;
        public double SelectionFrom = -1;
        public double SelectionTo = -1;
        public double Time;
    }

    // A fresh multiplayer API starts with an "offline" placeholder peer that reports itself as connected, so only a
    // real network peer means we're in a session
    public bool Active =>
        !closing
        && multiplayer?.MultiplayerPeer is ENetMultiplayerPeer peer
        && peer.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Disconnected;

    // Leaving, waiting a moment so the "session closed" message reaches everyone before the connection drops
    private bool closing;

    public bool IsHost { get; private set; }

    /// <summary>
    /// The 4-digit code people need to join (the host's own, or the one used to join)
    /// </summary>
    public string Code { get; private set; } = "";

    public readonly Dictionary<int, Collaborator> Players = [];

    public event Action Changed;

    /// <summary>
    /// A session you were in ended: you left, the host closed it, or the connection dropped
    /// </summary>
    public event Action SessionEnded;

    private MapEditor editor;
    private SceneMultiplayer multiplayer;
    private string localName = "Player";
    private string joinCode = "";
    private bool sessionReady;

    // What every peer last agreed on, so local edits can be sent as a difference
    private List<EditorNote> synced = [];
    private string syncedState = "";

    private double presenceTimer;
    private double stateTimer;
    private double checksumTimer;
    private int mismatches;

    // A joining player's incoming song
    private byte[][] audioChunks;
    private int audioReceived;
    private string pendingMeta;
    private string pendingState;
    private byte[] pendingNotes;

    // Edits that arrive while the map is still downloading, applied once it's loaded
    private readonly List<(byte[] added, byte[] removed)> queuedEdits = [];

    // Songs being sent to joining players, a few pieces per frame
    private readonly List<(int peer, byte[] data, int next, int total)> uploads = [];

    public MapEditorCollab(MapEditor owner)
    {
        editor = owner;
        Name = "Collab";
    }

    public MapEditorCollab()
        : this(null) { }

    public override void _Ready()
    {
        // Its own multiplayer API for this branch, so sessions and lobbies never mix
        multiplayer = new SceneMultiplayer();
        GetTree().SetMultiplayer(multiplayer, GetPath());

        multiplayer.PeerConnected += id => { };
        multiplayer.PeerDisconnected += onPeerDisconnected;
        multiplayer.ConnectedToServer += onConnectedToServer;
        multiplayer.ConnectionFailed += () =>
        {
            _ = ToastNotification.Notify("Couldn't reach the session", 2);
            Leave();
        };
        multiplayer.ServerDisconnected += () =>
        {
            _ = ToastNotification.Notify("The mapping session ended", 1);
            Leave();
        };
    }

    // Hosting and joining

    public Error Host(string name, int port)
    {
        Leave();

        var peer = new ENetMultiplayerPeer();
        var error = peer.CreateServer(port, 16);

        if (error != Error.Ok)
            return error;

        multiplayer.MultiplayerPeer = peer;
        IsHost = true;
        localName = name;
        Code = new Random().Next(0, 10000).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
        sessionReady = true;

        Players.Clear();
        Players[1] = new Collaborator
        {
            Peer = 1,
            Name = name,
            Color = player_colors[0],
        };

        synced = editor.Notes.Select(note => note.Clone()).ToList();
        syncedState = editor.SessionState();

        Changed?.Invoke();
        return Error.Ok;
    }

    public Error Join(string name, string address, int port, string code)
    {
        Leave();

        var peer = new ENetMultiplayerPeer();
        var error = peer.CreateClient(address, port);

        if (error != Error.Ok)
            return error;

        multiplayer.MultiplayerPeer = peer;
        IsHost = false;
        localName = name;
        joinCode = code;
        Code = code;
        sessionReady = false;
        Players.Clear();

        Changed?.Invoke();
        return Error.Ok;
    }

    public void Leave()
    {
        bool wasInSession = Active;

        if (multiplayer?.MultiplayerPeer is ENetMultiplayerPeer peer && !closing)
        {
            if (IsHost && wasInSession)
            {
                // Tell everyone it's over, then close once that's been sent
                Rpc(MethodName.sessionClosed);
                closing = true;
                GetTree().CreateTimer(0.3).Timeout += () =>
                {
                    peer.Close();

                    if (multiplayer.MultiplayerPeer == peer)
                        multiplayer.MultiplayerPeer = null;

                    closing = false;
                };
            }
            else
            {
                peer.Close();
                multiplayer.MultiplayerPeer = null;
            }
        }

        IsHost = false;
        sessionReady = false;
        Code = "";
        Players.Clear();
        audioChunks = null;
        queuedEdits.Clear();
        uploads.Clear();
        Changed?.Invoke();

        if (wasInSession)
            SessionEnded?.Invoke();
    }

    private void onConnectedToServer() => RpcId(1, MethodName.hello, localName, joinCode, protocol_version);

    private void onPeerDisconnected(long id)
    {
        if (!IsHost || !Players.Remove((int)id))
            return;

        broadcastPlayers();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void hello(string name, string code, int protocol)
    {
        if (!IsHost)
            return;

        int sender = multiplayer.GetRemoteSenderId();

        // The code keeps out anyone who only knows the address
        if (code != Code || protocol != protocol_version)
        {
            RpcId(sender, MethodName.rejected, protocol != protocol_version ? "That session is on a different version" : "Wrong session code");
            GetTree().CreateTimer(0.5).Timeout += () =>
            {
                // They usually leave on their own after the rejection
                if (multiplayer.MultiplayerPeer is ENetMultiplayerPeer peer && multiplayer.GetPeers().Contains(sender))
                    peer.DisconnectPeer(sender);
            };
            return;
        }

        Players[sender] = new Collaborator
        {
            Peer = sender,
            Name = string.IsNullOrWhiteSpace(name) ? "Player" : name[..Math.Min(name.Length, 24)],
            Color = player_colors[Players.Count % player_colors.Length],
        };

        // Send the map: details and notes first, then the song in pieces
        byte[] audio = editor.SessionAudio() ?? [];
        int total = Math.Max(1, (int)Math.Ceiling(audio.Length / (double)chunk_size));

        RpcId(sender, MethodName.receiveSession, editor.SessionMeta(), editor.SessionState(), encode(editor.Notes), total);

        uploads.Add((sender, audio, 0, total));

        broadcastPlayers();
        _ = ToastNotification.Notify($"{Players[sender].Name} joined the mapping session");
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void sessionClosed()
    {
        _ = ToastNotification.Notify("The host ended the mapping session", 1);
        Leave();
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void rejected(string reason)
    {
        _ = ToastNotification.Notify(reason, 2);
        Leave();
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void receiveSession(string meta, string state, byte[] notes, int audioChunkCount)
    {
        pendingMeta = meta;
        pendingState = state;
        pendingNotes = notes;
        audioChunks = new byte[audioChunkCount][];
        audioReceived = 0;
        _ = ToastNotification.Notify("Downloading the map...");
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void receiveAudio(int index, byte[] data)
    {
        if (audioChunks == null || index < 0 || index >= audioChunks.Length || audioChunks[index] != null)
            return;

        audioChunks[index] = data;

        if (++audioReceived < audioChunks.Length)
            return;

        byte[] audio = audioChunks.SelectMany(chunk => chunk).ToArray();
        audioChunks = null;

        var notes = decode(pendingNotes);
        editor.LoadSession(pendingMeta, pendingState, notes, audio.Length > 0 ? audio : null);

        synced = notes.Select(note => note.Clone()).ToList();
        syncedState = editor.SessionState();
        sessionReady = true;

        foreach (var (added, removed) in queuedEdits)
            applyLocally(added, removed);

        queuedEdits.Clear();
        _ = ToastNotification.Notify("Joined the mapping session");
    }

    // Players

    private void broadcastPlayers()
    {
        string list = Json.Stringify(
            new Godot.Collections.Array(
                Players.Values.Select(player =>
                    (Variant)
                        new Godot.Collections.Dictionary
                        {
                            ["peer"] = player.Peer,
                            ["name"] = player.Name,
                            ["color"] = player.Color.ToHtml(false),
                        }
                )
            )
        );

        Rpc(MethodName.receivePlayers, list);
        Changed?.Invoke();
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void receivePlayers(string list)
    {
        var known = Players.ToDictionary(pair => pair.Key, pair => pair.Value);
        Players.Clear();

        foreach (var entry in Json.ParseString(list).AsGodotArray())
        {
            var data = entry.AsGodotDictionary();
            int peer = data["peer"].AsInt32();
            var player = known.TryGetValue(peer, out var existing) ? existing : new Collaborator { Peer = peer };
            player.Name = data["name"].AsString();
            player.Color = Color.FromHtml(data["color"].AsString());
            Players[peer] = player;
        }

        Changed?.Invoke();
    }

    public bool IsLocal(int peer) => multiplayer.MultiplayerPeer != null && peer == multiplayer.GetUniqueId();

    // Note edits

    /// <summary>
    /// Call after the notes change locally: sends what was added and removed since everyone last agreed
    /// </summary>
    public void LocalNotesChanged()
    {
        if (!Active || !sessionReady)
            return;

        var before = synced.GroupBy(key).ToDictionary(group => group.Key, group => group.Count());
        var after = editor.Notes.GroupBy(key).ToDictionary(group => group.Key, group => group.Count());

        var added = new List<EditorNote>();
        var removed = new List<EditorNote>();

        foreach (var (note, count) in after)
        {
            for (int i = before.GetValueOrDefault(note); i < count; i++)
                added.Add(new EditorNote(note.Ms, note.X, note.Y));
        }

        foreach (var (note, count) in before)
        {
            for (int i = after.GetValueOrDefault(note); i < count; i++)
                removed.Add(new EditorNote(note.Ms, note.X, note.Y));
        }

        if (added.Count == 0 && removed.Count == 0)
            return;

        synced = editor.Notes.Select(note => note.Clone()).ToList();

        if (IsHost)
            Rpc(MethodName.applyEdit, encode(added), encode(removed));
        else
            RpcId(1, MethodName.submitEdit, encode(added), encode(removed));
    }

    private static (int Ms, float X, float Y) key(EditorNote note) => (note.Ms, (float)Math.Round(note.X, 3), (float)Math.Round(note.Y, 3));

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void submitEdit(byte[] added, byte[] removed)
    {
        if (!IsHost)
            return;

        int sender = multiplayer.GetRemoteSenderId();

        if (!Players.ContainsKey(sender))
            return;

        applyLocally(added, removed);

        // Pass it on to everyone else
        foreach (int peer in Players.Keys.Where(peer => peer != 1 && peer != sender))
            RpcId(peer, MethodName.applyEdit, added, removed);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void applyEdit(byte[] added, byte[] removed)
    {
        if (!sessionReady)
        {
            queuedEdits.Add((added, removed));
            return;
        }

        applyLocally(added, removed);
    }

    private void applyLocally(byte[] added, byte[] removed)
    {
        var add = decode(added);
        var remove = decode(removed);

        // What everyone agreed on moves first, so applying the edit isn't mistaken for a new local one
        foreach (var note in remove)
        {
            var match = synced.Find(existing => key(existing) == key(note));

            if (match != null)
                synced.Remove(match);
        }

        synced.AddRange(add.Select(note => note.Clone()));
        editor.ApplyRemoteEdit(add, remove);
    }

    // Catching up when out of step

    /// <summary>
    /// A fingerprint of a note list that doesn't depend on order
    /// </summary>
    private static string checksum(IEnumerable<EditorNote> notes)
    {
        var keys = notes.Select(key).Select(k => $"{k.Ms},{k.X},{k.Y}").Order(StringComparer.Ordinal);
        byte[] hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join(";", keys)));
        return Convert.ToHexString(hash);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void receiveChecksum(string hostChecksum)
    {
        if (!sessionReady)
            return;

        // Twice in a row, so an edit still on its way isn't mistaken for drifting
        mismatches = checksum(editor.Notes) == hostChecksum ? 0 : mismatches + 1;

        if (mismatches >= 2)
        {
            mismatches = 0;
            RpcId(1, MethodName.requestNotes);
        }
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void requestNotes()
    {
        int sender = multiplayer.GetRemoteSenderId();

        if (IsHost && Players.ContainsKey(sender))
            RpcId(sender, MethodName.receiveNotes, encode(editor.Notes));
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void receiveNotes(byte[] notes)
    {
        var all = decode(notes);
        synced = all.Select(note => note.Clone()).ToList();
        editor.ReplaceNotes(all);
    }

    // Timing points, bookmarks and song details

    private void checkState()
    {
        string state = editor.SessionState();

        if (state == syncedState)
            return;

        syncedState = state;

        if (IsHost)
            Rpc(MethodName.applyState, state);
        else
            RpcId(1, MethodName.submitState, state);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void submitState(string state)
    {
        if (!IsHost || !Players.ContainsKey(multiplayer.GetRemoteSenderId()))
            return;

        int sender = multiplayer.GetRemoteSenderId();
        editor.ApplySessionState(state);
        syncedState = editor.SessionState();

        foreach (int peer in Players.Keys.Where(peer => peer != 1 && peer != sender))
            RpcId(peer, MethodName.applyState, state);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void applyState(string state)
    {
        if (!sessionReady)
        {
            pendingState = state;
            return;
        }

        editor.ApplySessionState(state);
        syncedState = editor.SessionState();
    }

    // Where everyone is

    private void sendUploads()
    {
        const int per_frame = 8;

        for (int u = uploads.Count - 1; u >= 0; u--)
        {
            var (peer, data, next, total) = uploads[u];

            // They left before it finished
            if (!Players.ContainsKey(peer))
            {
                uploads.RemoveAt(u);
                continue;
            }

            int end = Math.Min(total, next + per_frame);

            for (int i = next; i < end; i++)
            {
                int start = i * chunk_size;
                int length = Math.Max(0, Math.Min(chunk_size, data.Length - start));
                RpcId(peer, MethodName.receiveAudio, i, data.AsSpan(start, length).ToArray());
            }

            if (end >= total)
                uploads.RemoveAt(u);
            else
                uploads[u] = (peer, data, end, total);
        }
    }

    public override void _Process(double delta)
    {
        if (IsHost && uploads.Count > 0)
            sendUploads();

        if (!Active || !sessionReady)
            return;

        stateTimer += delta;

        if (stateTimer >= 0.5)
        {
            stateTimer = 0;
            checkState();
        }

        // Every couple of seconds the host shares a fingerprint of its notes, so anyone who drifted (two people
        // changing the same note at once can arrive in different orders) catches up
        checksumTimer += delta;

        if (IsHost && checksumTimer >= 2)
        {
            checksumTimer = 0;
            Rpc(MethodName.receiveChecksum, checksum(editor.Notes));
        }

        presenceTimer += delta;

        if (presenceTimer < 0.1)
            return;

        presenceTimer = 0;

        double from = editor.Selected.Count > 0 ? editor.Selected.Min(note => note.Ms) : -1;
        double to = editor.Selected.Count > 0 ? editor.Selected.Max(note => note.Ms) : -1;

        if (IsHost)
        {
            updatePresence(1, from, to, editor.Time);
            Rpc(MethodName.receivePresence, 1, from, to, editor.Time);
        }
        else
        {
            RpcId(1, MethodName.submitPresence, from, to, editor.Time);
        }
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered, TransferChannel = 2)]
    private void submitPresence(double from, double to, double time)
    {
        if (!IsHost)
            return;

        int sender = multiplayer.GetRemoteSenderId();

        if (!Players.ContainsKey(sender))
            return;

        updatePresence(sender, from, to, time);
        Rpc(MethodName.receivePresence, sender, from, to, time);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered, TransferChannel = 2)]
    private void receivePresence(int peer, double from, double to, double time) => updatePresence(peer, from, to, time);

    private void updatePresence(int peer, double from, double to, double time)
    {
        if (!Players.TryGetValue(peer, out var player))
            return;

        player.SelectionFrom = from;
        player.SelectionTo = to;
        player.Time = time;
    }

    // Notes as bytes: milliseconds, x, y

    private static byte[] encode(IEnumerable<EditorNote> notes)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        foreach (var note in notes)
        {
            writer.Write(note.Ms);
            writer.Write(note.X);
            writer.Write(note.Y);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static List<EditorNote> decode(byte[] data)
    {
        var notes = new List<EditorNote>();

        if (data == null)
            return notes;

        using var reader = new BinaryReader(new MemoryStream(data));

        while (reader.BaseStream.Position + 12 <= reader.BaseStream.Length)
            notes.Add(new EditorNote(reader.ReadInt32(), reader.ReadSingle(), reader.ReadSingle()));

        return notes;
    }
}
