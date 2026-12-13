using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// The 3x3 grid in the editor. Shows the notes at the playhead with the next ones fading in, places notes where you
/// click, and lets you select and drag the notes at the playhead. An autoplay cursor shows how the map flows
/// </summary>
public partial class MapEditorGrid(MapEditor editor) : Control
{
    private const double linger = 150;

    private static readonly string[] cell_labels = ["Q", "W", "E", "A", "S", "D", "Z", "X", "C"];

    private Vector2? hover;

    // Dragging notes at the playhead
    private EditorNote dragging;
    private Dictionary<EditorNote, Vector2> dragOriginal = [];
    private Vector2 dragStart;
    private bool dragCommitted;

    public MapEditorGrid()
        : this(null) { }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        MouseExited += () => hover = null;
    }

    // The square area, and the 3x3 board inside it at the grid scale (room around it for notes past the edges)
    private float area => Mathf.Min(Size.X, Size.Y);

    private float side => area * Mathf.Clamp(editor?.Settings.GridScale ?? 1, 0.4f, 1);

    private Vector2 origin => (Size - new Vector2(side, side)) / 2;

    private float cell => side / 3;

    // How far past the middle the visible area reaches, in grid units
    private float reach => area / cell / 2;

    // Grid units (-1.5 to 1.5, Y up) to pixels and back
    private Vector2 toScreen(float x, float y) => origin + new Vector2((x + 1.5f) / 3 * side, (1.5f - y) / 3 * side);

    private Vector2 toGrid(Vector2 position)
    {
        var local = (position - origin) / side * 3;
        return new Vector2(local.X - 1.5f, 1.5f - local.Y);
    }

    private bool quantum => Input.IsKeyPressed(Key.Shift) != editor.Settings.QuantumByDefault;

    private Vector2 placement(Vector2 at) => quantum ? editor.QuantumSnap(at) : MapEditor.CellSnap(at);

    public override void _GuiInput(InputEvent @event)
    {
        if (editor == null)
            return;

        // Clicking back into the map leaves any text field, so the editor's keys work again
        if (@event is InputEventMouseButton { Pressed: true })
            GetViewport().GuiReleaseFocus();

        if (@event is InputEventMouseMotion motion)
        {
            // Dragging is followed in _Input, so it keeps working outside this control
            hover = toGrid(motion.Position);
            return;
        }

        if (@event is not InputEventMouseButton click)
            return;

        var at = toGrid(click.Position);

        if (!click.Pressed)
        {
            if (click.ButtonIndex == MouseButton.Left)
                release();

            return;
        }

        switch (click.ButtonIndex)
        {
            case MouseButton.Left:
                // Inside the box around the selected notes: drag them, wherever they are in the song
                if (!click.CtrlPressed && !click.ShiftPressed && selectionBox() is Rect2 box && box.HasPoint(click.Position))
                {
                    startSelectionDrag(at);
                    break;
                }

                if (Mathf.Abs(at.X) > reach || Mathf.Abs(at.Y) > reach || (!quantum && (Mathf.Abs(at.X) > 1.5f || Mathf.Abs(at.Y) > 1.5f)))
                    return;

                // A note at the playhead under the pointer: select it and start dragging. Otherwise place a note
                if (noteAtPlayhead(at) is EditorNote note)
                {
                    if (click.CtrlPressed)
                    {
                        if (!editor.Selected.Remove(note))
                            editor.Selected.Add(note);
                    }
                    else
                    {
                        if (!editor.Selected.Contains(note))
                        {
                            if (!click.ShiftPressed)
                                editor.Selected.Clear();

                            editor.Selected.Add(note);
                        }

                        startDrag(note, at);
                    }
                }
                else
                {
                    var place = placement(at);
                    editor.PlaceNote(place.X, place.Y);
                }
                break;

            case MouseButton.Right:
                if (noteAtPlayhead(at) is EditorNote remove)
                    editor.RemoveNote(remove);
                break;

            case MouseButton.WheelUp
            or MouseButton.WheelDown:
                int direction = click.ButtonIndex == MouseButton.WheelUp ? 1 : -1;

                // Shift + scroll changes the beat snap, like SSQE
                if (click.ShiftPressed)
                    editor.ChangeSnap(direction);
                else
                    editor.StepBy(direction);
                break;

            default:
                return;
        }

        AcceptEvent();
    }

    /// <summary>
    /// The box around every selected note on the grid, in pixels, or null with nothing selected
    /// </summary>
    private Rect2? selectionBox()
    {
        if (editor.Selected.Count == 0)
            return null;

        float half = cell * 0.85f / 2 + 4;
        Rect2? box = null;

        foreach (var note in editor.Selected)
        {
            var center = toScreen(note.X, note.Y);
            var square = new Rect2(center - new Vector2(half, half), new Vector2(half, half) * 2);
            box = box?.Merge(square) ?? square;
        }

        return box;
    }

    // Drags every selected note, snapping by the one nearest where it was grabbed
    private void startSelectionDrag(Vector2 at)
    {
        dragging = editor.Selected.OrderBy(note => new Vector2(note.X, note.Y).DistanceSquaredTo(at)).First();
        dragStart = at;
        dragCommitted = false;
        dragOriginal = editor.Selected.ToDictionary(selected => selected, selected => new Vector2(selected.X, selected.Y));
    }

    private void startDrag(EditorNote note, Vector2 at)
    {
        int ms = editor.PlacementTime();

        // Drags the selected notes at the playhead together
        dragging = note;
        dragStart = at;
        dragCommitted = false;
        dragOriginal = editor
            .Selected.Where(selected => Math.Abs(selected.Ms - ms) <= editor.Step / 2)
            .ToDictionary(selected => selected, selected => new Vector2(selected.X, selected.Y));

        if (!dragOriginal.ContainsKey(note))
            dragOriginal[note] = new Vector2(note.X, note.Y);
    }

    private void drag(Vector2 at)
    {
        if (dragging == null)
            return;

        // Move by whole cells, or freely (snapped) when placing off the grid
        var target = placement(dragOriginal[dragging] + (at - dragStart));
        var shift = target - dragOriginal[dragging];

        // Keep the whole group on the board: the grabbed note is already clamped, the rest stop at the edge with it
        float limit = quantum ? MapEditor.QUANTUM_LIMIT : 1;
        float minX = dragOriginal.Values.Min(position => position.X);
        float maxX = dragOriginal.Values.Max(position => position.X);
        float minY = dragOriginal.Values.Min(position => position.Y);
        float maxY = dragOriginal.Values.Max(position => position.Y);
        shift = new Vector2(
            Mathf.Clamp(shift.X, Math.Min(0, -limit - minX), Math.Max(0, limit - maxX)),
            Mathf.Clamp(shift.Y, Math.Min(0, -limit - minY), Math.Max(0, limit - maxY))
        );

        if (shift.LengthSquared() < 0.0001f)
            return;

        if (!dragCommitted)
        {
            foreach (var (note, position) in dragOriginal)
                (note.X, note.Y) = (position.X, position.Y);

            editor.Commit();
            dragCommitted = true;
        }

        foreach (var (note, position) in dragOriginal)
        {
            note.X = (float)Math.Round(position.X + shift.X, 4);
            note.Y = (float)Math.Round(position.Y + shift.Y, 4);
        }
    }

    private void release()
    {
        if (dragging != null && dragCommitted)
            editor.SortAndRefresh();

        dragging = null;
    }

    // While dragging, follow the mouse anywhere (even outside this control or the window), and finish the drag even
    // if the button was let go somewhere this control never heard about
    public override void _Input(InputEvent @event)
    {
        if (!(dragging != null))
            return;

        switch (@event)
        {
            case InputEventMouseMotion:
                drag(toGrid(GetLocalMousePosition()));
                break;

            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false }:
                release();
                break;
        }
    }

    public override void _Process(double delta)
    {
        if ((dragging != null) && !Input.IsMouseButtonPressed(MouseButton.Left))
            release();
    }

    /// <summary>
    /// Notes off the side of the board can be drawn outside this control, so clicks there still count when they land
    /// on a note at the playhead or the selection box. Anywhere else outside belongs to the panels around the grid
    /// </summary>
    public override bool _HasPoint(Vector2 point)
    {
        if (new Rect2(Vector2.Zero, Size).HasPoint(point))
            return true;

        if (editor == null || side <= 0)
            return false;

        return noteAtPlayhead(toGrid(point)) != null || (selectionBox() is Rect2 box && box.HasPoint(point));
    }

    private EditorNote noteAtPlayhead(Vector2 at)
    {
        int ms = editor.PlacementTime();
        EditorNote best = null;
        float bestDistance = 0.45f;

        foreach (var note in editor.Notes)
        {
            if (Math.Abs(note.Ms - ms) > editor.Step / 2)
                continue;

            float distance = new Vector2(note.X, note.Y).DistanceTo(at);

            if (distance < bestDistance)
            {
                best = note;
                bestDistance = distance;
            }
        }

        return best;
    }

    public override void _Draw()
    {
        if (editor == null || side <= 0)
            return;

        // Board and cells
        DrawRect(new Rect2(origin, new Vector2(side, side)), new Color(1, 1, 1, 0.03f));

        // Quantum snap lines while placing off the grid, across the whole visible area
        if (quantum && editor.Settings.ShowQuantumGrid && editor.QuantumStep * cell >= 4)
        {
            var lineColor = new Color(0.55f, 0.75f, 1f, 0.12f);
            float top = toScreen(0, reach).Y;
            float bottom = toScreen(0, -reach).Y;
            float left = toScreen(-reach, 0).X;
            float right = toScreen(reach, 0).X;

            foreach (float x in editor.QuantumLines(-reach, reach, true))
                DrawLine(new Vector2(toScreen(x, 0).X, top), new Vector2(toScreen(x, 0).X, bottom), lineColor, 1);

            foreach (float y in editor.QuantumLines(-reach, reach, false))
                DrawLine(new Vector2(left, toScreen(0, y).Y), new Vector2(right, toScreen(0, y).Y), lineColor, 1);
        }

        for (int i = 0; i < 9; i++)
        {
            int column = i % 3;
            int row = i / 3;
            var cellRect = new Rect2(origin + new Vector2(column, row) * cell, new Vector2(cell, cell)).Grow(-3);
            DrawRect(cellRect, new Color(1, 1, 1, 0.025f));
            DrawString(S.BOLD, cellRect.Position + new Vector2(8, 22), cell_labels[i], HorizontalAlignment.Left, -1, 15, new Color(1, 1, 1, 0.12f));
        }

        for (int i = 0; i <= 3; i++)
        {
            float offset = i * cell;
            var color = new Color(1, 1, 1, i is 0 or 3 ? 0.35f : 0.12f);
            DrawLine(origin + new Vector2(offset, 0), origin + new Vector2(offset, side), color, 2);
            DrawLine(origin + new Vector2(0, offset), origin + new Vector2(side, offset), color, 2);
        }

        // Off the grid: the quantum square under the cursor in gray
        if (quantum && dragging == null && hover is Vector2 over && Mathf.Abs(over.X) <= reach && Mathf.Abs(over.Y) <= reach)
        {
            var square = editor.QuantumSnap(over);
            float half = editor.QuantumStep * cell / 2;
            var center = toScreen(square.X, square.Y);
            DrawRect(new Rect2(center - new Vector2(half, half), new Vector2(half, half) * 2), new Color(0.6f, 0.6f, 0.6f, 0.25f));
        }

        // Where a click would place a note
        float limit = quantum ? reach : 1.5f;

        if (dragging == null && hover is Vector2 at && Mathf.Abs(at.X) <= limit && Mathf.Abs(at.Y) <= limit && noteAtPlayhead(at) == null)
        {
            var place = placement(at);
            drawNote(place.X, place.Y, new Color(1, 1, 1, 0.25f), 0.8f, false);
        }

        // Notes: upcoming ones small and faint, the ones at the playhead solid
        var colors = SkinManager.Instance.Skin.NoteColors;
        double now = editor.Playing ? editor.Time : editor.SnapTime(editor.Time);
        double lookAhead = Math.Max(1, editor.Settings.LookAhead);

        for (int i = 0; i < editor.Notes.Count; i++)
        {
            var note = editor.Notes[i];
            double until = note.Ms - now;

            if (until > lookAhead || until < -linger)
                continue;

            var color = colors is { Length: > 0 } ? colors[i % colors.Length] : Colors.White;
            bool current = Math.Abs(until) <= 1;
            float progress = until > 0 ? (float)(until / lookAhead) : (float)(-until / linger);
            float alpha =
                current ? 1
                : until > 0 ? (1 - progress) * 0.55f
                : (1 - progress) * 0.6f;
            float scale = until > 0 ? 0.85f - progress * 0.35f : 0.85f;

            // Static approach: upcoming notes just appear, full size and evenly faint, no growing or fading in
            if (editor.Settings.StaticApproach && !current)
            {
                alpha = until > 0 ? 0.4f : 0.5f;
                scale = 0.85f;
            }
            bool selected = editor.Selected.Contains(note);

            drawNote(note.X, note.Y, new Color(color, alpha), scale, current || selected, selected);
        }

        // Selected notes stay visible wherever they are in the song, with a box that can be dragged
        if (selectionBox() is Rect2 selection)
        {
            foreach (var note in editor.Selected)
            {
                double until = note.Ms - now;

                if (until <= lookAhead && until >= -linger)
                    continue;

                drawNote(note.X, note.Y, new Color(1, 1, 1, 0.45f), 0.85f, false, true);
            }

            DrawRect(selection, new Color(1, 1, 1, 0.06f));
            DrawRect(selection, new Color(1, 1, 1, 0.5f), false, 1.5f);
        }

        if (editor.Settings.AutoplayCursor)
            drawAutoplayCursor(now);
    }

    // Where an autoplay cursor would be: gliding from the previous note to the next one
    private void drawAutoplayCursor(double now)
    {
        var notes = editor.Notes;

        if (notes.Count == 0)
            return;

        int next = notes.FindIndex(note => note.Ms >= now);
        Vector2 position;

        if (next <= 0)
        {
            var note = notes[next < 0 ? notes.Count - 1 : 0];
            position = new Vector2(note.X, note.Y);
        }
        else
        {
            var from = notes[next - 1];
            var to = notes[next];
            float t = to.Ms == from.Ms ? 1 : (float)((now - from.Ms) / (to.Ms - from.Ms));
            t = t * t * (3 - 2 * t);
            position = new Vector2(from.X, from.Y).Lerp(new Vector2(to.X, to.Y), t);
        }

        var center = toScreen(position.X, position.Y);
        // A small fixed-size dot, independent of the grid scale and the game's cursor size setting
        DrawCircle(center, 5, new Color(1, 1, 1, 0.9f));
        DrawArc(center, 5, 0, Mathf.Tau, 24, new Color(0, 0, 0, 0.5f), 1.5f);
    }

    private void drawNote(float x, float y, Color color, float scale, bool solid, bool selected = false)
    {
        var center = toScreen(x, y);
        float size = cell * scale;
        var rect = new Rect2(center - new Vector2(size, size) / 2, new Vector2(size, size));
        var box = new StyleBoxFlat
        {
            BgColor = solid ? new Color(color, color.A * 0.35f) : new Color(0, 0, 0, 0),
            BorderColor = color,
            CornerDetail = 6,
        };
        box.SetBorderWidthAll(Mathf.Max(2, (int)(size * 0.09f)));
        box.SetCornerRadiusAll((int)(size * 0.22f));
        DrawStyleBox(box, rect);

        if (selected)
            DrawRect(rect.Grow(5), Colors.White, false, 2);
    }
}
