using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// The difficulty spike graph for a map: its star rating over the length of the song, so you can see where the hard
/// parts are. Hover the graph for the time and star rating of that stretch. Opened from the DIFFICULTY button on the
/// selected map
/// </summary>
public partial class DifficultyGraph : Control
{
    private static DifficultyGraph instance;

    public static bool IsOpen => IsInstanceValid(instance) && instance.Visible;

    private Control content;
    private Label title;
    private Label summary;
    private DifficultyGraphPlot plot;

    public static void Open(Map map)
    {
        if (map == null || SceneManager.Scene is not MainMenu menu)
            return;

        if (!IsInstanceValid(instance))
        {
            instance = new DifficultyGraph();
            menu.AddChild(instance);
        }

        instance.show(map);
    }

    public override void _Ready()
    {
        Visible = false;
        Theme = S.THEME;
        MouseFilter = MouseFilterEnum.Stop;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Resized += updateLayout;

        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.7f), MouseFilter = MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        dim.GuiInput += @event =>
        {
            // Clicking outside the card closes it
            if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
                Hide();
        };
        AddChild(dim);

        content = new Control { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(content);

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        content.AddChild(center);

        var card = S.Card(S.BACKGROUND, 28, 22);
        card.CustomMinimumSize = new Vector2(960, 0);
        center.AddChild(card);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 10);
        card.AddChild(column);

        column.AddChild(S.Label("DIFFICULTY", 12, S.BOLD, S.FAINT));
        title = S.Label("", 22, S.BLACK);
        title.ClipText = true;
        column.AddChild(title);
        summary = S.Label("", 14, S.REGULAR, S.DIM);
        column.AddChild(summary);

        plot = new DifficultyGraphPlot { CustomMinimumSize = new Vector2(0, 320) };
        column.AddChild(plot);

        var footer = new HBoxContainer();
        footer.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        footer.AddChild(S.Button("Close", Hide, new Color(1, 1, 1, 0.12f), 14, 100, 36));
        column.AddChild(footer);

        Callable.From(updateLayout).CallDeferred();
    }

    public override void _Input(InputEvent @event)
    {
        if (Visible && @event is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            Hide();
            GetViewport().SetInputAsHandled();
        }
    }

    private void updateLayout()
    {
        if (content == null || Size.X <= 0 || Size.Y <= 0)
            return;

        float scale = S.UiScale(Size);
        content.Position = Vector2.Zero;
        content.Scale = new Vector2(scale, scale);
        content.Size = Size / scale;
    }

    /// <summary>
    /// Star rating per stretch of the map. Times stay in map time like the start-from bar, while the ratings
    /// follow the speed like the star rating on the map
    /// </summary>
    public static (List<(double Ms, double Stars)> Sections, double Length, double Overall) Compute(Map map, double speed)
    {
        var notes = map.Notes;
        var atSpeed = PerformanceCalculator.AtSpeed(notes, speed);

        // Rated with the notes as they play at that speed, then placed back on the map's own timeline
        var sections = PerformanceCalculator.SectionStars(atSpeed).Select(section => (Ms: section.Ms * speed, section.Stars)).ToList();

        double length = Math.Max(map.Length, notes.Length > 0 ? notes.Max(note => note.Millisecond) : 0);
        double overall = PerformanceCalculator.StarRating(atSpeed);

        return (sections, length, overall);
    }

    private static readonly Dictionary<string, double> preview_starts = [];

    /// <summary>
    /// Where the song preview starts: 2 seconds before the first difficulty spike of the map
    /// </summary>
    public static double PreviewStart(Map map)
    {
        if (preview_starts.TryGetValue(map.Name, out double cached))
            return cached;

        double start = 0;

        try
        {
            var sections = PerformanceCalculator.SectionStars(map.Notes);

            if (sections.Count > 0)
            {
                // The first spike within 2 stars of the map's hardest, followed up to its peak
                double threshold = sections.Max(section => section.Stars) - 2;
                int index = sections.FindIndex(section => section.Stars >= threshold);

                while (index + 1 < sections.Count && sections[index + 1].Stars >= sections[index].Stars)
                    index++;

                start = Math.Max(0, sections[index].Ms - 2000);
            }
        }
        catch (Exception exception)
        {
            Logger.Error(exception);
        }

        preview_starts[map.Name] = start;
        return start;
    }

    private void show(Map map)
    {
        double speed = Lobby.Speed;
        var (sections, length, overall) = Compute(map, speed);

        title.Text = $"{map.PrettyTitle}  ·  {map.DifficultyName}";

        if (sections.Count > 0)
        {
            var peak = sections.MaxBy(section => section.Stars);
            summary.Text =
                $"{overall:0.00}★ overall  ·  hardest stretch {peak.Stars:0.00}★ at {formatTime(peak.Ms)}"
                + (Math.Abs(speed - 1) > 0.001 ? $"  ·  at {speed:0.##}x speed" : "");
        }
        else
        {
            summary.Text = "Not enough notes to rate";
        }

        plot.Set(sections, length, overall);
        Visible = true;
        MoveToFront();
    }

    private static string formatTime(double ms)
    {
        var span = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return $"{(int)span.TotalMinutes}:{span.Seconds:00}";
    }

    internal static string FormatTime(double ms) => formatTime(ms);
}

/// <summary>
/// The graph itself: star rating over time as a filled line, with a line for the overall rating and a readout
/// where the mouse is
/// </summary>
public partial class DifficultyGraphPlot : Control
{
    private const float left_margin = 44;
    private const float bottom_margin = 24;

    private List<(double Ms, double Stars)> sections = [];
    private double length = 1;
    private double overall;
    private double top = 1;
    private Vector2? hover;

    /// <summary>
    /// Called with the map time when the graph is clicked
    /// </summary>
    public Action<double> Seek;

    /// <summary>
    /// Where the song is, drawn as a line while it plays
    /// </summary>
    public Func<double?> Playhead;

    /// <summary>
    /// Map times of missed notes, drawn as red ticks, and where the player failed (-1 for none)
    /// </summary>
    public List<double> Misses = [];
    public double DeathMs = -1;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        MouseExited += () =>
        {
            hover = null;
            QueueRedraw();
        };
    }

    public void Set(List<(double Ms, double Stars)> values, double songLength, double overallStars)
    {
        sections = values;
        length = Math.Max(1, songLength);
        overall = overallStars;
        top = Math.Max(1, Math.Ceiling(Math.Max(overallStars, values.Count > 0 ? values.Max(value => value.Stars) : 0) + 0.5));
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseMotion motion)
        {
            hover = motion.Position;
            QueueRedraw();
        }
        else if (
            @event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click
            && Seek != null
            && area.HasPoint(click.Position)
        )
        {
            Seek(Math.Clamp((click.Position.X - area.Position.X) / area.Size.X * length, 0, length));
            AcceptEvent();
        }
    }

    public override void _Process(double delta)
    {
        if (Playhead != null && IsVisibleInTree())
            QueueRedraw();
    }

    private Rect2 area => new(left_margin, 6, Size.X - left_margin - 8, Size.Y - bottom_margin - 6);

    private float xAt(double ms) => area.Position.X + (float)(ms / length) * area.Size.X;

    private float yAt(double stars) => area.End.Y - (float)(stars / top) * area.Size.Y;

    // Difficulty colors from easy blue through to purple at the top
    private static Color colorFor(double stars) =>
        stars switch
        {
            < 2 => new Color(0.4f, 0.75f, 1f),
            < 3.5 => new Color(0.4f, 0.95f, 0.55f),
            < 5 => new Color(1f, 0.85f, 0.35f),
            < 6.5 => new Color(1f, 0.55f, 0.3f),
            < 8 => new Color(1f, 0.35f, 0.4f),
            _ => new Color(0.75f, 0.45f, 1f),
        };

    /// <summary>
    /// The line's star rating at a time, between the two nearest sections
    /// </summary>
    private double starsAt(double ms)
    {
        if (sections.Count == 0)
            return 0;

        if (ms <= sections[0].Ms)
            return sections[0].Stars;

        for (int i = 1; i < sections.Count; i++)
        {
            if (ms <= sections[i].Ms)
            {
                var (fromMs, fromStars) = sections[i - 1];
                var (toMs, toStars) = sections[i];
                double t = (ms - fromMs) / Math.Max(1, toMs - fromMs);
                return fromStars + (toStars - fromStars) * t;
            }
        }

        return sections[^1].Stars;
    }

    public override void _Draw()
    {
        var plotArea = area;
        DrawRect(plotArea, new Color(1, 1, 1, 0.03f));

        // Star gridlines and labels
        int step = top > 10 ? 2 : 1;

        for (int stars = 0; stars <= top; stars += step)
        {
            float y = yAt(stars);
            DrawLine(new Vector2(plotArea.Position.X, y), new Vector2(plotArea.End.X, y), new Color(1, 1, 1, stars == 0 ? 0.25f : 0.07f), 1);
            DrawString(S.MEDIUM, new Vector2(4, y + 4), $"{stars}★", HorizontalAlignment.Left, left_margin - 8, 11, new Color(1, 1, 1, 0.45f));
        }

        // Time labels along the bottom
        double interval =
            length > 240000 ? 60000
            : length > 90000 ? 30000
            : 15000;

        for (double ms = 0; ms <= length; ms += interval)
        {
            float x = xAt(ms);
            DrawLine(new Vector2(x, plotArea.End.Y), new Vector2(x, plotArea.End.Y + 4), new Color(1, 1, 1, 0.3f), 1);
            DrawString(
                S.MEDIUM,
                new Vector2(x - 14, Size.Y - 4),
                DifficultyGraph.FormatTime(ms),
                HorizontalAlignment.Left,
                -1,
                11,
                new Color(1, 1, 1, 0.45f)
            );
        }

        // The fail point, under the line
        if (DeathMs >= 0 && DeathMs <= length)
        {
            float x = xAt(DeathMs);
            DrawLine(new Vector2(x, plotArea.Position.Y), new Vector2(x, plotArea.End.Y), new Color(1, 0.85f, 0.3f), 2);
        }

        if (Playhead?.Invoke() is double playhead && playhead <= length)
        {
            float x = xAt(playhead);
            DrawLine(new Vector2(x, plotArea.Position.Y), new Vector2(x, plotArea.End.Y), Colors.White, 2);
        }

        if (sections.Count < 2)
            return;

        // Filled area under the line, colored by difficulty
        for (int i = 0; i < sections.Count - 1; i++)
        {
            var (ms, stars) = sections[i];
            var next = sections[i + 1];
            var color = colorFor(stars);
            Vector2[] quad =
            [
                new(xAt(ms), yAt(stars)),
                new(xAt(next.Ms), yAt(next.Stars)),
                new(xAt(next.Ms), plotArea.End.Y),
                new(xAt(ms), plotArea.End.Y),
            ];
            DrawColoredPolygon(quad, new Color(color, 0.18f));
        }

        var points = sections.Select(section => new Vector2(xAt(section.Ms), yAt(section.Stars))).ToArray();
        var colors = sections.Select(section => colorFor(section.Stars)).ToArray();
        DrawPolylineColors(points, colors, 2, true);

        // Misses as small crosses sitting on the line
        var missColor = new Color(1, 0.3f, 0.35f);

        foreach (double miss in Misses)
        {
            var cross = new Vector2(xAt(miss), yAt(starsAt(miss)));
            DrawLine(cross + new Vector2(-4, -4), cross + new Vector2(4, 4), Colors.Black, 4, true);
            DrawLine(cross + new Vector2(-4, 4), cross + new Vector2(4, -4), Colors.Black, 4, true);
            DrawLine(cross + new Vector2(-4, -4), cross + new Vector2(4, 4), missColor, 2, true);
            DrawLine(cross + new Vector2(-4, 4), cross + new Vector2(4, -4), missColor, 2, true);
        }

        // The map's overall rating for comparison
        float overallY = yAt(overall);
        DrawDashedLine(new Vector2(plotArea.Position.X, overallY), new Vector2(plotArea.End.X, overallY), new Color(1, 1, 1, 0.5f), 1, 6);
        DrawString(
            S.BOLD,
            new Vector2(plotArea.End.X - 120, overallY - 4),
            $"overall {overall:0.00}★",
            HorizontalAlignment.Right,
            116,
            11,
            new Color(1, 1, 1, 0.6f)
        );

        // Readout where the mouse is
        if (hover is Vector2 at && plotArea.HasPoint(at))
        {
            double ms = (at.X - plotArea.Position.X) / plotArea.Size.X * length;
            var nearest = sections.MinBy(section => Math.Abs(section.Ms - ms));
            float x = xAt(nearest.Ms);
            float y = yAt(nearest.Stars);

            DrawLine(new Vector2(x, plotArea.Position.Y), new Vector2(x, plotArea.End.Y), new Color(1, 1, 1, 0.35f), 1);
            DrawCircle(new Vector2(x, y), 4, colorFor(nearest.Stars));

            string text = $"{DifficultyGraph.FormatTime(nearest.Ms)}  ·  {nearest.Stars:0.00}★";
            var size = S.BOLD.GetStringSize(text, HorizontalAlignment.Left, -1, 13);
            var box = new Rect2(
                Mathf.Clamp(x + 10, plotArea.Position.X, plotArea.End.X - size.X - 14),
                Mathf.Max(plotArea.Position.Y, y - size.Y - 18),
                size.X + 14,
                size.Y + 8
            );
            DrawRect(box, new Color(0, 0, 0, 0.85f));
            DrawRect(box, colorFor(nearest.Stars), false, 1);
            DrawString(S.BOLD, box.Position + new Vector2(7, size.Y + 1), text, HorizontalAlignment.Left, -1, 13, colorFor(nearest.Stars));
        }
    }
}
