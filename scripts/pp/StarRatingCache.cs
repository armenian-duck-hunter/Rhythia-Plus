using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// Star ratings for every map, worked out once in the background and kept on disk, so song select can show them
/// without reading every map's notes
/// </summary>
public static class StarRatingCache
{
    private static string path => $"{Constants.USER_FOLDER}/cache/stars.json";

    private static readonly object cache_lock = new();
    private static Dictionary<string, double> ratings = [];
    private static readonly HashSet<string> pending = [];
    private static readonly object save_lock = new();
    private static bool started = false;

    /// <summary>
    /// Fired on the main thread when ratings come in, with the map's name (or null after a batch)
    /// </summary>
    public static event Action<string> Updated;

    // Includes the formula version, so ratings from an older formula are worked out again
    private static string key(Map map) => $"{version}|{map.Name}|{map.MetadataObjectHash}";

    private static string version => $"v{PerformanceCalculator.DIFFICULTY_VERSION}.{PerformanceCalculator.STAR_VERSION}";

    /// <summary>
    /// The map's star rating if it's already known, without queueing anything (for sorting the whole list)
    /// </summary>
    public static double? Peek(Map map)
    {
        lock (cache_lock)
            return map != null && ratings.TryGetValue(key(map), out double stars) ? stars : null;
    }

    /// <summary>
    /// The map's star rating, or null if it hasn't been worked out yet (it's then queued, see <see cref="Updated"/>)
    /// </summary>
    public static double? Get(Map map)
    {
        if (map == null)
            return null;

        lock (cache_lock)
        {
            if (ratings.TryGetValue(key(map), out double stars))
                return stars;

            // Already being worked out
            if (!pending.Add(key(map)))
                return null;
        }

        Task.Run(() =>
        {
            compute(map, true);

            lock (cache_lock)
                pending.Remove(key(map));
        });

        return null;
    }

    /// <summary>
    /// Load saved ratings and work out the rest in the background
    /// </summary>
    public static void Initialize()
    {
        if (started)
            return;

        started = true;

        try
        {
            if (File.Exists(path))
                ratings = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(path)) ?? [];

            // Drop ratings from older formulas
            string prefix = $"{version}|";

            foreach (string stale in ratings.Keys.Where(key => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
                ratings.Remove(stale);
        }
        catch (Exception e)
        {
            Logger.Error($"Star ratings: couldn't read cache: {e.Message}");
        }

        void precompute()
        {
            var maps = MapManager.Maps.ToList();

            Task.Run(() =>
            {
                int computed = 0;

                foreach (var map in maps)
                {
                    bool known;

                    lock (cache_lock)
                        known = ratings.ContainsKey(key(map));

                    if (!known && compute(map, false))
                        computed++;
                }

                if (computed > 0)
                {
                    save();
                    Logger.Log($"Star ratings: worked out {computed} maps");
                }

                Callable.From(() => Updated?.Invoke(null)).CallDeferred();
            });
        }

        if (MapManager.Initialized)
            precompute();
        else
            MapManager.MapsInitialized += _ => precompute();
    }

    private static bool compute(Map map, bool notify)
    {
        try
        {
            // Read the notes directly so the map doesn't keep them in memory
            string objects = $"{MapUtil.MapsFolder}/{map.Name}/objects.phxmo";

            if (!File.Exists(objects))
                return false;

            double stars = PerformanceCalculator.StarRating(MapParser.DecodePHXMO(objects));

            lock (cache_lock)
                ratings[key(map)] = stars;

            if (notify)
            {
                save();
                Callable.From(() => Updated?.Invoke(map.Name)).CallDeferred();
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void save()
    {
        try
        {
            string json;

            lock (cache_lock)
                json = JsonSerializer.Serialize(ratings);

            lock (save_lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, json);
            }
        }
        catch (Exception e)
        {
            Logger.Error($"Star ratings: couldn't save cache: {e.Message}");
        }
    }
}
