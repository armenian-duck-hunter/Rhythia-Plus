using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Godot;

/// <summary>
/// A note while it's being edited. Grid units like the game: -1 to 1 for the nine cells, Y up
/// </summary>
public sealed class EditorNote(int ms, float x, float y)
{
    public int Ms = ms;
    public float X = x;
    public float Y = y;

    public EditorNote Clone() => new(Ms, X, Y);
}

/// <summary>
/// A tempo from this time on, until the next timing point
/// </summary>
public sealed class TimingPoint(double ms, double bpm)
{
    public double Ms = ms;
    public double Bpm = bpm;
}

/// <summary>
/// A named section of the map, for jumping around
/// </summary>
public sealed class Bookmark(string name, double start, double end)
{
    public string Name = name;
    public double Start = start;
    public double End = end;
}

/// <summary>
/// The in-game map editor, built after Sound Space Quantum Editor: notes on the 3x3 grid against the song, timing
/// points with beat snapping, a waveform timeline, bookmarks, pattern tools (flip, rotate, scale, Bezier curves,
/// pattern binds), quantum placement, a metronome, autosave and playtesting from any point.
/// Split over MapEditor.cs (state, playback, input, saving), MapEditor.Ui.cs and MapEditor.Tools.cs
/// </summary>
public partial class MapEditor : CanvasLayer
{
    private static MapEditor instance;

    public static bool IsOpen => IsInstanceValid(instance) && instance.root.Visible;

    /// <summary>
    /// A playtest started from the editor is running. It doesn't save scores, pp or replays, and ending it comes back
    /// to the editor instead of the results screen
    /// </summary>
    public static bool Playtesting { get; set; }

    private static bool returnAfterPlaytest;

    public static readonly int[] SNAPS = [1, 2, 3, 4, 6, 8, 12, 16, 24, 32];
    public static readonly double[] SPEEDS = [0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0];

    // Q W E / A S D / Z X C are the nine cells, like other Sound Space editors
    public static readonly Dictionary<Key, Vector2> CELL_KEYS = new()
    {
        [Key.Q] = new(-1, 1),
        [Key.W] = new(0, 1),
        [Key.E] = new(1, 1),
        [Key.A] = new(-1, 0),
        [Key.S] = new(0, 0),
        [Key.D] = new(1, 0),
        [Key.Z] = new(-1, -1),
        [Key.X] = new(0, -1),
        [Key.C] = new(1, -1),
    };

    private static string editorFolder => Path.Combine(Constants.USER_FOLDER, "editor");

    // The map being edited
    public readonly List<EditorNote> Notes = [];
    public readonly HashSet<EditorNote> Selected = [];
    public readonly List<TimingPoint> TimingPoints = [];
    public readonly List<Bookmark> Bookmarks = [];
    public MapEditorWaveform Waveform = new();
    private string mapName;
    private byte[] audioBuffer;
    private byte[] coverBuffer;
    private byte[] videoBuffer;

    /// <summary>
    /// Work in progress: new maps start as WIP (no pp) until the mapper marks them complete
    /// </summary>
    private bool wip = true;

    public int Snap = 4;
    public double Time;
    public double Length = 1000;
    public bool Dirty;

    private readonly List<List<EditorNote>> undo = [];
    private readonly List<List<EditorNote>> redo = [];

    private AudioStreamPlayer player;
    private double playbackRate = 1;
    private double lastPlayTime;
    private double autosaveTimer;
    private int lastSelectedCount;

    public bool Playing => player.Playing;

    /// <summary>
    /// Collaborative mapping session for the open map (inactive unless hosting or joined)
    /// </summary>
    public MapEditorCollab Collab { get; private set; }

    /// <summary>
    /// Start a new map: pick the song first
    /// </summary>
    public static void OpenNew()
    {
        if (!canOpen())
            return;

        ensureInstance();
        instance.audioDialog.Show();
    }

    /// <summary>
    /// Edit a map from the maps folder
    /// </summary>
    public static void OpenMap(Map map)
    {
        if (!canOpen() || map == null)
            return;

        ensureInstance();
        instance.loadMap(map);
    }

    /// <summary>
    /// Open a map and host a mapping session for it (from the Map Editor screen)
    /// </summary>
    public static void HostSession(Map map, string name, int port)
    {
        if (!canOpen() || map == null)
            return;

        ensureInstance();
        instance.loadMap(map);

        if (!IsOpen)
            return;

        var error = instance.Collab.Host(name, port);

        if (error != Error.Ok)
        {
            _ = ToastNotification.Notify($"Couldn't host on port {port} ({error})", 2);
            return;
        }

        _ = ToastNotification.Notify($"Hosting a mapping session. Code {instance.Collab.Code}");
    }

    // Set when hosting with no map picked: the session starts once the new map is made
    private (string name, int port)? hostAfterNewMap;

    /// <summary>
    /// Make a new map (pick its song) and host a session for it straight away
    /// </summary>
    public static void NewMapAndHost(string name, int port)
    {
        if (!canOpen())
            return;

        ensureInstance();
        instance.hostAfterNewMap = (name, port);
        instance.audioDialog.Show();
    }

    /// <summary>
    /// Join someone's mapping session. The editor opens once their map has downloaded
    /// </summary>
    public static void JoinSession(string name, string address, int port, string code)
    {
        if (!canOpen())
            return;

        ensureInstance();
        var error = instance.Collab.Join(name, address, port, code);

        _ = ToastNotification.Notify(error == Error.Ok ? "Connecting to the session..." : $"Couldn't connect ({error})", error == Error.Ok ? 0 : 2);
    }

    /// <summary>
    /// The map that was open last, for Edit Last Map
    /// </summary>
    public static string LastMapName => EditorSettings.Load().LastMap;

    /// <summary>
    /// Back from a playtest: show the editor again where it was
    /// </summary>
    public static void ReturnFromPlaytest()
    {
        if (!returnAfterPlaytest || !IsInstanceValid(instance))
            return;

        returnAfterPlaytest = false;
        instance.show();
    }

    private static bool canOpen()
    {
        if (Lobby.InRoom)
        {
            _ = ToastNotification.Notify("The editor isn't available in a multiplayer room", 1);
            return false;
        }

        return true;
    }

    private static void ensureInstance()
    {
        if (IsInstanceValid(instance))
            return;

        instance = new MapEditor { Name = "MapEditor" };
        SceneManager.Instance.AddChild(instance);
    }

    public override void _Ready()
    {
        Layer = 100;
        Settings = EditorSettings.Load();

        player = new AudioStreamPlayer();
        AddChild(player);

        Collab = new MapEditorCollab(this);
        AddChild(Collab);

        // Leaving a session (or it ending) closes the editor and goes back to the Map Editor screen
        Collab.SessionEnded += () =>
        {
            if (root.Visible)
                close();

            if (SceneManager.Scene is MainMenu menu)
                menu.Transition(menu.MapEditorMenu);
        };

        setupTools();
        buildUi();
    }

    // Loading

    private void startNew(string audioPath) => ConvertSong(audioPath, buffer => startNewWith(audioPath, buffer));

    private void startNewWith(string audioPath, byte[] buffer)
    {
        mapName = null;
        audioBuffer = buffer;
        coverBuffer = null;
        videoBuffer = null;

        Notes.Clear();
        TimingPoints.Clear();
        TimingPoints.Add(new TimingPoint(0, 120));
        Bookmarks.Clear();
        Snap = 4;

        // Best guess at the song name from the file name, "Artist - Title" if it's written that way
        string fileName = Path.GetFileNameWithoutExtension(audioPath);
        string[] parts = fileName.Split(" - ", 2);
        artistInput.Text = parts.Length == 2 ? parts[0].Trim() : "";
        titleInput.Text = (parts.Length == 2 ? parts[1] : fileName).Trim();
        mappersInput.Text = "";
        difficultyOption.Selected = 0;
        difficultyNameInput.Text = "";
        wip = true;

        setupAudio();
        resetHistory();
        Dirty = true;
        show();

        if (hostAfterNewMap is (string hostName, int port))
        {
            hostAfterNewMap = null;
            var error = Collab.Host(hostName, port);

            _ = ToastNotification.Notify(
                error == Error.Ok ? $"Hosting a mapping session. Code {Collab.Code}" : $"Couldn't host on port {port} ({error})",
                error == Error.Ok ? 0 : 2
            );
        }
    }

    private void loadMap(Map listed)
    {
        Map map;

        try
        {
            map = MapParser.Decode(listed.FolderPath);
        }
        catch
        {
            _ = ToastNotification.Notify("Couldn't open that map", 2);
            return;
        }

        mapName = map.Name;
        audioBuffer = map.AudioBuffer;
        coverBuffer = map.CoverBuffer;
        videoBuffer = map.VideoBuffer;

        Notes.Clear();
        Notes.AddRange(map.Notes.Select(note => new EditorNote(note.Millisecond, note.X, note.Y)));
        sortNotes();

        artistInput.Text = map.Artist;
        titleInput.Text = map.Title;
        mappersInput.Text = string.Join(", ", map.Mappers.Where(mapper => mapper != "N/A"));
        difficultyOption.Selected = Math.Clamp(map.Difficulty, 0, Constants.DIFFICULTIES.Length - 1);
        difficultyNameInput.Text = map.DifficultyName == Constants.DIFFICULTIES[map.Difficulty] ? "" : map.DifficultyName;
        wip = map.Wip;

        loadProject(listed.FolderPath);
        setupAudio();
        resetHistory();
        Dirty = false;

        // A song the game can't play (like a flac saved by an older version): convert it, save to keep it
        if (audioBuffer is { Length: > 4 } && !AudioConverter.IsPlayable(audioBuffer))
        {
            convert(
                audioBuffer,
                converted =>
                {
                    audioBuffer = converted;
                    double keep = Time;
                    setupAudio();
                    Seek(keep);
                    Dirty = true;
                    _ = ToastNotification.Notify("Converted the song to ogg. Save to keep it");
                }
            );
        }

        // Old .txt maps come without their song
        if (player.Stream == null && audioBuffer is not { Length: > 4 })
            _ = ToastNotification.Notify("This map has no song yet. Choose one to hear it while you edit", 1);

        Settings.LastMap = mapName;
        Settings.Save();
        show();
    }

    private void setupAudio()
    {
        player.Stop();
        player.Stream = audioBuffer is { Length: > 4 } ? Util.Audio.LoadStream(audioBuffer) : null;
        player.PitchScale = (float)playbackRate;
        applyVolume();

        Waveform = MapEditorWaveform.Decode(audioBuffer);

        double songLength = player.Stream?.GetLength() * 1000 ?? 0;
        Length = Math.Max(Math.Max(songLength, Notes.Count > 0 ? Notes[^1].Ms + 1000 : 0), 1000);
        Time = 0;
        lastPlayTime = 0;

        coverPreview.Texture =
            coverBuffer != null && Util.Misc.LoadImageFromBuffer(coverBuffer) is Image image ? ImageTexture.CreateFromImage(image) : Map.DefaultCover;

        Selected.Clear();
        refreshAllPanels();
        noSongButton.Visible = player.Stream == null;
    }

    private void applyVolume()
    {
        // Same loudness as the song in game
        var settings = SettingsManager.Instance.Settings;
        player.VolumeDb = SoundManager.ComputeVolumeDb((float)settings.VolumeMusic.Value, (float)settings.VolumeMaster.Value, 70);
    }

    private void setCover(string path)
    {
        var image = Image.LoadFromFile(path);

        if (image == null || image.IsEmpty())
        {
            _ = ToastNotification.Notify("Couldn't load that image", 2);
            return;
        }

        // The map format stores the cover as cover.png
        coverBuffer = image.SavePngToBuffer();
        coverPreview.Texture = ImageTexture.CreateFromImage(image);
        Dirty = true;
    }

    // Editor-only data (timing points, bookmarks, snap) has no place in the map format, so it lives next to the map

    private static string projectPath(string folder) => Path.Combine(folder, "editor.json");

    private void loadProject(string folder)
    {
        TimingPoints.Clear();
        Bookmarks.Clear();
        Snap = 4;

        try
        {
            if (File.Exists(projectPath(folder)))
            {
                using var json = JsonDocument.Parse(File.ReadAllText(projectPath(folder)));
                var project = json.RootElement;

                if (project.TryGetProperty("timing", out var timing))
                {
                    foreach (var point in timing.EnumerateArray())
                        TimingPoints.Add(
                            new TimingPoint(point.GetProperty("ms").GetDouble(), Math.Clamp(point.GetProperty("bpm").GetDouble(), 1, 2000))
                        );
                }
                else if (project.TryGetProperty("bpm", out var bpm))
                {
                    // The first version of the editor stored a single BPM and offset
                    TimingPoints.Add(new TimingPoint(project.TryGetProperty("offset", out var offset) ? offset.GetDouble() : 0, bpm.GetDouble()));
                }

                if (project.TryGetProperty("bookmarks", out var bookmarks))
                {
                    foreach (var mark in bookmarks.EnumerateArray())
                        Bookmarks.Add(
                            new Bookmark(
                                mark.GetProperty("name").GetString() ?? "",
                                mark.GetProperty("start").GetDouble(),
                                mark.GetProperty("end").GetDouble()
                            )
                        );
                }

                if (project.TryGetProperty("snap", out var snap) && SNAPS.Contains(snap.GetInt32()))
                    Snap = snap.GetInt32();
            }
        }
        catch (Exception exception)
        {
            Logger.Error($"Editor: couldn't read the editor data: {exception.Message}");
        }

        if (TimingPoints.Count == 0)
            TimingPoints.Add(new TimingPoint(0, 120));

        SortTimingPoints();
    }

    private void saveProject(string folder)
    {
        try
        {
            var project = new
            {
                timing = TimingPoints.Select(point => new { ms = point.Ms, bpm = point.Bpm }),
                bookmarks = Bookmarks.Select(mark => new
                {
                    name = mark.Name,
                    start = mark.Start,
                    end = mark.End,
                }),
                snap = Snap,
            };

            File.WriteAllText(projectPath(folder), JsonSerializer.Serialize(project));
        }
        catch (Exception exception)
        {
            Logger.Error($"Editor: couldn't save the editor data: {exception.Message}");
        }
    }

    // Showing and hiding

    private void show()
    {
        root.Visible = true;

        // Gameplay hides or captures the mouse, and a playtest comes straight back here without the results screen
        // that would normally bring it back
        MenuCursor.Instance?.UpdateVisible(SettingsManager.Instance.Settings.UseCursorInMenus.Value);

        ToastNotification.OverlayHost = root;
        GetViewport().GuiReleaseFocus();

        // The editor plays the song itself, so the menu music and jukebox step aside
        SoundManager.Song.StreamPaused = true;
        SoundManager.RefreshMenuMusicPlayback();
        applyVolume();
        updateLabels();
    }

    private void close()
    {
        if (Collab.Active)
        {
            Collab.Leave();
            _ = ToastNotification.Notify("Left the mapping session");
        }

        player.Stop();
        root.Visible = false;
        ToastNotification.OverlayHost = null;
        Selected.Clear();

        SoundManager.Song.StreamPaused = false;
        SoundManager.RefreshMenuMusicPlayback();

        Stats.Save();
        Stats.Instance.ForceUpdate();
    }

    private void tryClose() => confirmUnsaved("Close the editor", close);

    /// <summary>
    /// Leave the session, asking first if the host has unsaved changes (their map only exists on their side)
    /// </summary>
    public void LeaveSession()
    {
        if (Collab.IsHost)
            confirmUnsaved("Leave the session", () => Collab.Leave());
        else
            Collab.Leave();
    }

    // With unsaved changes, ask before throwing them away
    private void confirmUnsaved(string action, Action then)
    {
        if (!Dirty)
        {
            then();
            return;
        }

        void saveThenExit()
        {
            if (save())
                then();
        }

        Confirm(
            "Unsaved changes",
            "Your changes aren't saved. Exit anyway?",
            ("Save & exit", POPUP_ACCENT, saveThenExit),
            ("Exit without saving", POPUP_RED, then),
            ("Cancel", POPUP_NEUTRAL, null)
        );
    }

    // Timing

    public void SortTimingPoints() => TimingPoints.Sort((a, b) => a.Ms.CompareTo(b.Ms));

    /// <summary>
    /// The timing point in effect at a time: the last one at or before it, or the first one before the song starts
    /// </summary>
    public TimingPoint TimingAt(double ms)
    {
        TimingPoint current = TimingPoints[0];

        foreach (var point in TimingPoints)
        {
            if (point.Ms > ms + 0.5)
                break;

            current = point;
        }

        return current;
    }

    public double StepAt(double ms) => 60000.0 / TimingAt(ms).Bpm / Snap;

    public double Step => StepAt(Time);

    public double SnapTime(double ms)
    {
        var point = TimingAt(ms);
        double step = 60000.0 / point.Bpm / Snap;

        return point.Ms + Math.Round((ms - point.Ms) / step) * step;
    }

    /// <summary>
    /// The next (or previous) snap line, stopping at timing point boundaries
    /// </summary>
    public double NextSnap(double from, int direction)
    {
        double current = SnapTime(from);

        if (direction > 0)
        {
            double next = current + StepAt(current);
            var boundary = TimingPoints.FirstOrDefault(point => point.Ms > current + 0.5 && point.Ms < next - 0.5);

            return boundary?.Ms ?? next;
        }
        else
        {
            double previous = current - StepAt(current - 0.5);
            var boundary = TimingPoints.LastOrDefault(point => point.Ms < current - 0.5 && point.Ms > previous + 0.5);

            return boundary != null ? SnapTime(Math.Max(boundary.Ms, current - StepAt(current - 0.5))) : SnapTime(previous);
        }
    }

    // Playback

    // Editor time not yet added to the stats, which count whole seconds
    private double editorSeconds;

    public override void _Process(double delta)
    {
        if (!root.Visible)
            return;

        editorSeconds += delta;

        if (editorSeconds >= 1)
        {
            Stats.Instance.EditorPlaytime += (ulong)editorSeconds;
            editorSeconds -= Math.Floor(editorSeconds);
        }

        if (player.Playing)
        {
            // The audio position only updates in uneven steps, so the playhead runs on the frame clock and is gently
            // pulled toward the audio, jumping only when it's clearly off (a seek, a hitch). That keeps scrolling smooth
            double audio = (player.GetPlaybackPosition() + AudioServer.GetTimeSinceLastMix() - AudioServer.GetOutputLatency()) * 1000;
            double predicted = Time + delta * 1000 * playbackRate;
            double drift = audio - predicted;

            Time = Math.Clamp(Math.Abs(drift) > 60 ? audio : predicted + drift * Math.Min(1, delta * 4), 0, Length);

            // Hit sounds as notes pass the playhead, and metronome ticks on the beat
            if (Settings.HitSounds && Notes.Any(note => note.Ms > lastPlayTime && note.Ms <= Time))
                SoundManager.PlayHitSound();

            tickMetronome(lastPlayTime, Time);

            // Never backwards while playing, so a small correction can't replay a hit sound or tick
            lastPlayTime = Math.Max(lastPlayTime, Time);

            if (Time >= Length)
                player.Stop();
        }

        // Autosave a map that's been saved before, every few minutes of unsaved work
        if (Dirty && mapName != null && Settings.Autosave)
        {
            autosaveTimer += delta;

            if (autosaveTimer >= 180)
            {
                autosaveTimer = 0;
                save(true);
            }
        }
        else
        {
            autosaveTimer = 0;
        }

        if (Selected.Count != lastSelectedCount)
        {
            lastSelectedCount = Selected.Count;
            updateLabels();
        }

        timeLabel.Text = $"{FormatTime(Time)} / {FormatTime(Length)}   ·   {TimingAt(Time).Bpm:0.##} BPM   ·   1/{Snap}";
        grid.QueueRedraw();
        timeline.QueueRedraw();
    }

    public void TogglePlay()
    {
        if (player.Stream == null)
        {
            _ = ToastNotification.Notify("This map has no song yet. Pick one in the SONG tab", 1);
            return;
        }

        if (player.Playing)
        {
            player.Stop();
            Time = SnapTime(Time);
            return;
        }

        if (Time >= Length - 10)
            Time = 0;

        lastPlayTime = Time;
        player.PitchScale = (float)playbackRate;
        player.Play((float)(Time / 1000));
    }

    public void Seek(double ms)
    {
        Time = Math.Clamp(ms, 0, Length);
        lastPlayTime = Time;

        if (player.Playing)
            player.Seek((float)(Time / 1000));
    }

    public void StepBy(int steps)
    {
        double at = player.Playing ? Time : SnapTime(Time);

        for (int i = 0; i < Math.Abs(steps); i++)
            at = NextSnap(at, Math.Sign(steps));

        Seek(at);
    }

    // Editing

    private List<EditorNote> snapshot() => Notes.Select(note => note.Clone()).ToList();

    private void resetHistory()
    {
        undo.Clear();
        redo.Clear();
    }

    /// <summary>
    /// Call before changing the notes, so it can be undone
    /// </summary>
    public void Commit()
    {
        undo.Add(snapshot());
        redo.Clear();

        if (undo.Count > 300)
            undo.RemoveAt(0);

        Dirty = true;
    }

    private void restore(List<List<EditorNote>> from, List<List<EditorNote>> to)
    {
        if (from.Count == 0)
            return;

        to.Add(snapshot());
        Notes.Clear();
        Notes.AddRange(from[^1]);
        from.RemoveAt(from.Count - 1);
        Selected.Clear();
        Dirty = true;
        updateLabels();
        Collab?.LocalNotesChanged();
    }

    public void SortAndRefresh()
    {
        sortNotes();
        updateLabels();
        Collab?.LocalNotesChanged();
    }

    private void sortNotes() =>
        Notes.Sort(
            (a, b) =>
                a.Ms != b.Ms ? a.Ms.CompareTo(b.Ms)
                : a.Y != b.Y ? b.Y.CompareTo(a.Y)
                : a.X.CompareTo(b.X)
        );

    /// <summary>
    /// Where a new note goes in time: the snapped playhead, or the exact time while the song is playing
    /// </summary>
    public int PlacementTime() => (int)Math.Round(player.Playing ? Time : SnapTime(Time));

    public EditorNote NoteAt(int ms, float x, float y) =>
        Notes.Find(note => Math.Abs(note.Ms - ms) <= 1 && Math.Abs(note.X - x) < 0.01f && Math.Abs(note.Y - y) < 0.01f);

    /// <summary>
    /// Place a note at the playhead, or remove the one already there
    /// </summary>
    public void ToggleNote(float x, float y)
    {
        int ms = PlacementTime();
        var existing = NoteAt(ms, x, y);

        Commit();

        if (existing != null)
        {
            Notes.Remove(existing);
            Selected.Remove(existing);
        }
        else
        {
            Notes.Add(new EditorNote(ms, x, y));
        }

        SortAndRefresh();
        advanceAfterPlacing();
    }

    public void PlaceNote(float x, float y)
    {
        int ms = PlacementTime();

        if (NoteAt(ms, x, y) != null)
            return;

        Commit();
        Notes.Add(new EditorNote(ms, x, y));
        SortAndRefresh();
        advanceAfterPlacing();
    }

    // Auto-advance: move to the next snap line after placing, for mapping note by note
    private void advanceAfterPlacing()
    {
        if (Settings.AutoAdvance && !player.Playing)
            StepBy(1);
    }

    public void RemoveNote(EditorNote note)
    {
        Commit();
        Notes.Remove(note);
        Selected.Remove(note);
        SortAndRefresh();
    }

    private void deleteSelected()
    {
        if (Selected.Count == 0)
            return;

        Commit();
        Notes.RemoveAll(Selected.Contains);
        Selected.Clear();
        SortAndRefresh();
    }

    // Input

    public override void _Input(InputEvent @event)
    {
        if (!root.Visible || @event is not InputEventKey { Pressed: true } key)
            return;

        var focus = GetViewport().GuiGetFocusOwner();

        // A field left focused underneath (like the map list's search box) shouldn't swallow the editor's keys
        if (focus != null && !root.IsAncestorOf(focus))
        {
            focus.ReleaseFocus();
            focus = null;
        }

        // Typing in one of the editor's fields: only Escape and Enter leave it
        if (focus is LineEdit or TextEdit)
        {
            if (key.Keycode is Key.Escape or Key.Enter or Key.KpEnter)
            {
                focus.ReleaseFocus();
                GetViewport().SetInputAsHandled();
            }

            return;
        }

        if (ConfirmOpen)
        {
            if (key.Keycode == Key.Escape)
                closeConfirm();

            GetViewport().SetInputAsHandled();
            return;
        }

        if (handleKey(key))
            GetViewport().SetInputAsHandled();
    }

    private bool handleKey(InputEventKey key)
    {
        int digit = key.Keycode is >= Key.Key0 and <= Key.Key9 ? (int)(key.Keycode - Key.Key0) : -1;

        if (key.CtrlPressed && key.ShiftPressed)
        {
            switch (key.Keycode)
            {
                case Key.Z:
                    restore(redo, undo);
                    return true;
                case Key.V:
                    PasteReversed();
                    return true;
                case Key.B:
                    DrawBezier();
                    return true;
            }

            return false;
        }

        if (key.CtrlPressed)
        {
            switch (key.Keycode)
            {
                case Key.Y:
                    restore(redo, undo);
                    return true;
                case Key.Z:
                    restore(undo, redo);
                    return true;
                case Key.S:
                    save();
                    return true;
                case Key.A:
                    Selected.Clear();
                    Selected.UnionWith(Notes);
                    return true;
                case Key.C:
                    CopySelected();
                    return true;
                case Key.X:
                    CopySelected();
                    deleteSelected();
                    return true;
                case Key.V:
                    Paste(false);
                    return true;
                case Key.H:
                    FlipSelected(true);
                    return true;
                case Key.J:
                    FlipSelected(false);
                    return true;
                case Key.B:
                    AddBookmark();
                    return true;
            }

            // Ctrl + number stores the selection as a pattern
            if (digit >= 0)
            {
                StorePattern(digit);
                return true;
            }

            return false;
        }

        if (key.Echo && key.Keycode is not (Key.Left or Key.Right or Key.Up or Key.Down))
            return false;

        if (CELL_KEYS.TryGetValue(key.PhysicalKeycode, out var cell))
        {
            if (Settings.KeysMoveSelection && Selected.Count > 0)
                MoveSelectionTo(cell);
            else
                ToggleNote(cell.X, cell.Y);

            return true;
        }

        // A number places the pattern stored on it
        if (digit >= 0)
        {
            PlacePattern(digit);
            return true;
        }

        switch (key.Keycode)
        {
            case Key.Space:
                TogglePlay();
                return true;
            case Key.Left:
                StepBy(key.ShiftPressed ? -Snap * 4 : -1);
                return true;
            case Key.Right:
                StepBy(key.ShiftPressed ? Snap * 4 : 1);
                return true;
            case Key.Up:
                changeSnap(1);
                return true;
            case Key.Down:
                changeSnap(-1);
                return true;
            case Key.Home:
                Seek(0);
                return true;
            case Key.End:
                Seek(Notes.Count > 0 ? Notes[^1].Ms : Length);
                return true;
            case Key.T:
                TapBpm();
                return true;
            case Key.R:
                RotateSelected(key.ShiftPressed ? -90 : 90);
                return true;
            case Key.Delete or Key.Backspace:
                deleteSelected();
                return true;
            case Key.Escape:
                if (Selected.Count > 0)
                    Selected.Clear();
                else
                    tryClose();
                return true;
        }

        return false;
    }

    private void changeSnap(int direction)
    {
        int index = Math.Clamp(Array.IndexOf(SNAPS, Snap) + direction, 0, SNAPS.Length - 1);
        Snap = SNAPS[index];
        snapOption.Selected = index;
    }

    // Saving and playtesting

    private bool save(bool autosave = false)
    {
        if (audioBuffer == null)
        {
            if (!autosave)
                _ = ToastNotification.Notify("Pick a song for the map first (SONG tab)", 1);

            return false;
        }

        if (string.IsNullOrWhiteSpace(titleInput.Text))
        {
            if (!autosave)
                _ = ToastNotification.Notify("Give the map a title first", 1);

            return false;
        }

        if (Notes.Count == 0)
        {
            if (!autosave)
                _ = ToastNotification.Notify("Place at least one note first", 1);

            return false;
        }

        try
        {
            sortNotes();

            string[] mappers = mappersInput.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            mapName ??= uniqueName(mappers, artistInput.Text.Trim(), titleInput.Text.Trim());

            // WIP maps are saved in the WIP folder. If the status changed, the map's folder moves over first so its
            // cover, timing data and history come along
            string folder = Path.Combine(wip ? MapUtil.WipFolder : MapUtil.MapsFolder, mapName).Replace('\\', '/');
            string otherFolder = Path.Combine(wip ? MapUtil.MapsFolder : MapUtil.WipFolder, mapName);

            if (Directory.Exists(otherFolder) && !Directory.Exists(folder))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(folder));
                Directory.Move(otherFolder, folder);
            }

            backupBeforeOverwrite(folder);

            int difficulty = Math.Max(0, difficultyOption.Selected);
            string difficultyName = string.IsNullOrWhiteSpace(difficultyNameInput.Text) ? null : difficultyNameInput.Text.Trim();
            var notes = Notes.Select((note, index) => new Note(index, note.Ms, note.X, note.Y)).ToArray();
            int length = (int)Math.Max(player.Stream?.GetLength() * 1000 ?? 0, Notes[^1].Ms);

            var map = new Map(
                folder,
                notes,
                null,
                artistInput.Text.Trim(),
                titleInput.Text.Trim(),
                0,
                mappers.Length > 0 ? mappers : null,
                difficulty,
                difficultyName,
                length,
                audioBuffer,
                coverBuffer,
                videoBuffer
            )
            {
                Wip = wip,
            };

            // Saving again replaces the old entry in the map list, keeping its favorite and play history
            var previous = DatabaseService.Connection.Table<Map>().Where(listed => listed.Name == mapName).ToList();

            if (previous.Count > 0)
            {
                map.Favorite = previous[0].Favorite;
                map.PlayCount = previous[0].PlayCount;
                map.LastPlayed = previous[0].LastPlayed;
                map.Collection = previous[0].Collection;
            }

            foreach (var old in previous)
                MapCache.RemoveMap(old);

            MapParser.Encode(map);
            saveProject(folder);

            // The song may have changed format (say mp3 to ogg): remove the old file
            foreach (string old in Directory.GetFiles(folder, "audio.*"))
            {
                if (Path.GetFileName(old) != $"audio.{map.AudioExt}")
                    File.Delete(old);
            }

            MapParser.Instance.EmitSignal(MapParser.SignalName.MapsImportFinished, new Map[] { map });

            Settings.LastMap = mapName;
            Settings.Save();

            Dirty = false;
            updateLabels();
            _ = ToastNotification.Notify(autosave ? "Autosaved" : $"Saved {map.PrettyTitle}");

            return true;
        }
        catch (Exception exception)
        {
            _ = ToastNotification.Notify("Couldn't save the map", 2);
            Logger.Error(exception);
            return false;
        }
    }

    /// <summary>
    /// Keep the last few saved versions of a map, so an overwrite can be undone from the editor's history folder
    /// </summary>
    private static void backupBeforeOverwrite(string folder)
    {
        try
        {
            if (!File.Exists(Path.Combine(folder, "objects.phxmo")))
                return;

            string history = Path.Combine(editorFolder, "history", Path.GetFileName(folder));
            string backup = Path.Combine(history, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(backup);

            foreach (string file in new[] { "metadata.json", "objects.phxmo", "editor.json" })
            {
                if (File.Exists(Path.Combine(folder, file)))
                    File.Copy(Path.Combine(folder, file), Path.Combine(backup, file), true);
            }

            foreach (string old in Directory.GetDirectories(history).OrderByDescending(path => path).Skip(5))
                Directory.Delete(old, true);
        }
        catch (Exception exception)
        {
            Logger.Error($"Editor: couldn't back up the map before saving: {exception.Message}");
        }
    }

    private static string uniqueName(string[] mappers, string artist, string title)
    {
        string raw = $"{(mappers.Length > 0 ? mappers[0] + "_" : "")}{artist}{(artist != "" ? " - " : "")}{title}".ToLowerInvariant();
        string name = Regex.Replace(raw.Replace(" - ", "_-_"), "[^a-z0-9_-]+", "_").Trim('_');

        if (name == "")
            name = "map";

        string unique = name;

        for (int i = 2; Directory.Exists(Path.Combine(MapUtil.MapsFolder, unique)) || Directory.Exists(Path.Combine(MapUtil.WipFolder, unique)); i++)
            unique = $"{name}_{i}";

        return unique;
    }

    private void playtest()
    {
        if ((Dirty || mapName == null) && !save())
            return;

        var map =
            MapManager.Maps.FirstOrDefault(listed => listed.Name == mapName) ?? MapCache.FetchAll().FirstOrDefault(listed => listed.Name == mapName);

        if (map == null)
        {
            _ = ToastNotification.Notify("Couldn't find the saved map to playtest", 2);
            return;
        }

        player.Stop();
        root.Visible = false;
        Playtesting = true;
        returnAfterPlaytest = true;

        // A little lead-in before the playhead, and no failing so the whole section can be tried
        double startFrom = Math.Max(0, Time - 1500);
        Game.Play(map, playbackRate, startFrom, new CameraLock(), [new NoFailModifier()]);
    }

    // Collaborative sessions

    public byte[] SessionAudio() => audioBuffer;

    /// <summary>
    /// What a joining player needs besides the notes, timing and song: the map's name, cover and status
    /// </summary>
    public string SessionMeta() =>
        Json.Stringify(
            new Godot.Collections.Dictionary
            {
                ["name"] = mapName ?? "",
                ["wip"] = wip,
                ["cover"] = coverBuffer is { Length: > 0 and < 2_000_000 } ? Convert.ToBase64String(coverBuffer) : "",
            }
        );

    /// <summary>
    /// Everything that syncs as a whole: song details, timing points and bookmarks
    /// </summary>
    public string SessionState() =>
        JsonSerializer.Serialize(
            new
            {
                artist = artistInput.Text,
                title = titleInput.Text,
                mappers = mappersInput.Text,
                difficulty = difficultyOption.Selected,
                difficultyName = difficultyNameInput.Text,
                timing = TimingPoints.Select(point => new { ms = point.Ms, bpm = point.Bpm }),
                bookmarks = Bookmarks.Select(mark => new
                {
                    name = mark.Name,
                    start = mark.Start,
                    end = mark.End,
                }),
            }
        );

    public void ApplySessionState(string state)
    {
        try
        {
            using var json = JsonDocument.Parse(state);
            var root = json.RootElement;

            setText(artistInput, root.GetProperty("artist").GetString());
            setText(titleInput, root.GetProperty("title").GetString());
            setText(mappersInput, root.GetProperty("mappers").GetString());
            setText(difficultyNameInput, root.GetProperty("difficultyName").GetString());
            difficultyOption.Selected = Math.Clamp(root.GetProperty("difficulty").GetInt32(), 0, Constants.DIFFICULTIES.Length - 1);

            TimingPoints.Clear();

            foreach (var point in root.GetProperty("timing").EnumerateArray())
                TimingPoints.Add(new TimingPoint(point.GetProperty("ms").GetDouble(), point.GetProperty("bpm").GetDouble()));

            if (TimingPoints.Count == 0)
                TimingPoints.Add(new TimingPoint(0, 120));

            SortTimingPoints();

            Bookmarks.Clear();

            foreach (var mark in root.GetProperty("bookmarks").EnumerateArray())
                Bookmarks.Add(
                    new Bookmark(
                        mark.GetProperty("name").GetString() ?? "",
                        mark.GetProperty("start").GetDouble(),
                        mark.GetProperty("end").GetDouble()
                    )
                );

            Dirty = true;
            refreshTimingPanel();
            refreshBookmarksPanel();
            updateLabels();
        }
        catch (Exception exception)
        {
            Logger.Error($"Editor: couldn't apply session state: {exception.Message}");
        }
    }

    // Updating a field someone else changed, without moving the cursor of someone typing in it
    private static void setText(LineEdit input, string text)
    {
        if (input.Text != text && !input.HasFocus())
            input.Text = text ?? "";
    }

    /// <summary>
    /// Open the map a session host is sharing
    /// </summary>
    public void LoadSession(string meta, string state, List<EditorNote> notes, byte[] audio)
    {
        try
        {
            var data = Json.ParseString(meta).AsGodotDictionary();
            mapName = data["name"].AsString() is { Length: > 0 } name ? name : null;
            wip = data["wip"].AsBool();
            string cover = data["cover"].AsString();
            coverBuffer = cover.Length > 0 ? Convert.FromBase64String(cover) : null;
        }
        catch
        {
            mapName = null;
            coverBuffer = null;
        }

        audioBuffer = audio;
        videoBuffer = null;

        Notes.Clear();
        Notes.AddRange(notes);
        sortNotes();

        ApplySessionState(state);
        setupAudio();
        resetHistory();
        Dirty = true;
        show();
    }

    /// <summary>
    /// Take the session host's notes wholesale (catching up after drifting out of step)
    /// </summary>
    public void ReplaceNotes(List<EditorNote> notes)
    {
        Notes.Clear();
        Notes.AddRange(notes);
        Selected.Clear();
        sortNotes();
        Dirty = true;
        updateLabels();
    }

    /// <summary>
    /// Someone else in the session added or removed notes
    /// </summary>
    public void ApplyRemoteEdit(List<EditorNote> added, List<EditorNote> removed)
    {
        foreach (var note in removed)
        {
            var match = Notes.Find(existing =>
                existing.Ms == note.Ms && Math.Abs(existing.X - note.X) < 0.001f && Math.Abs(existing.Y - note.Y) < 0.001f
            );

            if (match != null)
            {
                Notes.Remove(match);
                Selected.Remove(match);
            }
        }

        Notes.AddRange(added);
        sortNotes();
        Dirty = true;
        updateLabels();
    }

    public static string FormatTime(double ms)
    {
        var span = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return $"{(int)span.TotalMinutes}:{span.Seconds:00}.{span.Milliseconds:000}";
    }
}
