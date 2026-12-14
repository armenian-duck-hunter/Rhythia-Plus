using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>
/// Performance points (pp). Map difficulty comes from jump distance, speed and direction changes, a play's pp from
/// how centered its hits were and how many notes it missed, with the map rated at the speed it was played at
/// </summary>
public static class PerformanceCalculator
{
    // Difficulty. Tuned against the map library: cursor speed carries the weight, jumps count their distance only
    // mildly (so wide slider maps don't outrank fast ones), and sustained note density counts on its own so streams
    // of small jumps rate high too
    private const double min_gap_ms = 10;
    private const double strain_decay_per_second = 0.28;
    private const double buildup_ms = 120;
    private const double jump_distance = 0.75;

    // Slider steps (short moves that aren't stacks or jumps) are worth this much more than their cursor speed alone
    private const double slider_bonus = 1.15;

    // Jump distance adds at most jump_distance_mult, ramping in over jump_distance_span cells past a full jump.
    // Distance past jump_distance_cap (a little more than the board's own width) adds nothing more, so very wide
    // off-grid jumps rate like full-board ones and speed carries more of the weight
    private const double jump_distance_mult = 1.5;
    private const double jump_distance_span = 2;
    private const double jump_distance_cap = 2.5;

    // Sharp direction changes: a full reversal is worth 1 + angle_bonus times a straight jump. Jumps as a whole are
    // scaled by jump_scale so the typical map keeps its rating
    private const double angle_bonus = 1.5;
    private const double jump_scale = 0.98;

    // Sustained density: streams of 22+ notes per second count double, maps under 18 per second lose up to 30%
    private const double rate_window_ms = 1000;
    private const double rate_bonus = 1;
    private const double rate_bonus_ref = 22;
    private const double rate_floor = 0.7;
    private const double rate_floor_ref = 18;
    private const double section_ms = 400;

    // Notes this close to the previous one are a stack (the same spot). A stack's later notes can be hit early, within
    // the hit window, so a jump out of a stack gets the extra time, and stacked notes count for less toward density
    private const double stack_distance = 0.25;

    // Fast slider lines (chains of short, about one-cell moves) get extra credit for raw speed: none up to
    // slide_from cells per second, rising to 1 + slide_bonus at slide_to. Only very fast ones reach the weight of
    // full-board jumps
    private const double slide_max = 1.6;
    private const double slide_from = 10;
    private const double slide_to = 45;
    private const double slide_bonus = 0.5;

    private const double stack_rate_weight = 0.35;

    // How fast each harder section's weight falls off: closer to 1, so difficulty kept up over a whole map counts
    // for more than a short peak
    private const double section_weight = 0.98;

    // Raw difficulty to stars: Easy's median lands near 1.7, Insane's at 4.85, Illogical's near 9.8, the hardest
    // maps around 12-15, and anything past 11 is eased so extreme maps don't run away
    private const double insane_raw = 265.1;
    private const double insane_stars = 4.85;
    private const double low_exponent = 0.4723;
    private const double high_exponent = 0.8487;
    private const double soft_cap = 11;
    private const double soft_cap_scale = 4;

    /// <summary>
    /// Bumped when the shared difficulty math changes: both star ratings and pp get recalculated
    /// </summary>
    public const int DIFFICULTY_VERSION = 7;

    /// <summary>
    /// Bumped when only the star scale changes: star ratings get recalculated, pp doesn't
    /// </summary>
    public const int STAR_VERSION = 1;

    /// <summary>
    /// Bumped when only the pp formula changes: plays get recalculated, star ratings don't
    /// </summary>
    public const int PP_VERSION = 12;

    // Measured across the map library by rating maps' notes at other speeds: raw difficulty grows about as speed^1.45
    private const double speed_raw_exponent = 1.45;

    // pp, from the difficulty of the notes actually hit, on its own curve (independent of the star scale)
    private const double pp_multiplier = 2.5;
    private const double pp_reference_raw = 265.1;
    private const double pp_reference_value = 4.85;
    private const double pp_low_exponent = 0.4723;
    private const double pp_high_exponent = 0.8487;

    // Past about 7 stars the curve eases off slightly, so the hardest maps keep pulling ahead (a 12 star map is worth
    // about 4 times a 7 star one) without running away
    private const double pp_flatten_raw = 408.0;
    private const double pp_flatten_value = 6.9944;
    private const double pp_flatten_exponent = 0.72;

    // Jump maps keep the flatter top end: they don't pull ahead in pp the way fast sliders and streams do
    private const double jump_flatten_exponent = 0.2679;

    // Slider steps are hard to hit every one of, so missing one only counts as part of a miss
    private const double slider_step_distance = 0.5;
    private const double slider_step_ms = 80;
    private const double slider_miss_weight = 0.25;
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

        double stars = Stars(Difficulty(map.Notes));

        lock (star_cache)
            star_cache[key] = stars;

        return stars;
    }

    public static double StarRating(IReadOnlyList<Note> notes) => Stars(Difficulty(notes));

    /// <summary>
    /// Raw difficulty shared by star ratings and pp. With <paramref name="counted"/> (indexed like
    /// <paramref name="notes"/>), only those notes add difficulty: pp passes the notes that were hit, so missing the
    /// hard parts of a map takes their difficulty out of the play
    /// </summary>
    public static double Difficulty(IReadOnlyList<Note> notes, IReadOnlyList<bool> counted = null, int[] order = null) =>
        Analyze(notes, counted, order).Raw;

    /// <summary>
    /// Raw difficulty for pp: the same as <see cref="Difficulty"/>, but a jump map's top end follows the flatter jump curve
    /// (see jump_flatten_exponent)
    /// </summary>
    public static double PPDifficulty(IReadOnlyList<Note> notes) => Analyze(notes, forPP: true).Raw;

    /// <summary>
    /// Raw difficulty (the hardest stretches, see <see cref="Difficulty"/>) and the map's total difficulty "mass": every
    /// stretch counted equally. pp uses the share of mass cleared so it builds across the whole map instead of coming
    /// almost entirely from its hardest few seconds. With <paramref name="forPP"/>, the raw is eased for jump maps past
    /// about 7 stars: they keep their star rating but reward less pp than sliders and streams of the same rating
    /// </summary>
    public static (double Raw, double Mass) Analyze(
        IReadOnlyList<Note> notes,
        IReadOnlyList<bool> counted = null,
        int[] order = null,
        List<double> sectionPeaks = null,
        bool forPP = false
    )
    {
        if (notes.Count < 2)
            return (0, 0);

        // Callers recalculating repeatedly (live pp) pass the time order in, so the map isn't re-sorted every note
        order ??= TimeOrder(notes);
        var sorted = order.Select(i => notes[i]).ToArray();

        double strain = 0;
        double peak = 0;
        double sectionEnd = sorted[0].Millisecond + section_ms;
        List<double> peaks = [];
        Vector2? previousMove = null;
        int windowStart = 0;

        // Running note density: stacked notes count as a fraction of a note
        double[] rateWeights = new double[sorted.Length];
        rateWeights[0] = 1;
        double rateSum = 1;

        // How much of the map's difficulty comes from big jumps, for pp
        double totalValue = 0;
        double jumpValue = 0;

        // When the cursor arrived at the spot of the current stack
        double stackStart = sorted[0].Millisecond;

        for (int i = 1; i < sorted.Length; i++)
        {
            var note = sorted[i];
            var previous = sorted[i - 1];

            double dt = Math.Max(note.Millisecond - previous.Millisecond, min_gap_ms);
            var move = new Vector2(note.X - previous.X, note.Y - previous.Y);
            double distance = move.Length();

            bool stacked = distance < stack_distance;

            // A jump out of a stack: the stack's last note can be hit up to a hit window early (but not before the
            // cursor got there), so the cursor can leave sooner than the note gap suggests
            double moveTime = dt;

            if (!stacked && previous.Millisecond > stackStart)
                moveTime = Math.Max(min_gap_ms, note.Millisecond - Math.Max(stackStart, previous.Millisecond - Constants.HIT_WINDOW));

            if (!stacked)
                stackStart = note.Millisecond;

            // How fast the cursor has to move, in cells per second. On its own this is what a slider is worth
            double value = distance / moveTime * 1000;

            if (!stacked && distance < jump_distance)
                value *= slider_bonus;

            // A real jump also counts its distance (capped, so wide but slow jumps don't outrun fast maps), and sharp
            // direction changes on top (a full reversal counts 2.5 times)
            if (distance >= jump_distance)
            {
                value = jump_scale * Math.Min(distance, jump_distance_cap) / moveTime * 1000;

                if (distance < slide_max)
                    value *= 1 + slide_bonus * Math.Clamp((distance / moveTime * 1000 - slide_from) / (slide_to - slide_from), 0, 1);
                double angle = 1;

                if (previousMove is Vector2 last && last.Length() >= jump_distance)
                {
                    double cos = move.Dot(last) / (distance * last.Length());
                    angle = 1 + angle_bonus * (1 - cos) / 2;
                }

                double distanceBonus =
                    1 + (jump_distance_mult - 1) * Math.Sqrt(Math.Clamp((Math.Min(distance, jump_distance_cap) - 1) / jump_distance_span, 0, 1));
                value *= distanceBonus * angle;
            }

            // Sustained note density counts on its own: fast streams of small jumps rate high even though the cursor
            // barely moves, while sparse maps count for less
            rateWeights[i] = stacked ? stack_rate_weight : 1;
            rateSum += rateWeights[i];

            while (sorted[windowStart].Millisecond <= note.Millisecond - rate_window_ms)
                rateSum -= rateWeights[windowStart++];

            double rate = rateSum;
            value *= 1 + rate_bonus * Math.Min(1, rate / rate_bonus_ref);
            value *= Math.Max(rate_floor, Math.Min(1, rate / rate_floor_ref));

            // Notes that weren't hit add nothing (time still passes)
            if (counted != null && !counted[order[i]])
                value = 0;

            // Build up over time rather than per note, so dense slider steps don't pile up like jumps
            strain = strain * Math.Pow(strain_decay_per_second, dt / 1000) + value * Math.Min(1, dt / buildup_ms);

            totalValue += value;

            if (distance >= slide_max)
                jumpValue += value;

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
        sectionPeaks?.AddRange(peaks);

        // The hardest stretches matter most, with sustained difficulty still counting
        double raw = peaks.OrderByDescending(value => value).Select((value, k) => value * Math.Pow(section_weight, k)).Sum() * (1 - section_weight);

        // Past the top end of the pp curve, jump maps follow the flatter jump curve and slider and stream maps the
        // steeper one, blended by how much of the map's difficulty comes from big jumps. Below it both are the same
        if (forPP && raw > pp_flatten_raw && totalValue > 0)
        {
            double share = jumpValue / totalValue;
            double exponent = (1 - share) * pp_flatten_exponent + share * jump_flatten_exponent;
            raw = pp_flatten_raw * Math.Pow(raw / pp_flatten_raw, exponent / pp_flatten_exponent);
        }

        return (raw, peaks.Sum());
    }

    /// <summary>
    /// The star rating of each stretch of the map, for the difficulty graph: every section rated as if the map were
    /// all like the few seconds around it (its strongest peaks weighted like the full rating, but normalized so a
    /// stretch doesn't rate lower just for being short). Returns (time in ms, stars) per 0.4 second section
    /// </summary>
    public static List<(double Ms, double Stars)> SectionStars(IReadOnlyList<Note> notes, double windowMs = 3200)
    {
        var result = new List<(double, double)>();

        if (notes.Count < 2)
            return result;

        var peaks = new List<double>();
        Analyze(notes, null, null, peaks);

        double start = notes.Min(note => note.Millisecond);
        int half = Math.Max(1, (int)Math.Round(windowMs / section_ms / 2));

        for (int i = 0; i < peaks.Count; i++)
        {
            double[] window = peaks.Skip(Math.Max(0, i - half)).Take(half * 2 + 1).OrderByDescending(value => value).ToArray();
            double weighted = 0;
            double weights = 0;

            for (int k = 0; k < window.Length; k++)
            {
                double weight = Math.Pow(section_weight, k);
                weighted += window[k] * weight;
                weights += weight;
            }

            result.Add((start + (i + 0.5) * section_ms, Stars(weights > 0 ? weighted / weights : 0)));
        }

        return result;
    }

    public static int[] TimeOrder(IReadOnlyList<Note> notes) => [.. Enumerable.Range(0, notes.Count).OrderBy(i => notes[i].Millisecond)];

    /// <summary>
    /// Star rating (display only) from raw difficulty
    /// </summary>
    public static double Stars(double raw)
    {
        if (raw <= 0)
            return 0;

        double stars = insane_stars * Math.Pow(raw / insane_raw, raw < insane_raw ? low_exponent : high_exponent);

        if (stars > soft_cap)
            stars = soft_cap + soft_cap_scale * Math.Log(1 + (stars - soft_cap) / soft_cap_scale);

        return stars;
    }

    /// <summary>
    /// Estimated star rating at a speed, from the 1x rating alone, for lists where re-rating every map would be too
    /// slow. Raw difficulty grows with speed about as speed^1.45 across the map library, so the estimate scales raw
    /// rather than stars (which would ignore the star curve's soft cap). The selected map uses
    /// <see cref="StarRating(IReadOnlyList{Note}, double)"/> instead
    /// </summary>
    public static double StarsAtSpeed(double stars, double speed) =>
        Math.Abs(speed - 1) < 1e-6 ? stars : Stars(rawForStars(stars) * Math.Pow(Math.Max(speed, 0.01), speed_raw_exponent));

    /// <summary>
    /// The notes as they play at a speed: the same notes, closer together or further apart in time. Rating these is
    /// how a map is rated at a speed, for pp and the selected map's stars
    /// </summary>
    public static Note[] AtSpeed(IReadOnlyList<Note> notes, double speed)
    {
        if (Math.Abs(speed - 1) < 1e-6)
            return [.. notes];

        return [.. notes.Select(note => new Note(note.Index, (int)Math.Round(note.Millisecond / speed), note.X, note.Y))];
    }

    /// <summary>
    /// A map's star rating at a speed, from its notes rated at that speed
    /// </summary>
    public static double StarRating(IReadOnlyList<Note> notes, double speed) => Stars(Difficulty(AtSpeed(notes, speed)));

    /// <summary>
    /// How much a speed changes a map's pp: its full pp rated at that speed over its full pp at 1x
    /// </summary>
    public static double SpeedMultiplier(IReadOnlyList<Note> notes, double raw, double speed)
    {
        double normal = MaxPP(raw, notes.Count);

        return normal > 0 ? MaxPP(PPDifficulty(AtSpeed(notes, speed)), notes.Count) / normal : speed;
    }

    /// <summary>
    /// The raw difficulty with this star rating (stars rise steadily with raw, so a search finds it)
    /// </summary>
    private static double rawForStars(double stars)
    {
        if (stars <= 0)
            return 0;

        double low = 0;
        double high = insane_raw;

        while (Stars(high) < stars && high < 1e12)
            high *= 2;

        for (int i = 0; i < 60; i++)
        {
            double middle = (low + high) / 2;

            if (Stars(middle) < stars)
                low = middle;
            else
                high = middle;
        }

        return (low + high) / 2;
    }

    /// <summary>
    /// pp for hitting notes worth this much difficulty dead center, at 1x. Its own curve, so retuning the star scale
    /// doesn't move pp
    /// </summary>
    public static double MaxPP(double raw, int noteCount)
    {
        if (raw <= 0)
            return 0;

        double value =
            raw > pp_flatten_raw
                ? pp_flatten_value * Math.Pow(raw / pp_flatten_raw, pp_flatten_exponent)
                : pp_reference_value * Math.Pow(raw / pp_reference_raw, raw < pp_reference_raw ? pp_low_exponent : pp_high_exponent);

        double length = 0.95 + 0.4 * Math.Min(1, noteCount / 2000.0);

        if (noteCount > 2000)
            length += Math.Log10(noteCount / 2000.0) * 0.5;

        return pp_multiplier * Math.Pow(value, 3) * length;
    }

    /// <summary>
    /// How much missing each note costs: a slider step a fraction of a miss, anything else a full miss.
    /// Indexed the same as <paramref name="notes"/>
    /// </summary>
    public static float[] MissWeights(IReadOnlyList<Note> notes)
    {
        float[] weights = new float[notes.Count];
        int[] order = Enumerable.Range(0, notes.Count).OrderBy(i => notes[i].Millisecond).ToArray();

        for (int k = 0; k < order.Length; k++)
        {
            weights[order[k]] = 1;

            if (k == 0)
                continue;

            var note = notes[order[k]];
            var previous = notes[order[k - 1]];
            double distance = new Vector2(note.X - previous.X, note.Y - previous.Y).Length();

            if (distance < slider_step_distance && note.Millisecond - previous.Millisecond < slider_step_ms)
                weights[order[k]] = (float)slider_miss_weight;
        }

        return weights;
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

    // How much of a map counts as cleared: mostly by its difficulty, partly by note count so easy intros still
    // tick up a little
    private const double coverage_note_share = 0.25;

    // Softened ratio of the difficulty hit to the map's: skipping the hard sections still costs a lot
    private const double hit_difficulty_exponent = 0.3;

    /// <summary>
    /// pp for the notes hit, with <paramref name="notes"/> as they played at the play's speed (see <see cref="AtSpeed"/>)
    /// and the full map rated the same way: the map's clean pass pp, scaled by how much of the map was cleared (so holding combo
    /// through a hard early section doesn't earn most of it) and by how much of its difficulty was hit (so skipping
    /// the hard sections earns little), then precision and misses. A clean pass is worth the full amount
    /// </summary>
    public static double CalculateCleared(
        IReadOnlyList<Note> notes,
        IReadOnlyList<bool> hit,
        double fullRaw,
        double fullMass,
        int judged,
        uint hits,
        double weightedMisses,
        double precisionSum,
        int[] order = null
    )
    {
        if (fullMass <= 0 || notes.Count == 0)
            return 0;

        var (raw, mass) = Analyze(notes, hit, order, forPP: true);

        double fullPP = MaxPP(fullRaw, notes.Count);

        if (fullPP <= 0)
            return 0;

        double coverage =
            (1 - coverage_note_share) * Math.Clamp(mass / fullMass, 0, 1) + coverage_note_share * Math.Clamp((double)hits / notes.Count, 0, 1);
        double hitDifficulty = Math.Pow(Math.Clamp(MaxPP(raw, notes.Count) / fullPP, 0, 1), hit_difficulty_exponent);

        return Calculate(fullPP, judged, hits, weightedMisses, precisionSum) * coverage * hitDifficulty;
    }

    /// <summary>
    /// pp for a play. Where misses happen doesn't matter, only how many, weighted by <see cref="MissWeights"/>
    /// </summary>
    public static double Calculate(double maxPP, int noteCount, uint hits, double misses, double precisionSum)
    {
        if (noteCount <= 0 || hits == 0)
            return 0;

        double precision = precisionSum / hits;
        double precisionValue = min_precision_value + (1 - min_precision_value) * precision * precision;
        double hitRatio = Math.Clamp(1 - misses / noteCount, 0, 1);
        double missValue = Math.Pow(hitRatio, hit_ratio_exponent) * Math.Pow(miss_penalty, misses);

        return maxPP * precisionValue * missValue;
    }

    /// <summary>
    /// The pp multiplier for a set of modifiers: their bonuses added together (Vortex and Strobe together is
    /// 1 + 0.1 + 0.3 = 1.4x, not 1.1 x 1.3). Modifiers that give no pp at all (No Fail, Autoplay) are handled by
    /// <see cref="IsRanked"/>
    /// </summary>
    public static double ModifierMultiplier(IEnumerable<Modifier> modifiers) => 1 + modifiers.Sum(mod => mod.PPBonus);

    /// <summary>
    /// The same, from modifier names (as replays store them)
    /// </summary>
    public static double ModifierMultiplier(IEnumerable<string> names) =>
        ModifierMultiplier(names.Select(name => Rhythia.Modifiers.FirstOrDefault(mod => mod.Name == name)).Where(mod => mod != null));

    /// <summary>
    /// Whether a play can award pp: passed, started from the beginning, and only rankable modifiers
    /// </summary>
    public static bool IsRanked(bool passed, bool qualifies, double startFrom, IEnumerable<Modifier> modifiers) =>
        passed && qualifies && startFrom <= 0 && modifiers.All(mod => mod.Rankable);

    /// <summary>
    /// Weight of the play at this position in your best plays (0 is your top play): 100%, then 5% less each, down to 25%
    /// </summary>
    public static double Weight(int index) => Math.Max(0.25, 1 - 0.05 * index);
}
