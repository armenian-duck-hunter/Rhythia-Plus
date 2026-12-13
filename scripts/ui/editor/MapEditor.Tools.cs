using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

/// <summary>
/// Editor preferences, kept across sessions in the user folder (not per map)
/// </summary>
public sealed class EditorSettings
{
    public string LastMap { get; set; } = "";
    public bool HitSounds { get; set; } = true;
    public bool Metronome { get; set; } = false;
    public bool AutoAdvance { get; set; } = false;
    public bool KeysMoveSelection { get; set; } = false;
    public bool JumpOnPaste { get; set; } = false;
    public bool Autosave { get; set; } = true;
    public bool AutoplayCursor { get; set; } = true;
    public bool ShowWaveform { get; set; } = true;

    /// <summary>
    /// Upcoming notes on the grid appear static instead of growing and fading in
    /// </summary>
    public bool StaticApproach { get; set; } = false;
    public bool QuantumByDefault { get; set; } = false;

    /// <summary>
    /// Off-grid placement snaps each cell into this many steps
    /// </summary>
    public int QuantumDivisions { get; set; } = 4;

    /// <summary>
    /// Shifts the quantum snap lines, as a fraction of one snap step (0 to 1), like SSQE's X/Y offset sliders
    /// </summary>
    public float QuantumOffsetX { get; set; } = 0;
    public float QuantumOffsetY { get; set; } = 0;

    /// <summary>
    /// Draw the quantum snap lines on the grid while placing off the grid
    /// </summary>
    public bool ShowQuantumGrid { get; set; } = true;

    /// <summary>
    /// How much of the grid area the 3x3 board takes up (SSQE's grid zoom). Below 1 leaves room around it for
    /// placing quantum notes past the edges
    /// </summary>
    public float GridScale { get; set; } = 0.85f;

    /// <summary>
    /// How far ahead upcoming notes fade in on the grid, in milliseconds
    /// </summary>
    public int LookAhead { get; set; } = 700;

    public Dictionary<string, List<PatternNote>> Patterns { get; set; } = [];

    public sealed class PatternNote
    {
        public int Ms { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
    }

    private static string path => Path.Combine(Constants.USER_FOLDER, "editor", "settings.json");

    public static EditorSettings Load()
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<EditorSettings>(File.ReadAllText(path)) ?? new EditorSettings();
        }
        catch (Exception exception)
        {
            Logger.Error($"Editor: couldn't read settings: {exception.Message}");
        }

        return new EditorSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonSerializer.Serialize(this));
        }
        catch (Exception exception)
        {
            Logger.Error($"Editor: couldn't save settings: {exception.Message}");
        }
    }
}

public partial class MapEditor
{
    public EditorSettings Settings;

    private FileDialog audioDialog;
    private FileDialog coverDialog;
    private FileDialog osuDialog;

    private AudioStreamPlayer metronomePlayer;
    private AudioStreamWav metronomeHigh;
    private AudioStreamWav metronomeLow;

    private readonly List<ulong> taps = [];
    private bool attachingAudio;

    /// <summary>
    /// Pick a song for the open map: for maps that came without one (old .txt maps), or to swap it
    /// </summary>
    public void ChooseSong()
    {
        attachingAudio = true;
        audioDialog.Show();
    }

    private void attachAudio(string path)
    {
        attachingAudio = false;

        ConvertSong(
            path,
            converted =>
            {
                audioBuffer = converted;

                double keep = Time;
                setupAudio();
                Seek(keep);
                Dirty = true;
                _ = ToastNotification.Notify("Song loaded");
            }
        );
    }

    /// <summary>
    /// Read a song and turn it into ogg in the background, whatever format it's in, then hand it over on the main
    /// thread
    /// </summary>
    public static void ConvertSong(string path, Action<byte[]> done)
    {
        byte[] source;

        try
        {
            source = File.ReadAllBytes(path);
        }
        catch (Exception exception)
        {
            _ = ToastNotification.Notify("Couldn't read that song", 2);
            Logger.Error(exception);
            return;
        }

        convert(source, done);
    }

    private static void convert(byte[] source, Action<byte[]> done)
    {
        if (AudioConverter.Detect(source) == AudioConverter.Format.OggVorbis)
        {
            done(source);
            return;
        }

        _ = ToastNotification.Notify("Converting the song to ogg...");

        System.Threading.Tasks.Task.Run(() =>
        {
            byte[] converted = AudioConverter.ToOgg(source, out string error);

            Callable
                .From(() =>
                {
                    if (converted == null)
                    {
                        _ = ToastNotification.Notify(error ?? "Couldn't convert the song", 2);
                        return;
                    }

                    done(converted);
                })
                .CallDeferred();
        });
    }

    private List<EditorNote> clipboard = [];

    private void setupTools()
    {
        audioDialog = fileDialog("Pick the song for your map", "*.mp3, *.ogg, *.wav, *.flac, *.m4a, *.aac, *.opus, *.wma ; Audio");
        audioDialog.FileSelected += path =>
        {
            if (attachingAudio)
                attachAudio(path);
            else
                startNew(path);
        };
        audioDialog.Canceled += () =>
        {
            attachingAudio = false;
            hostAfterNewMap = null;
        };

        coverDialog = fileDialog("Pick a cover image", "*.png, *.jpg, *.jpeg, *.webp ; Images");
        coverDialog.FileSelected += setCover;

        osuDialog = fileDialog("Pick an osu! beatmap to take its timing from", "*.osu ; osu! beatmaps");
        osuDialog.FileSelected += importOsuTiming;

        metronomeHigh = beep(1500);
        metronomeLow = beep(1000);
        metronomePlayer = new AudioStreamPlayer { MaxPolyphony = 4 };
        AddChild(metronomePlayer);
    }

    private FileDialog fileDialog(string title, string filter)
    {
        var dialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = [filter],
            Title = title,
            UseNativeDialog = true,
        };
        AddChild(dialog);

        return dialog;
    }

    // A short click for the metronome, made here instead of shipping a sound file
    private static AudioStreamWav beep(float frequency)
    {
        const int rate = 44100;
        int samples = rate * 40 / 1000;
        byte[] data = new byte[samples * 2];

        for (int i = 0; i < samples; i++)
        {
            float t = (float)i / rate;
            float envelope = Mathf.Exp(-t * 90);
            short sample = (short)(Mathf.Sin(t * frequency * Mathf.Tau) * envelope * 0.5f * short.MaxValue);
            data[i * 2] = (byte)(sample & 0xff);
            data[i * 2 + 1] = (byte)((sample >> 8) & 0xff);
        }

        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = rate,
            Stereo = false,
            Data = data,
        };
    }

    // Metronome

    private void tickMetronome(double from, double to)
    {
        if (!Settings.Metronome || to <= from)
            return;

        // Each beat crossed since last frame, louder on the first beat of a bar
        var point = TimingAt(to);
        double beat = 60000.0 / point.Bpm;
        double index = Math.Floor((to - point.Ms) / beat);
        double beatTime = point.Ms + index * beat;

        if (beatTime > from && beatTime <= to && beatTime >= point.Ms)
        {
            metronomePlayer.Stream = ((long)index % 4 == 0) ? metronomeHigh : metronomeLow;
            metronomePlayer.VolumeDb = player.VolumeDb - 4;
            metronomePlayer.Play();
        }
    }

    // Timing points

    public void AddTimingPoint()
    {
        double at = Math.Round(Time);

        if (TimingPoints.Any(point => Math.Abs(point.Ms - at) < 1))
        {
            _ = ToastNotification.Notify("There's already a timing point here", 1);
            return;
        }

        TimingPoints.Add(new TimingPoint(at, TimingAt(at).Bpm));
        SortTimingPoints();
        Dirty = true;
        refreshTimingPanel();
    }

    public void RemoveTimingPoint(TimingPoint point)
    {
        if (TimingPoints.Count <= 1)
        {
            _ = ToastNotification.Notify("A map needs at least one timing point", 1);
            return;
        }

        TimingPoints.Remove(point);
        Dirty = true;
        refreshTimingPanel();
    }

    /// <summary>
    /// Tap along to the beat (T) to measure the BPM
    /// </summary>
    public void TapBpm()
    {
        ulong now = Godot.Time.GetTicksUsec();

        // A pause of over two seconds starts a new measurement
        if (taps.Count > 0 && now - taps[^1] > 2_000_000)
            taps.Clear();

        taps.Add(now);

        if (taps.Count > 16)
            taps.RemoveAt(0);

        tapLabel.Text = TappedBpm is double bpm ? $"Tapped: {bpm:0.00} BPM ({taps.Count} taps)" : "Keep tapping...";
    }

    public double? TappedBpm => taps.Count >= 4 ? 60_000_000.0 * (taps.Count - 1) / (taps[^1] - taps[0]) : null;

    private void useTappedBpm()
    {
        if (TappedBpm is not double bpm)
        {
            _ = ToastNotification.Notify("Tap at least four beats with T first", 1);
            return;
        }

        TimingAt(Time).Bpm = Math.Round(bpm, 2);
        Dirty = true;
        refreshTimingPanel();
    }

    /// <summary>
    /// Take the timing (BPM changes and offsets) from an osu! beatmap of the same song
    /// </summary>
    private void importOsuTiming(string path)
    {
        try
        {
            var imported = new List<TimingPoint>();
            bool inTiming = false;

            foreach (string raw in File.ReadLines(path))
            {
                string line = raw.Trim();

                if (line.StartsWith('['))
                {
                    inTiming = line == "[TimingPoints]";
                    continue;
                }

                if (!inTiming || line == "")
                    continue;

                // time,beatLength,meter,sampleSet,sampleIndex,volume,uninherited,effects
                string[] parts = line.Split(',');

                if (parts.Length < 2)
                    continue;

                double ms = double.Parse(parts[0], CultureInfo.InvariantCulture);
                double beatLength = double.Parse(parts[1], CultureInfo.InvariantCulture);
                bool uninherited = parts.Length < 7 || parts[6].Trim() == "1";

                if (uninherited && beatLength > 0)
                    imported.Add(new TimingPoint(ms, Math.Round(60000 / beatLength, 3)));
            }

            if (imported.Count == 0)
            {
                _ = ToastNotification.Notify("That beatmap has no timing points", 1);
                return;
            }

            TimingPoints.Clear();
            TimingPoints.AddRange(imported);
            SortTimingPoints();
            Dirty = true;
            refreshTimingPanel();
            _ = ToastNotification.Notify($"Imported {imported.Count} timing point{(imported.Count == 1 ? "" : "s")}");
        }
        catch (Exception exception)
        {
            _ = ToastNotification.Notify("Couldn't read that beatmap", 2);
            Logger.Error(exception);
        }
    }

    // Placement helpers

    /// <summary>
    /// Off-grid ("quantum") placement snaps to a fraction of a cell
    /// </summary>
    public Vector2 QuantumSnap(Vector2 at) => new(quantumAxis(at.X, Settings.QuantumOffsetX), quantumAxis(at.Y, Settings.QuantumOffsetY));

    public float QuantumStep => 1f / Math.Max(1, Settings.QuantumDivisions);

    /// <summary>
    /// How far from the middle off-grid notes can go: a cell past the board's edge
    /// </summary>
    public const float QUANTUM_LIMIT = 2.5f;

    /// <summary>
    /// Snap points are centered on the middle of the grid, so the nine cell centers are always among them, shifted
    /// by the offset. Positions past the board edge are allowed, up to a cell beyond it
    /// </summary>
    private float quantumAxis(float value, float offset)
    {
        float step = QuantumStep;
        float start = offset * step;
        float snapped = start + Mathf.Round((value - start) / step) * step;

        return (float)Math.Round(Mathf.Clamp(snapped, -QUANTUM_LIMIT, QUANTUM_LIMIT), 4);
    }

    /// <summary>
    /// The quantum grid lines along one axis: halfway between snap points, so every snap point sits in the middle of
    /// a square (including the very middle of the grid)
    /// </summary>
    public IEnumerable<float> QuantumLines(float from, float to, bool vertical)
    {
        float step = QuantumStep;
        float start = (vertical ? Settings.QuantumOffsetX : Settings.QuantumOffsetY) * step + step / 2;

        for (float line = start + Mathf.Ceil((from - start) / step) * step; line <= to; line += step)
            yield return line;
    }

    public void ChangeSnap(int direction) => changeSnap(direction);

    public static Vector2 CellSnap(Vector2 at) => new(Mathf.Clamp(Mathf.Round(at.X), -1, 1), Mathf.Clamp(Mathf.Round(at.Y), -1, 1));

    // Patterns

    private List<EditorNote> selectionInOrder() => Notes.Where(Selected.Contains).ToList();

    public void CopySelected()
    {
        if (Selected.Count == 0)
            return;

        int first = Selected.Min(note => note.Ms);
        clipboard = selectionInOrder().Select(note => new EditorNote(note.Ms - first, note.X, note.Y)).ToList();
        _ = ToastNotification.Notify($"Copied {clipboard.Count} note{(clipboard.Count == 1 ? "" : "s")}");
    }

    public void Paste(bool reversed) => pasteNotes(clipboard, reversed);

    /// <summary>
    /// Paste with the note positions in reverse order, keeping the timing
    /// </summary>
    public void PasteReversed() => Paste(true);

    private void pasteNotes(List<EditorNote> source, bool reversed)
    {
        if (source.Count == 0)
            return;

        Commit();
        int at = PlacementTime();
        Selected.Clear();

        for (int i = 0; i < source.Count; i++)
        {
            var position = reversed ? source[source.Count - 1 - i] : source[i];
            var pasted = new EditorNote(at + source[i].Ms, position.X, position.Y);
            Notes.Add(pasted);
            Selected.Add(pasted);
        }

        SortAndRefresh();

        if (Settings.JumpOnPaste)
            Seek(at + source[^1].Ms);
    }

    public void FlipSelected(bool horizontal)
    {
        if (Selected.Count == 0)
            return;

        Commit();

        foreach (var note in Selected)
        {
            if (horizontal)
                note.X = -note.X;
            else
                note.Y = -note.Y;
        }

        SortAndRefresh();
    }

    /// <summary>
    /// Rotate the selection around the middle of the grid, clockwise for positive degrees
    /// </summary>
    public void RotateSelected(double degrees)
    {
        if (Selected.Count == 0)
            return;

        Commit();
        double radians = -degrees * Math.PI / 180;
        double cos = Math.Cos(radians);
        double sin = Math.Sin(radians);

        foreach (var note in Selected)
        {
            double x = note.X * cos - note.Y * sin;
            double y = note.X * sin + note.Y * cos;
            note.X = tidy(x);
            note.Y = tidy(y);
        }

        SortAndRefresh();
    }

    /// <summary>
    /// Scale the selection toward or away from the middle of the grid
    /// </summary>
    public void ScaleSelected(double percent)
    {
        if (Selected.Count == 0 || percent <= 0)
            return;

        Commit();

        foreach (var note in Selected)
        {
            note.X = tidy(note.X * percent / 100);
            note.Y = tidy(note.Y * percent / 100);
        }

        SortAndRefresh();
    }

    // Rounds away float noise so grid positions stay exact (rotating by 90 gives 1, not 0.99999994)
    private static float tidy(double value) => (float)Math.Round(value, 4);

    /// <summary>
    /// The grid keys move the selected notes to that cell instead of adding a note (an option)
    /// </summary>
    public void MoveSelectionTo(Vector2 cell)
    {
        Commit();

        foreach (var note in Selected)
        {
            note.X = cell.X;
            note.Y = cell.Y;
        }

        SortAndRefresh();
    }

    public void StorePattern(int slot)
    {
        if (Selected.Count == 0)
        {
            _ = ToastNotification.Notify("Select some notes to store as a pattern", 1);
            return;
        }

        int first = Selected.Min(note => note.Ms);
        Settings.Patterns[slot.ToString(CultureInfo.InvariantCulture)] = selectionInOrder()
            .Select(note => new EditorSettings.PatternNote
            {
                Ms = note.Ms - first,
                X = note.X,
                Y = note.Y,
            })
            .ToList();
        Settings.Save();
        refreshPatternsPanel();
        _ = ToastNotification.Notify($"Stored pattern {slot} ({Selected.Count} notes)");
    }

    public void PlacePattern(int slot)
    {
        if (!Settings.Patterns.TryGetValue(slot.ToString(CultureInfo.InvariantCulture), out var pattern) || pattern.Count == 0)
        {
            _ = ToastNotification.Notify($"Nothing stored on {slot} yet (select notes, then Ctrl + {slot})", 1);
            return;
        }

        pasteNotes(pattern.Select(note => new EditorNote(note.Ms, note.X, note.Y)).ToList(), false);
    }

    /// <summary>
    /// Turn the selected notes into a smooth curve: the first and last stay put, the ones between become the curve's
    /// control points, and new notes are placed along it on every beat snap line
    /// </summary>
    public void DrawBezier()
    {
        var controls = selectionInOrder();

        if (controls.Count < 2)
        {
            _ = ToastNotification.Notify("Select at least two notes to draw a curve through", 1);
            return;
        }

        int start = controls[0].Ms;
        int end = controls[^1].Ms;

        if (end - start < 1)
        {
            _ = ToastNotification.Notify("The selected notes need to be at different times", 1);
            return;
        }

        Commit();

        var points = controls.Select(note => new Vector2(note.X, note.Y)).ToArray();

        foreach (var control in controls.Skip(1).Take(controls.Count - 2))
            Notes.Remove(control);

        Selected.Clear();
        Selected.Add(controls[0]);
        Selected.Add(controls[^1]);

        for (double ms = NextSnap(start, 1); ms < end - 1; ms = NextSnap(ms, 1))
        {
            var position = bezier(points, (float)((ms - start) / (end - start)));
            var note = new EditorNote((int)Math.Round(ms), tidy(position.X), tidy(position.Y));
            Notes.Add(note);
            Selected.Add(note);
        }

        SortAndRefresh();
    }

    // De Casteljau's algorithm
    private static Vector2 bezier(Vector2[] points, float t)
    {
        var work = (Vector2[])points.Clone();

        for (int level = work.Length - 1; level > 0; level--)
        {
            for (int i = 0; i < level; i++)
                work[i] = work[i].Lerp(work[i + 1], t);
        }

        return work[0];
    }

    // Bookmarks

    /// <summary>
    /// Bookmark the selection's time range, or the playhead if nothing is selected
    /// </summary>
    public void AddBookmark()
    {
        double start = Selected.Count > 0 ? Selected.Min(note => note.Ms) : Math.Round(Time);
        double end = Selected.Count > 0 ? Selected.Max(note => note.Ms) : start;

        Bookmarks.Add(new Bookmark($"Bookmark {Bookmarks.Count + 1}", start, end));
        Bookmarks.Sort((a, b) => a.Start.CompareTo(b.Start));
        Dirty = true;
        refreshBookmarksPanel();
    }

    public void RemoveBookmark(Bookmark bookmark)
    {
        Bookmarks.Remove(bookmark);
        Dirty = true;
        refreshBookmarksPanel();
    }

    /// <summary>
    /// Select every note between two times, for range tools
    /// </summary>
    public void SelectRange(double from, double to, bool add)
    {
        if (!add)
            Selected.Clear();

        foreach (var note in Notes.Where(note => note.Ms >= Math.Min(from, to) && note.Ms <= Math.Max(from, to)))
            Selected.Add(note);
    }
}
