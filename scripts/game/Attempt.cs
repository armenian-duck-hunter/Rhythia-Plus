using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public partial class Attempt : RefCounted
{
    public ulong TimeStarted;
    public double DeathTime = -1;
    public string ID;
    public Map Map;
    public CameraMode CameraMode { get; set; } = new CameraLock();
    public List<Modifier> Modifiers { get; set; } = [];
    public Dictionary<Type, List<ITimelineObject>> Objects { get; set; } = [];
    public SettingsProfile Settings;
    public bool UseFadeOut = true;
    public bool IsReplay = false;
    public bool Stopped = false;
    public bool Paused = false;
    public bool Alive = true;
    public bool CanSkip = false;
    public bool Qualifies = true;

    /// <summary>
    /// Part of a multiplayer match: failing doesn't end the map, it halves score from then on
    /// </summary>
    public bool Multiplayer = false;

    /// <summary>
    /// Judgments streamed from the player we're watching, applied as truth instead of guessing from
    /// a laggy cursor. Note index -> (sender peer, 1 = hit, 2 = miss)
    /// </summary>
    public Dictionary<int, (long Sender, byte Result)> RemoteJudgments;

    // Performance points
    /// <summary>
    /// Star rating at 1x, see <see cref="StarsAtSpeed"/> for this play's speed
    /// </summary>
    public double Stars;

    public double StarsAtSpeed;
    public double PrecisionSum = 0;

    /// <summary>
    /// How close to the middle of the notes you hit, on average (the precision pp uses), as a percentage
    /// </summary>
    public double AimAccuracy => Hits > 0 ? PrecisionSum / Hits * 100 : 100;

    /// <summary>
    /// Which notes were hit (indexed like Map.Notes). pp only counts the difficulty of these
    /// </summary>
    public bool[] HitNotes = [];
    private int[] noteOrder = [];

    /// <summary>
    /// The map's notes as they play at this play's speed, which is what pp rates
    /// </summary>
    private Note[] notesAtSpeed = [];

    // The whole map's difficulty, pp scales by how much of it has been cleared
    private double fullRaw = 0;
    private double fullMass = 0;

    /// <summary>
    /// Misses weighted by how hard each note is to hit (slider steps count for less), for pp
    /// </summary>
    public double WeightedMisses = 0;
    public float[] MissWeights = [];

    /// <summary>
    /// pp for the notes judged so far: the difficulty of what was hit, then precision and misses. Grows through the
    /// play (the live counter) and is the final pp once every note is judged. See <see cref="UpdatePerformance"/>
    /// </summary>
    public double PP { get; private set; } = 0;

    public double LivePP => PP;

    public void UpdatePerformance()
    {
        uint judged = Hits + Misses;

        if (judged == 0 || Hits == 0)
        {
            PP = 0;
            return;
        }

        PP =
            PerformanceCalculator.CalculateCleared(
                notesAtSpeed,
                HitNotes,
                fullRaw,
                fullMass,
                (int)judged,
                Hits,
                WeightedMisses,
                PrecisionSum,
                noteOrder
            ) * PerformanceCalculator.ModifierMultiplier(Modifiers);
    }

    /// <summary>
    /// Whether this play would award pp if it ended now (passing it still matters)
    /// </summary>
    public bool Ranked => !IsReplay && PerformanceCalculator.IsRanked(Alive, Qualifies, StartFrom, Modifiers);

    public string[] Players = [];

    public double Progress { get; set; }
    public double Speed;
    public double StartFrom;
    public double Length;

    public double Accuracy = 100;
    public double Health = 100;
    public double HealthStep = 15;
    public bool HasHealthModifier = false;

    public uint Hits = 0;
    public uint Misses = 0;
    public uint Sum = 0;
    public uint Score = 0;
    public uint Combo = 0;
    public uint MaxCombo = 0;

    /// <summary>
    /// Map time of every missed note, for the results graph
    /// </summary>
    public List<double> MissTimes = [];

    /// <summary>
    /// The pp this play was recorded with (null if it gave none), and how much it raised your total
    /// </summary>
    public double? RecordedPP;
    public double PPGain;

    /// <summary>
    /// Built from a saved score to show its results, not played
    /// </summary>
    public bool FromScore;
    public uint ComboMultiplier = 1;
    public uint ComboMultiplierProgress = 0;
    public uint ComboMultiplierIncrement = 0;
    public double ModsMultiplier = 1;
    public float[] HitsInfo = [];
    public Color LastHitColour = new();

    public Vector3 CameraPosition { get; set; } = new(0, 0, 3.75f);
    public Vector3 CameraRotation { get; set; } = Vector3.Zero;
    public Vector3 CameraBasisZ { get; set; } = new();

    public Vector2 CursorPosition = Vector2.Zero;
    public Vector2 RawCursorPosition = Vector2.Zero;
    public double DistanceMM = 0;

    public ulong FirstNote = 0;
    public string ReplayPath;
    public Replay[] Replays;
    public List<float[]> ReplayFrames = [];
    public List<float> ReplaySkips = [];
    public float MaxReplayLength = 0;
    public ulong LastReplayFrame = 0;
    public uint ReplayFrameCountOffset = 0;
    public uint ReplayAttemptStatusOffset = 0;

    public Attempt(
        Map map,
        double speed,
        double startFrom,
        CameraMode cameraMode,
        List<Modifier> mods,
        string[] players = null,
        Replay[] replays = null
    )
    {
        ID = $"{map.Name}_{OS.GetUniqueId()}_{Time.GetDatetimeStringFromUnixTime((long)Time.GetUnixTimeFromSystem())}".Replace(":", "_");
        Settings = SettingsManager.Instance.Settings;
        Replays = replays;
        IsReplay = Replays != null;
        Map = map;
        Speed = speed;
        StartFrom = startFrom;
        Length = Math.Max(1000 * (SoundManager.Song?.Stream?.GetLength() ?? 0), Map.Length + 1000);
        Players = players ?? [];
        Progress = Speed * -1000 - Settings.ApproachTime * 1000 + StartFrom;
        ComboMultiplierIncrement = Math.Max(2, (uint)Map.Notes.Length / 200);
        CameraMode = cameraMode;
        Modifiers = mods;
        HasHealthModifier = Modifiers.Any(mod => mod is IHealthModifier);
        Stars = PerformanceCalculator.StarRating(map);
        HitNotes = new bool[map.Notes.Length];
        notesAtSpeed = PerformanceCalculator.AtSpeed(map.Notes, speed);
        noteOrder = PerformanceCalculator.TimeOrder(notesAtSpeed);
        (fullRaw, fullMass) = PerformanceCalculator.Analyze(notesAtSpeed, null, noteOrder, forPP: true);
        StarsAtSpeed = PerformanceCalculator.Stars(PerformanceCalculator.Difficulty(notesAtSpeed, null, noteOrder));
        MissWeights = PerformanceCalculator.MissWeights(map.Notes);
        Objects[typeof(Note)] = [.. map.Notes];
        HitsInfo = IsReplay ? Replays[0].Notes : new float[Map.Notes.Length];

        if (IsReplay)
        {
            foreach (var replay in Replays)
            {
                if (replay.Length > MaxReplayLength)
                {
                    MaxReplayLength = replay.Length;
                }
            }
        }

        if (StartFrom > 0)
        {
            Qualifies = false;

            foreach (var note in Map.Notes)
            {
                FirstNote = (ulong)note.Index;

                if (note.Millisecond >= StartFrom)
                {
                    break;
                }
            }
        }

        var skin = SkinManager.Instance.Skin;
        int index = (int)(FirstNote - 1) % skin.NoteColors.Length;

        LastHitColour = skin.NoteColors[index >= 0 ? index : ^Math.Abs(index)];
    }
}
