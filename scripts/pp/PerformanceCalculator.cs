using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>
/// Performance points (pp). Map difficulty comes from jump distance, speed and direction changes, a play's pp from
/// how centered its hits were, how many notes it missed, and its speed multiplier
/// </summary>
public static class PerformanceCalculator
{
    // Difficulty. Tuned against the map library: fast jumps with sharp angles rate highest, sliders count by how
    // fast the cursor has to move along them, so slider maps keep their weight but never outrank raw jump maps
    private const double min_gap_ms = 10;
    private const double strain_decay_per_second = 0.15;
    private const double buildup_ms = 120;
    private const double jump_distance = 1;
    private const double angle_bonus = 2;
    private const double section_ms = 400;
    private const double section_weight = 0.95;

    // Raw difficulty to stars: Easy's median lands near 1.7, Insane's at 4.85, Illogical's near 8.4, the hardest
    // Illogicals around 10-13, and anything past 11 is eased so extreme maps don't run away
    private const double insane_raw = 471.0199;
    private const double insane_stars = 4.85;
    private const double low_exponent = 0.5116;
    private const double high_exponent = 1.1248;
    private const double soft_cap = 11;
    private const double soft_cap_scale = 4;

    /// <summary>
    /// Bumped whenever the difficulty formula changes, so saved ratings and pp get recalculated
    /// </summary>
    public const int VERSION = 2;

    // Measured across the map library: at 1.5x the difficulty math gives ~1.4x the stars
    private const double speed_star_exponent = 0.82;

    // pp
    private const double pp_multiplier = 2.5;
    private const double perfect_radius = 0.1;
    private const double min_precision_value = 0.6;
    private const double miss_penalty = 0.98;
    private const double hit_ratio_exponent = 4;

    /// <summary>
    /// Half the width of a note's hitbox, measured from its center
    /// </summary>
    public static readonly double HIT_RADIUS = 0.5 + Constants.HIT_BOX_SIZE;

    private static readonly Dictionary<string, double> star_cache = [];

    public static double StarRating(Map map)
    {
        string key = $"{map.Name}|{map.MetadataObjectHash}";

        lock (star_cache)
        {
            if (star_cache.TryGetValue(key, out double cached))
                return cached;
        }

        double stars = StarRating(map.Notes);

        lock (star_cache)
            star_cache[key] = stars;

        return stars;
    }

    public static double StarRating(IReadOnlyList<Note> notes)
    {
        if (notes.Count < 2)
            return 0;

        var sorted = notes.OrderBy(note => note.Millisecond).ToArray();

        double strain = 0;
        double peak = 0;
        double sectionEnd = sorted[0].Millisecond + section_ms;
        List<double> peaks = [];
        Vector2? previousMove = null;

        for (int i = 1; i < sorted.Length; i++)
        {
            var note = sorted[i];
            var previous = sorted[i - 1];

            double dt = Math.Max(note.Millisecond - previous.Millisecond, min_gap_ms);
            var move = new Vector2(note.X - previous.X, note.Y - previous.Y);
            double distance = move.Length();

            // How fast the cursor has to move, in cells per second. On its own this is what a slider is worth
            double value = distance / dt * 1000;

            // A real jump also counts its distance, and sharp direction changes on top (a full reversal triples it)
            if (distance >= jump_distance)
            {
                double angle = 1;

                if (previousMove is Vector2 last && last.Length() >= jump_distance)
                {
                    double cos = move.Dot(last) / (distance * last.Length());
                    angle = 1 + angle_bonus * (1 - cos) / 2;
                }

                value *= distance * angle;
            }

            // Build up over time rather than per note, so dense slider steps don't pile up like jumps
            strain = strain * Math.Pow(strain_decay_per_second, dt / 1000) + value * Math.Min(1, dt / buildup_ms);

            while (note.Millisecond > sectionEnd)
            {
                peaks.Add(peak);
                peak = 0;
                sectionEnd += section_ms;
            }

            peak = Math.Max(peak, strain);

            if (distance > 0)
                previousMove = move;
        }

        peaks.Add(peak);

        // The hardest stretches matter most, with sustained difficulty still counting
        double raw = peaks.OrderByDescending(value => value).Select((value, k) => value * Math.Pow(section_weight, k)).Sum() * (1 - section_weight);

        return toStars(raw);
    }

    private static double toStars(double raw)
    {
        if (raw <= 0)
            return 0;

        double stars = insane_stars * Math.Pow(raw / insane_raw, raw < insane_raw ? low_exponent : high_exponent);

        if (stars > soft_cap)
            stars = soft_cap + soft_cap_scale * Math.Log(1 + (stars - soft_cap) / soft_cap_scale);

        return stars;
    }

    /// <summary>
    /// Star rating at a speed multiplier, from the 1x rating
    /// </summary>
    public static double StarsAtSpeed(double stars, double speed) => stars * Math.Pow(Math.Max(speed, 0.01), speed_star_exponent);

    /// <summary>
    /// pp for a perfect play: every note hit dead center, at 1x
    /// </summary>
    public static double MaxPP(double stars, int noteCount)
    {
        double length = 0.95 + 0.4 * Math.Min(1, noteCount / 2000.0);

        if (noteCount > 2000)
            length += Math.Log10(noteCount / 2000.0) * 0.5;

        return pp_multiplier * Math.Pow(stars, 3) * length;
    }

    /// <summary>
    /// How centered a hit was, from 1 (near the center) to 0 (edge of the hitbox)
    /// </summary>
    public static double Precision(Vector2 cursor, float noteX, float noteY)
    {
        // The hitbox is square, so measure the same way
        double distance = Math.Max(Math.Abs(cursor.X - noteX), Math.Abs(cursor.Y - noteY));

        return Math.Clamp(1 - Math.Max(0, distance - perfect_radius) / (HIT_RADIUS - perfect_radius), 0, 1);
    }

    /// <summary>
    /// pp for a play. Where misses happen doesn't matter, only how many
    /// </summary>
    public static double Calculate(double maxPP, int noteCount, uint hits, uint misses, double precisionSum, double speed)
    {
        if (noteCount <= 0 || hits == 0)
            return 0;

        double precision = precisionSum / hits;
        double precisionValue = min_precision_value + (1 - min_precision_value) * precision * precision;
        double hitRatio = Math.Clamp((double)hits / noteCount, 0, 1);
        double missValue = Math.Pow(hitRatio, hit_ratio_exponent) * Math.Pow(miss_penalty, misses);

        return maxPP * speed * precisionValue * missValue;
    }

    /// <summary>
    /// Running pp during a play: the final pp at the current precision and misses, scaled by how far through it is
    /// </summary>
    public static double CalculateLive(double maxPP, int noteCount, uint hits, uint misses, double precisionSum, double speed)
    {
        uint judged = hits + misses;

        if (judged == 0 || noteCount <= 0)
            return 0;

        // Treat notes still to come like the ones so far
        double scale = (double)noteCount / judged;
        double final = Calculate(maxPP, noteCount, (uint)Math.Round(hits * scale), (uint)Math.Round(misses * scale), precisionSum * scale, speed);

        return final * judged / noteCount;
    }

    /// <summary>
    /// Whether a play can award pp: passed, started from the beginning, not paused, and only rankable modifiers
    /// </summary>
    public static bool IsRanked(bool passed, bool qualifies, double startFrom, IEnumerable<Modifier> modifiers) =>
        passed && qualifies && startFrom <= 0 && modifiers.All(mod => mod.Rankable);

    /// <summary>
    /// Weight of the play at this position in your best plays (0 is your top play): 100%, then 5% less each, down to 25%
    /// </summary>
    public static double Weight(int index) => Math.Max(0.25, 1 - 0.05 * index);
}
