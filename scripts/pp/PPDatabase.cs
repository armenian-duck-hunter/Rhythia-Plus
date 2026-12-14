using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// Every ranked play's pp, keyed by its attempt ID. Entries are signed with a key unique to this install, so only plays
/// recorded here count. Imported replays never get an entry
/// </summary>
public static class PPDatabase
{
    public class Play
    {
        public string AttemptId { get; set; } = "";
        public string MapName { get; set; } = "";
        public string MapTitle { get; set; } = "";
        public string DifficultyName { get; set; } = "";
        public int Difficulty { get; set; }
        public double Stars { get; set; }
        public double PP { get; set; }
        public ulong Score { get; set; }
        public double Accuracy { get; set; }
        public double Precision { get; set; }
        public uint Hits { get; set; }
        public uint Misses { get; set; }
        public double Speed { get; set; } = 1;
        public string[] Mods { get; set; } = [];
        public double Time { get; set; }
        public string Signature { get; set; } = "";
    }

    private class Store
    {
        public int Version { get; set; } = currentVersion;
        public bool Migrated { get; set; }
        public List<Play> Plays { get; set; } = [];
    }

    private static string path => $"{Constants.USER_FOLDER}/pp.json";

    // Plays need recalculating when either the star rating or the pp formula changes
    private static int currentVersion => PerformanceCalculator.DIFFICULTY_VERSION * 1000 + PerformanceCalculator.PP_VERSION;
    private static string keyPath => $"{Constants.USER_FOLDER}/pp.key";

    private static readonly JsonSerializerOptions json_options = new() { WriteIndented = true };
    private static readonly object store_lock = new();

    private static Store store;
    private static byte[] key;

    /// <summary>
    /// Fired (on the main thread) whenever plays are added or recalculated
    /// </summary>
    public static event Action Changed;

    public static void Initialize()
    {
        lock (store_lock)
        {
            key = loadKey();
            store = load();

            // Drop anything that wasn't signed here (edited, or copied from another install)
            store.Plays.RemoveAll(play => play.Signature != sign(play));
        }

        // The difficulty formula changed since these plays were scored, so work them all out again
        bool outdated = store.Version != currentVersion;

        if (!store.Migrated || outdated)
        {
            if (MapManager.Initialized)
                startMigration();
            else
                MapManager.MapsInitialized += _ => startMigration();
        }
    }

    /// <summary>
    /// Aim accuracy (average precision, 0 to 100) of a recorded play, if it has one
    /// </summary>
    public static double? GetAimAccuracy(string attemptId)
    {
        lock (store_lock)
            return store?.Plays.FirstOrDefault(play => play.AttemptId == attemptId)?.Precision * 100;
    }

    public static double? GetPP(string attemptId)
    {
        lock (store_lock)
            return store?.Plays.FirstOrDefault(play => play.AttemptId == attemptId)?.PP;
    }

    /// <summary>
    /// Your best play on each map by pp (not score), highest first
    /// </summary>
    public static List<Play> BestPlays()
    {
        lock (store_lock)
        {
            if (store == null)
                return [];

            // Plays on WIP maps don't count until the map is marked complete
            var wip = MapManager.Maps.Where(map => map.Wip).Select(map => map.Name).ToHashSet();

            return
            [
                .. store
                    .Plays.Where(play => !wip.Contains(play.MapName))
                    .GroupBy(play => play.MapName)
                    .Select(group => group.MaxBy(play => play.PP))
                    .OrderByDescending(play => play.PP),
            ];
        }
    }

    public static double TotalPP() => BestPlays().Select((play, index) => play.PP * PerformanceCalculator.Weight(index)).Sum();

    public static void Add(Play play)
    {
        lock (store_lock)
        {
            if (store == null || store.Plays.Any(existing => existing.AttemptId == play.AttemptId))
                return;

            play.Signature = sign(play);
            store.Plays.Add(play);
            save();
        }

        notifyChanged();
    }

    /// <summary>
    /// Record a finished play, if it's ranked. Returns its pp, or null if it doesn't award any
    /// </summary>
    public static double? Record(Attempt attempt, bool autoplay)
    {
        // WIP maps give no pp until the mapper marks them complete
        if (attempt.IsReplay || autoplay || Rhythia.TempMode || attempt.Map.Ephemeral || attempt.Map.Wip)
            return null;

        int noteCount = attempt.Map.Notes.Length;
        bool complete = attempt.Hits + attempt.Misses >= noteCount;

        if (!complete || !PerformanceCalculator.IsRanked(attempt.Alive, attempt.Qualifies, attempt.StartFrom, attempt.Modifiers))
            return null;

        double pp = attempt.PP;

        Add(
            new Play
            {
                AttemptId = attempt.ID,
                MapName = attempt.Map.Name,
                MapTitle = attempt.Map.PrettyTitle,
                DifficultyName = attempt.Map.DifficultyName,
                Difficulty = attempt.Map.Difficulty,
                Stars = attempt.Stars,
                PP = pp,
                Score = attempt.Score,
                Accuracy = attempt.Accuracy,
                Precision = attempt.Hits > 0 ? attempt.PrecisionSum / attempt.Hits : 0,
                Hits = attempt.Hits,
                Misses = attempt.Misses,
                Speed = attempt.Speed,
                Mods = [.. attempt.Modifiers.Select(mod => mod.Name)],
                Time = Godot.Time.GetUnixTimeFromSystem(),
            }
        );

        return pp;
    }

    private static void notifyChanged() => Callable.From(() => Changed?.Invoke()).CallDeferred();

    /// <summary>
    /// A map moved between WIP and complete, which changes which plays count
    /// </summary>
    public static void NotifyMapsChanged() => notifyChanged();

    private static string sign(Play play)
    {
        string data = $"{play.AttemptId}|{play.MapName}|{play.PP:R}|{play.Score}|{play.Speed:R}|{play.Misses}";

        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data)));
    }

    private static byte[] loadKey()
    {
        try
        {
            if (File.Exists(keyPath))
                return Convert.FromBase64String(File.ReadAllText(keyPath).Trim());
        }
        catch (Exception e)
        {
            Logger.Error($"pp: couldn't read key, starting fresh: {e.Message}");
        }

        byte[] fresh = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        File.WriteAllText(keyPath, Convert.ToBase64String(fresh));

        return fresh;
    }

    private static Store load()
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Store>(File.ReadAllText(path)) ?? new();
        }
        catch (Exception e)
        {
            Logger.Error($"pp: couldn't read {path}: {e.Message}");
        }

        return new();
    }

    private static void save()
    {
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(store, json_options));
        }
        catch (Exception e)
        {
            Logger.Error($"pp: couldn't save {path}: {e.Message}");
        }
    }

    #region Migration

    /// <summary>
    /// One time: recalculate pp for your existing plays from their replays. Only replays listed in your local
    /// leaderboards count, those are plays recorded on this install, so imported replays are left out
    /// </summary>
    private static void startMigration()
    {
        Task.Run(() =>
        {
            int recalculated = 0;
            Dictionary<string, Play> plays = [];

            try
            {
                var maps = MapManager
                    .Maps.ToList()
                    .GroupBy(map => map.Name)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

                // Plays already recorded here (signed), kept as they are if their replay is gone
                List<Play> existing;

                lock (store_lock)
                    existing = [.. store.Plays];

                foreach (var play in existing)
                {
                    var replayed = maps.TryGetValue(play.MapName, out var map)
                        ? fromReplay(play.AttemptId, map, play.Score, play.Accuracy, play.Time)
                        : null;

                    plays[play.AttemptId] = replayed ?? play;

                    if (replayed != null)
                        recalculated++;
                }

                // Your local high scores: plays recorded on this install, so imported replays are left out
                string pbs = $"{Constants.USER_FOLDER}/pbs";

                foreach (string file in Directory.Exists(pbs) ? Directory.GetFiles(pbs) : [])
                {
                    string mapName = Path.GetFileName(file);

                    if (!maps.TryGetValue(mapName, out var map))
                        continue;

                    Leaderboard leaderboard;

                    try
                    {
                        leaderboard = new(mapName, file);
                    }
                    catch
                    {
                        continue;
                    }

                    foreach (var score in leaderboard.Scores ?? [])
                    {
                        // Plays paused in used to be saved as disqualified, the replay decides (see fromReplay)
                        if (string.IsNullOrEmpty(score.AttemptID) || plays.ContainsKey(score.AttemptID))
                            continue;

                        var play = fromReplay(score.AttemptID, map, score.Value, score.Accuracy, score.Time);

                        if (play != null)
                        {
                            plays[play.AttemptId] = play;
                            recalculated++;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error($"pp: recalculating plays failed: {e.Message}");
                return;
            }

            lock (store_lock)
            {
                foreach (var play in plays.Values)
                    play.Signature = sign(play);

                // Anything recorded while this was running stays too
                foreach (var play in store.Plays.Where(play => !plays.ContainsKey(play.AttemptId)))
                    plays[play.AttemptId] = play;

                store.Plays = [.. plays.Values];
                store.Migrated = true;
                store.Version = currentVersion;
                save();
            }

            Logger.Log($"pp: recalculated {recalculated} plays from replays");
            notifyChanged();
        });
    }

    /// <summary>
    /// Recalculate a play from its replay: each hit's precision from where the cursor was when it hit
    /// </summary>
    private static Play fromReplay(string attemptId, Map map, ulong score, double accuracy, double time)
    {
        string replayPath = $"{Constants.USER_FOLDER}/replays/{attemptId}.phxr";

        if (!File.Exists(replayPath))
            return null;

        var replay = ReplayData.Read(replayPath);

        // Passed (0) or disqualified (1), but not failed (2). Disqualified used to include pausing, which no longer
        // counts against a play; starting partway through still does and is checked here
        if (replay == null || replay.Status > 1 || replay.StartFrom > 0 || replay.Frames.Length < 2)
            return null;

        if (!replay.Mods.All(name => Rhythia.Modifiers.FirstOrDefault(mod => mod.Name == name)?.Rankable ?? name == "Spin"))
            return null;

        var notes = MapParser.DecodePHXMO($"{MapUtil.FolderOf(map)}/objects.phxmo");

        if (notes.Length == 0 || replay.Lateness.Length != notes.Length)
            return null;

        uint hits = 0;
        uint misses = 0;
        double weightedMisses = 0;
        double precisionSum = 0;
        int frame = 0;
        float[] missWeights = PerformanceCalculator.MissWeights(notes);
        bool[] hit = new bool[notes.Length];

        for (int i = 0; i < notes.Length; i++)
        {
            float lateness = replay.Lateness[i];

            if (lateness < 0)
            {
                misses++;
                weightedMisses += missWeights[i];
                continue;
            }

            // Lateness is in real milliseconds, replay frames are in map time
            double hitTime = notes[i].Millisecond + lateness * replay.Speed;

            while (frame < replay.Frames.Length - 2 && replay.Frames[frame + 1].Progress < hitTime)
                frame++;

            var a = replay.Frames[frame];
            var b = replay.Frames[frame + 1];
            float t = b.Progress > a.Progress ? Math.Clamp((float)((hitTime - a.Progress) / (b.Progress - a.Progress)), 0, 1) : 0;
            var cursor = a.Position.Lerp(b.Position, t);

            precisionSum += PerformanceCalculator.Precision(cursor, notes[i].X, notes[i].Y);
            hits++;
            hit[i] = true;
        }

        // Stars for display come from the whole map, pp only from the notes that were hit
        double stars = PerformanceCalculator.StarRating(notes);
        var notesAtSpeed = PerformanceCalculator.AtSpeed(notes, replay.Speed);
        var (fullRaw, fullMass) = PerformanceCalculator.Analyze(notesAtSpeed, forPP: true);

        return new Play
        {
            AttemptId = attemptId,
            MapName = map.Name,
            MapTitle = map.PrettyTitle,
            DifficultyName = map.DifficultyName,
            Difficulty = map.Difficulty,
            Stars = stars,
            PP =
                PerformanceCalculator.CalculateCleared(notesAtSpeed, hit, fullRaw, fullMass, notes.Length, hits, weightedMisses, precisionSum)
                * PerformanceCalculator.ModifierMultiplier(replay.Mods),
            Score = score,
            Accuracy = accuracy,
            Precision = hits > 0 ? precisionSum / hits : 0,
            Hits = hits,
            Misses = misses,
            Speed = replay.Speed,
            Mods = replay.Mods,
            Time = time,
        };
    }

    /// <summary>
    /// Just the parts of a replay pp needs, read without touching the game (safe off the main thread)
    /// </summary>
    private class ReplayData
    {
        public record struct Frame(float Progress, Vector2 Position);

        public double Speed;
        public double StartFrom;
        public byte Status;
        public string[] Mods = [];
        public Frame[] Frames = [];
        public float[] Lateness = [];

        public static ReplayData Read(string path)
        {
            try
            {
                byte[] data = File.ReadAllBytes(path);
                byte[] body = data[..^32];

                // Same integrity check the game uses
                if (!SHA256.HashData(body).AsSpan().SequenceEqual(data.AsSpan(data.Length - 32)))
                    return null;

                using var reader = new BinaryReader(new MemoryStream(body));

                if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "phxr" || reader.ReadByte() != 1)
                    return null;

                var replay = new ReplayData { Speed = reader.ReadDouble(), StartFrom = reader.ReadDouble() };

                reader.ReadBytes(8 * 3); // approach rate, approach distance, fade in
                reader.ReadBytes(2); // fade out, pushback
                reader.ReadBytes(8 * 4); // parallax, fov, note size, sensitivity

                replay.Status = reader.ReadByte();
                replay.Mods = [.. readString(reader).Split('_', StringSplitOptions.RemoveEmptyEntries)];
                readString(reader); // map name

                ulong noteCount = reader.ReadUInt64();
                readString(reader); // player

                replay.Frames = new Frame[reader.ReadUInt64()];

                for (int i = 0; i < replay.Frames.Length; i++)
                    replay.Frames[i] = new(reader.ReadSingle(), new Vector2(reader.ReadSingle(), reader.ReadSingle()));

                ulong firstNote = reader.ReadUInt64();
                ulong count = reader.ReadUInt64();

                replay.Lateness = Enumerable.Repeat(-1f, (int)noteCount).ToArray();

                for (ulong i = firstNote; i < firstNote + count && i < noteCount; i++)
                {
                    byte value = reader.ReadByte();
                    replay.Lateness[i] = value == 255 ? -1 : value / (254 / 55);
                }

                return replay;
            }
            catch
            {
                return null;
            }
        }

        private static string readString(BinaryReader reader) => Encoding.UTF8.GetString(reader.ReadBytes((int)reader.ReadUInt32()));
    }

    #endregion
}
