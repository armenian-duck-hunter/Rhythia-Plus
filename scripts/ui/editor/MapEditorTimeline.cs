using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// The editor's timeline: an overview of the whole song on top, then bookmarks and timing points, then a zoomable
/// strip around the playhead with the waveform, beat lines and the notes in three rows (top, middle, bottom of the
/// grid). Click to seek, click notes to select them, drag selected notes or timing points to move them, Shift + drag
/// to select a range
/// </summary>
public partial class MapEditorTimeline(MapEditor editor) : Control
{
    private const float overview_height = 16;
    private const float markers_height = 18;
    private const float marker_width = 16;

    private double pixelsPerMs = 0.3;

    // What a drag is doing
    private enum DragMode
    {
        None,
        Pan,
        Overview,
        MoveNotes,
        MoveTiming,
        Range,
    }

    private DragMode mode;
    private Vector2 pressPosition;
    private bool pressMoved;

    // Panning: the song moves with the cursor, like grabbing it
    private double panStartTime;

    // Moving notes: the grabbed note snaps to the beat lines and the rest keep their spacing to it
    private EditorNote anchor;
    private double dragStartMs;
    private Dictionary<EditorNote, int> dragOriginal = [];
    private bool dragCommitted;

    private TimingPoint draggedTiming;

    // Range selection (right drag, or Shift + left drag), and the highlight it leaves behind
    private double rangeFrom;
    private double rangeTo;
    private bool rangeAdd;
    private double? highlightFrom;
    private double? highlightTo;

    public MapEditorTimeline()
        : this(null) { }

    // Where the mouse is over the timeline, for hover names on the overview
    private Vector2? hover;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        ClipContents = true;
        MouseExited += () => hover = null;
    }

    private float playheadX => Size.X / 2;

    private float markersTop => overview_height + 4;

    private Rect2 strip => new(0, markersTop + markers_height + 2, Size.X, Size.Y - markersTop - markers_height - 2);

    private double msAt(float x) => editor.Time + (x - playheadX) / pixelsPerMs;

    private float xAt(double ms) => playheadX + (float)((ms - editor.Time) * pixelsPerMs);

    // Notes sit in a row by height on the grid: top, middle, bottom
    private float yAt(float gridY)
    {
        float row = Mathf.Clamp((1 - gridY) / 2, 0, 1);
        return strip.Position.Y + 14 + row * (strip.Size.Y - 34);
    }

    // Notes are small squares in their row
    private Rect2 markerRect(EditorNote note)
    {
        float side = Mathf.Min((strip.Size.Y - 34) / 3 * 0.75f, 16);
        return new Rect2(xAt(note.Ms) - side / 2, yAt(note.Y) - side / 2, side, side);
    }

    private bool inMarkerRow(Vector2 position) => position.Y >= markersTop && position.Y < markersTop + markers_height;

    public override void _GuiInput(InputEvent @event)
    {
        if (editor == null)
            return;

        // Clicking back into the map leaves any text field, so the editor's keys work again
        if (@event is InputEventMouseButton { Pressed: true })
            GetViewport().GuiReleaseFocus();

        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown, Pressed: true } wheel:
                int direction = wheel.ButtonIndex == MouseButton.WheelUp ? 1 : -1;

                // Ctrl zooms, Shift changes the beat snap (like SSQE), otherwise it moves along the song
                if (wheel.CtrlPressed)
                    pixelsPerMs = Math.Clamp(pixelsPerMs * (direction > 0 ? 1.15 : 1 / 1.15), 0.01, 5);
                else if (wheel.ShiftPressed)
                    editor.ChangeSnap(direction);
                else
                    editor.StepBy(direction);

                AcceptEvent();
                break;

            case InputEventMouseButton { ButtonIndex: MouseButton.Right } right:
                if (right.Pressed)
                    pressRight(right);
                else
                    release();

                AcceptEvent();
                break;

            case InputEventMouseButton { ButtonIndex: MouseButton.Left } click:
                if (click.Pressed)
                    press(click);
                else
                    release();

                AcceptEvent();
                break;

            case InputEventMouseMotion motion:
                // Dragging is followed in _Input, so it keeps working outside the timeline
                hover = motion.Position;
                break;
        }
    }

    // While dragging, follow the mouse anywhere (even outside this control or the window), and finish the drag even
    // if the button was let go somewhere this control never heard about
    public override void _Input(InputEvent @event)
    {
        if (!(mode != DragMode.None))
            return;

        switch (@event)
        {
            case InputEventMouseMotion:
                drag(GetLocalMousePosition());
                break;

            case InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right, Pressed: false }:
                release();
                break;
        }
    }

    public override void _Process(double delta)
    {
        if (mode != DragMode.None && !Input.IsMouseButtonPressed(MouseButton.Left) && !Input.IsMouseButtonPressed(MouseButton.Right))
            release();
    }

    private TimingPoint timingAt(float x) => editor.TimingPoints.LastOrDefault(point => Math.Abs(xAt(point.Ms) - x) <= 6);

    private Bookmark bookmarkAt(float x) =>
        editor.Bookmarks.LastOrDefault(mark => x >= xAt(mark.Start) - 4 && x <= Math.Max(xAt(mark.End), xAt(mark.Start) + 60));

    private bool highlightActive => highlightFrom.HasValue && editor.Selected.Count > 0;

    private bool inHighlight(Vector2 position)
    {
        if (!highlightActive || !strip.HasPoint(position))
            return false;

        double ms = msAt(position.X);
        return ms >= highlightFrom.Value - 1 && ms <= highlightTo.Value + 1;
    }

    private void pressRight(InputEventMouseButton click)
    {
        var position = click.Position;

        // In the marker row: bookmarks jump to their end, timing points get removed
        if (inMarkerRow(position))
        {
            if (bookmarkAt(position.X) is Bookmark mark)
                editor.Seek(mark.End);
            else if (timingAt(position.X) is TimingPoint point)
                editor.RemoveTimingPoint(point);

            return;
        }

        if (position.Y < markersTop)
            return;

        // Right drag selects the notes in the area dragged over
        startRange(position, click.CtrlPressed);
    }

    private void startRange(Vector2 position, bool add)
    {
        mode = DragMode.Range;
        rangeAdd = add;
        rangeFrom = rangeTo = msAt(position.X);
        pressPosition = position;
    }

    private void press(InputEventMouseButton click)
    {
        var position = click.Position;
        pressPosition = position;
        pressMoved = false;

        // The overview jumps anywhere in the song
        if (position.Y < markersTop)
        {
            editor.Seek(position.X / Mathf.Max(1, Size.X) * editor.Length);
            mode = DragMode.Overview;
            return;
        }

        // Timing point markers can be dragged, bookmarks jump to their start
        if (inMarkerRow(position))
        {
            if (timingAt(position.X) is TimingPoint point)
            {
                draggedTiming = point;
                mode = DragMode.MoveTiming;
                return;
            }

            if (bookmarkAt(position.X) is Bookmark mark)
            {
                editor.Seek(mark.Start);
                return;
            }
        }

        var hit = editor.Notes.LastOrDefault(note => markerRect(note).Grow(3).HasPoint(position));

        if (hit == null)
        {
            // Grabbing the highlight moves the selection, snapping by the selected note nearest the cursor
            if (inHighlight(position))
            {
                double at = msAt(position.X);
                startMove(editor.Selected.OrderBy(note => Math.Abs(note.Ms - at)).First(), position);
                return;
            }

            // Shift + drag also selects a range
            if (click.ShiftPressed)
            {
                startRange(position, click.CtrlPressed);
                return;
            }

            // Otherwise grab the timeline and drag it
            mode = DragMode.Pan;
            panStartTime = editor.Time;
            return;
        }

        if (click.CtrlPressed)
        {
            if (!editor.Selected.Remove(hit))
                editor.Selected.Add(hit);

            clearHighlight();
            return;
        }

        if (!editor.Selected.Contains(hit))
        {
            if (!click.ShiftPressed)
                editor.Selected.Clear();

            editor.Selected.Add(hit);
            clearHighlight();
        }

        startMove(hit, position);
    }

    private void startMove(EditorNote grabbed, Vector2 position)
    {
        mode = DragMode.MoveNotes;
        anchor = grabbed;
        dragCommitted = false;
        dragStartMs = msAt(position.X);
        dragOriginal = editor.Selected.ToDictionary(note => note, note => note.Ms);
    }

    private void clearHighlight()
    {
        highlightFrom = null;
        highlightTo = null;
    }

    private void drag(Vector2 position)
    {
        if (position.DistanceTo(pressPosition) > 3)
            pressMoved = true;

        switch (mode)
        {
            case DragMode.Overview:
                editor.Seek(Mathf.Clamp(position.X / Mathf.Max(1, Size.X), 0, 1) * editor.Length);
                break;

            case DragMode.Pan:
                // The song moves with the cursor: drag right to go back, left to go forward
                editor.Seek(panStartTime - (position.X - pressPosition.X) / pixelsPerMs);
                break;

            case DragMode.Range:
                rangeTo = msAt(position.X);
                break;

            case DragMode.MoveTiming:
                // Snaps to notes nearby, otherwise to whole milliseconds
                double ms = msAt(position.X);
                var nearNote = editor.Notes.FirstOrDefault(note => Math.Abs(xAt(note.Ms) - position.X) <= 5);
                draggedTiming.Ms = Math.Round(nearNote?.Ms ?? ms);
                editor.Dirty = true;
                break;

            case DragMode.MoveNotes:
                // The grabbed note lands on a beat snap line, everything else keeps its offset to it
                int grabbedFrom = dragOriginal[anchor];
                int target = (int)Math.Round(editor.SnapTime(grabbedFrom + msAt(position.X) - dragStartMs));
                int shift = target - grabbedFrom;

                if (shift != 0 && !dragCommitted)
                {
                    // Undo goes back to before the move
                    foreach (var (note, original) in dragOriginal)
                        note.Ms = original;

                    editor.Commit();
                    dragCommitted = true;
                }

                if (!dragCommitted)
                    return;

                int applied = Math.Max(shift, -dragOriginal.Values.Min());

                foreach (var (note, original) in dragOriginal)
                    note.Ms = original + applied;

                if (highlightFrom.HasValue)
                {
                    highlightFrom = dragOriginal.Values.Min() + applied;
                    highlightTo = dragOriginal.Values.Max() + applied;
                }
                break;
        }
    }

    private void release()
    {
        switch (mode)
        {
            case DragMode.Pan when !pressMoved:
                // A plain click on empty space: deselect and move the playhead there
                editor.Selected.Clear();
                clearHighlight();
                editor.Seek(editor.SnapTime(msAt(pressPosition.X)));
                break;

            case DragMode.MoveNotes when dragCommitted:
                editor.SortAndRefresh();
                break;

            case DragMode.MoveTiming:
                editor.SortTimingPoints();
                editor.RefreshTiming();
                break;

            case DragMode.Range:
                editor.SelectRange(rangeFrom, rangeTo, rangeAdd);

                // Leaves a highlight over the selected notes that can be dragged
                if (editor.Selected.Count > 0)
                {
                    highlightFrom = editor.Selected.Min(note => note.Ms);
                    highlightTo = editor.Selected.Max(note => note.Ms);
                }
                else
                {
                    clearHighlight();
                }
                break;
        }

        mode = DragMode.None;
        draggedTiming = null;
        anchor = null;
    }

    public override void _Draw()
    {
        if (editor == null || Size.X <= 0)
            return;

        drawOverview();
        drawMarkers();

        DrawRect(strip, new Color(1, 1, 1, 0.03f));

        if (editor.Settings.ShowWaveform)
            drawWaveform();

        drawBeatLines();

        // Row guides
        for (int row = 0; row < 3; row++)
        {
            float y = yAt(1 - row);
            DrawLine(new Vector2(0, y), new Vector2(Size.X, y), new Color(1, 1, 1, 0.05f), 1);
        }

        var colors = SkinManager.Instance.Skin.NoteColors;
        double left = msAt(-marker_width);
        double right = msAt(Size.X + marker_width);

        for (int i = 0; i < editor.Notes.Count; i++)
        {
            var note = editor.Notes[i];

            if (note.Ms < left || note.Ms > right)
                continue;

            var color = colors is { Length: > 0 } ? colors[i % colors.Length] : Colors.White;
            var rect = markerRect(note);
            DrawRect(rect, color);

            if (editor.Selected.Contains(note))
                DrawRect(rect.Grow(2), Colors.White, false, 2);
        }

        // The highlight left by a range selection, then the range being dragged
        if (highlightActive && mode != DragMode.Range)
        {
            float from = xAt(highlightFrom.Value) - marker_width;
            float to = xAt(highlightTo.Value) + marker_width;
            DrawRect(new Rect2(from, strip.Position.Y, to - from, strip.Size.Y), new Color(S.BLUE, 0.1f));
            DrawRect(new Rect2(from, strip.Position.Y, to - from, strip.Size.Y), new Color(S.BLUE, 0.45f), false, 1);
        }

        if (mode == DragMode.Range)
        {
            float from = xAt(Math.Min(rangeFrom, rangeTo));
            float to = xAt(Math.Max(rangeFrom, rangeTo));
            DrawRect(new Rect2(from, strip.Position.Y, to - from, strip.Size.Y), new Color(S.BLUE, 0.15f));
            DrawRect(new Rect2(from, strip.Position.Y, to - from, strip.Size.Y), new Color(S.BLUE, 0.6f), false, 1);
        }

        // Other mappers' playheads and selections on the strip, labelled with their names
        if (editor.Collab is { Active: true } session)
        {
            foreach (var player in session.Players.Values)
            {
                if (session.IsLocal(player.Peer))
                    continue;

                if (player.SelectionFrom >= 0)
                {
                    float from = xAt(player.SelectionFrom) - marker_width / 2;
                    float to = xAt(player.SelectionTo) + marker_width / 2;
                    DrawRect(new Rect2(from, strip.Position.Y, to - from, strip.Size.Y), new Color(player.Color, 0.08f));
                    DrawRect(new Rect2(from, strip.Position.Y, to - from, strip.Size.Y), new Color(player.Color, 0.5f), false, 1);
                }

                float x = xAt(player.Time);

                if (x >= 0 && x <= Size.X)
                {
                    DrawLine(new Vector2(x, markersTop), new Vector2(x, Size.Y), new Color(player.Color, 0.7f), 1);
                    DrawString(S.BOLD, new Vector2(x + 4, strip.Position.Y + 26), player.Name, HorizontalAlignment.Left, -1, 11, player.Color);
                }
            }
        }

        // Playhead
        DrawLine(new Vector2(playheadX, markersTop), new Vector2(playheadX, Size.Y), S.ACCENT.Lightened(0.2f), 2);
        DrawString(
            S.MEDIUM,
            new Vector2(playheadX + 6, Size.Y - 6),
            MapEditor.FormatTime(editor.Time),
            HorizontalAlignment.Left,
            -1,
            12,
            new Color(1, 1, 1, 0.7f)
        );
    }

    private void drawOverview()
    {
        DrawRect(new Rect2(0, 0, Size.X, overview_height), new Color(1, 1, 1, 0.05f));

        if (editor.Length <= 0)
            return;

        // Bookmarks, note density, the visible window and the playhead
        foreach (var mark in editor.Bookmarks)
        {
            float from = (float)(mark.Start / editor.Length * Size.X);
            float to = Mathf.Max(from + 2, (float)(mark.End / editor.Length * Size.X));
            DrawRect(new Rect2(from, 0, to - from, overview_height), new Color(S.YELLOW, 0.25f));
        }

        int lastX = -1;

        foreach (var note in editor.Notes)
        {
            int x = (int)(note.Ms / editor.Length * Size.X);

            if (x == lastX)
                continue;

            lastX = x;
            DrawLine(new Vector2(x, 3), new Vector2(x, overview_height - 3), new Color(1, 1, 1, 0.3f), 1);
        }

        float windowStart = (float)(msAt(0) / editor.Length * Size.X);
        float windowEnd = (float)(msAt(Size.X) / editor.Length * Size.X);
        DrawRect(new Rect2(windowStart, 0, windowEnd - windowStart, overview_height), new Color(1, 1, 1, 0.08f));

        // Other mappers in the session: their selection as a colored band, their playhead as a tick
        if (editor.Collab is { Active: true } collab)
        {
            foreach (var player in collab.Players.Values)
            {
                if (collab.IsLocal(player.Peer))
                    continue;

                if (player.SelectionFrom >= 0)
                {
                    float from = (float)(player.SelectionFrom / editor.Length * Size.X);
                    float to = Mathf.Max(from + 3, (float)(player.SelectionTo / editor.Length * Size.X));
                    DrawRect(new Rect2(from, 0, to - from, overview_height), new Color(player.Color, 0.55f));
                }

                float theirX = (float)(player.Time / editor.Length * Size.X);
                DrawLine(new Vector2(theirX, 0), new Vector2(theirX, overview_height), player.Color, 2);
            }
        }

        float playX = (float)(editor.Time / editor.Length * Size.X);
        DrawLine(new Vector2(playX, 0), new Vector2(playX, overview_height), S.ACCENT.Lightened(0.2f), 2);

        drawHoverName();
    }

    // Hovering another mapper's band or playhead on the overview shows who it is
    private void drawHoverName()
    {
        if (hover is not Vector2 at || at.Y > overview_height + 2 || editor.Collab is not { Active: true } collab)
            return;

        foreach (var player in collab.Players.Values)
        {
            if (collab.IsLocal(player.Peer))
                continue;

            float tick = (float)(player.Time / editor.Length * Size.X);
            bool overTick = Math.Abs(at.X - tick) <= 4;
            bool overBand = false;

            if (player.SelectionFrom >= 0)
            {
                float from = (float)(player.SelectionFrom / editor.Length * Size.X);
                float to = Mathf.Max(from + 3, (float)(player.SelectionTo / editor.Length * Size.X));
                overBand = at.X >= from - 2 && at.X <= to + 2;
            }

            if (!overTick && !overBand)
                continue;

            var size = S.BOLD.GetStringSize(player.Name, HorizontalAlignment.Left, -1, 12);
            var box = new Rect2(Mathf.Clamp(at.X + 8, 0, Size.X - size.X - 12), overview_height + 2, size.X + 12, size.Y + 6);
            DrawRect(box, new Color(0, 0, 0, 0.85f));
            DrawRect(box, player.Color, false, 1);
            DrawString(S.BOLD, box.Position + new Vector2(6, size.Y), player.Name, HorizontalAlignment.Left, -1, 12, player.Color);
            return;
        }
    }

    // Bookmarks as labelled bars, timing points as orange flags with their BPM
    private void drawMarkers()
    {
        var row = new Rect2(0, markersTop, Size.X, markers_height);
        DrawRect(row, new Color(1, 1, 1, 0.025f));

        foreach (var mark in editor.Bookmarks)
        {
            float from = xAt(mark.Start);
            float to = Mathf.Max(from + 60, xAt(mark.End));

            if (to < 0 || from > Size.X)
                continue;

            DrawRect(new Rect2(from, markersTop + 2, to - from, markers_height - 4), new Color(S.YELLOW, 0.22f));
            DrawString(S.MEDIUM, new Vector2(from + 4, markersTop + 13), mark.Name, HorizontalAlignment.Left, to - from - 6, 11, S.YELLOW);
        }

        foreach (var point in editor.TimingPoints)
        {
            float x = xAt(point.Ms);

            if (x < -80 || x > Size.X)
                continue;

            var color = point == draggedTiming ? Colors.White : S.GOLD;
            DrawLine(new Vector2(x, markersTop), new Vector2(x, Size.Y), new Color(color, 0.5f), 2);
            DrawRect(new Rect2(x, markersTop + 1, 4, markers_height - 2), color);
            DrawString(S.BOLD, new Vector2(x + 7, markersTop + 13), $"{point.Bpm:0.##}", HorizontalAlignment.Left, -1, 11, color);
        }
    }

    // A thin line tracing the song's loudness above the middle, mirrored below it, like SSQE
    private void drawWaveform()
    {
        if (!editor.Waveform.Ready)
            return;

        float middle = strip.Position.Y + strip.Size.Y / 2;
        float height = strip.Size.Y / 2 - 4;
        double msPerPixel = 1 / pixelsPerMs;
        var color = new Color(0.55f, 0.75f, 1f, 0.45f);

        var top = new List<Vector2>();
        var bottom = new List<Vector2>();

        void flush()
        {
            if (top.Count > 1)
            {
                DrawPolyline([.. top], color, 1, true);
                DrawPolyline([.. bottom], color, 1, true);
            }

            top.Clear();
            bottom.Clear();
        }

        // Sampled at fixed points in the song (not fixed pixels), so the line moves with the music instead of
        // shimmering as it scrolls by fractions of a pixel
        long first = (long)Math.Floor(msAt(0) / msPerPixel) - 1;
        long last = (long)Math.Ceiling(msAt(Size.X) / msPerPixel) + 1;

        for (long k = first; k <= last; k++)
        {
            double from = k * msPerPixel;

            // Breaks before the song starts and after it ends
            if (from < 0 || from > editor.Length)
            {
                flush();
                continue;
            }

            float x = xAt(from);
            float extent = editor.Waveform.PeakBetween(from, from + msPerPixel) * height;
            top.Add(new Vector2(x, middle - extent));
            bottom.Add(new Vector2(x, middle + extent));
        }

        flush();
    }

    // Colors for beat subdivisions by what fraction of a beat they fall on, like osu!: halves red, thirds purple,
    // quarters blue, sixths pink, eighths yellow, anything finer grey
    private static Color subdivisionColor(long index, int perBeat)
    {
        long within = ((index % perBeat) + perBeat) % perBeat;
        long divisor = perBeat / gcd(within, perBeat);

        return divisor switch
        {
            2 => new Color(1f, 0.35f, 0.35f),
            3 => new Color(0.75f, 0.45f, 1f),
            4 => new Color(0.4f, 0.65f, 1f),
            6 => new Color(1f, 0.5f, 0.85f),
            8 => new Color(1f, 0.85f, 0.35f),
            _ => new Color(0.6f, 0.6f, 0.6f),
        };
    }

    private static long gcd(long a, long b) => b == 0 ? Math.Max(1, a) : gcd(b, a % b);

    private void drawBeatLines()
    {
        double left = msAt(0);
        double right = msAt(Size.X);
        var points = editor.TimingPoints;
        // The strip's edges, with a few pixels left outside them so bigger divisions can stick out past them like in
        // SSQE: bars the furthest, beats a little, subdivisions not at all
        float stripTop = strip.Position.Y;
        float stripBottom = Size.Y - 6;

        // Each timing point draws its own lines until the next one starts
        for (int p = 0; p < points.Count; p++)
        {
            var point = points[p];
            double sectionStart = p == 0 ? double.NegativeInfinity : point.Ms;
            double sectionEnd = p + 1 < points.Count ? points[p + 1].Ms : double.PositiveInfinity;

            if (sectionEnd < left || sectionStart > right)
                continue;

            double beat = 60000.0 / point.Bpm;
            double step = beat / editor.Snap;

            // Too dense to read: fall back to whole beats, then to whole bars
            bool subdivisions = step * pixelsPerMs >= 6;
            bool beats = beat * pixelsPerMs >= 6;
            double lineStep =
                subdivisions ? step
                : beats ? beat
                : beat * 4;
            int perBeat = subdivisions ? editor.Snap : 1;
            int perMeasure = beats || subdivisions ? perBeat * 4 : 1;

            if (lineStep * pixelsPerMs < 2)
                continue;

            double from = Math.Max(left, sectionStart);
            double to = Math.Min(right, sectionEnd - 0.5);
            long first = (long)Math.Ceiling((from - point.Ms) / lineStep);
            long last = (long)Math.Floor((to - point.Ms) / lineStep);

            for (long k = first; k <= last; k++)
            {
                double ms = point.Ms + k * lineStep;

                if (ms < 0)
                    continue;

                float x = xAt(ms);
                bool measure = k % perMeasure == 0;
                bool isBeat = measure || (beats && k % perBeat == 0);

                if (measure)
                {
                    // Bar line: bold, full height, with its bar number
                    long bar = (long)Math.Floor((double)k / perMeasure) + 1;
                    DrawLine(new Vector2(x, stripTop - 8), new Vector2(x, stripBottom + 6), new Color(1, 1, 1, 0.6f), 2);
                    DrawLine(new Vector2(x, stripTop - 8), new Vector2(x, stripTop + 4), Colors.White, 2);
                    DrawLine(new Vector2(x, stripBottom - 4), new Vector2(x, stripBottom + 6), Colors.White, 2);
                    DrawString(
                        S.BOLD,
                        new Vector2(x + 4, stripTop + 12),
                        bar.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        HorizontalAlignment.Left,
                        -1,
                        11,
                        new Color(1, 1, 1, 0.75f)
                    );
                }
                else if (isBeat)
                {
                    // Beat: a light line with clear ticks at both edges
                    DrawLine(new Vector2(x, stripTop), new Vector2(x, stripBottom), new Color(1, 1, 1, 0.16f), 1);
                    DrawLine(new Vector2(x, stripTop - 4), new Vector2(x, stripTop + 8), new Color(1, 1, 1, 0.8f), 2);
                    DrawLine(new Vector2(x, stripBottom - 8), new Vector2(x, stripBottom + 3), new Color(1, 1, 1, 0.8f), 2);
                }
                else
                {
                    // Subdivision: short colored ticks, plus a faint guide line
                    var color = subdivisionColor(k, perBeat);
                    DrawLine(new Vector2(x, stripTop), new Vector2(x, stripBottom), new Color(color, 0.08f), 1);
                    DrawLine(new Vector2(x, stripTop), new Vector2(x, stripTop + 6), new Color(color, 0.9f), 2);
                    DrawLine(new Vector2(x, stripBottom - 6), new Vector2(x, stripBottom), new Color(color, 0.9f), 2);
                }
            }
        }
    }
}
