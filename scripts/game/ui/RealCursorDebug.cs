using Godot;

/// <summary>
/// Debug overlay (Show Real Cursor setting): the real pointer as a crosshair, the game cursor as a ring, a line
/// between them, and the input numbers, to see exactly where cursor desync comes from
/// </summary>
public partial class RealCursorDebug : CanvasLayer
{
    private static readonly Color pointer_color = new(0.2f, 1, 0.4f);
    private static readonly Color cursor_color = new(1, 0.35f, 0.75f);

    private Control canvas;
    private Label info;
    private Vector2 cursorScreen;
    private bool cursorOnScreen;
    private double eventsTimer = 0;
    private int eventsPerSecond = 0;

    public override void _Ready()
    {
        Layer = 90;

        canvas = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += draw;
        AddChild(canvas);

        info = new Label { Position = new Vector2(12, 12), MouseFilter = Control.MouseFilterEnum.Ignore };
        info.AddThemeFontSizeOverride("font_size", 15);
        info.AddThemeConstantOverride("outline_size", 4);
        info.AddThemeColorOverride("font_outline_color", Colors.Black);
        canvas.AddChild(info);
    }

    public override void _Process(double delta)
    {
        var game = Game.Instance;
        var attempt = Game.Attempt;
        bool show = SceneManager.Scene is Game && game != null && attempt != null && attempt.Settings.ShowRealCursor;

        canvas.Visible = show;

        if (!show)
            return;

        // Pointer events per second, to spot input stalling or flooding
        eventsTimer += delta;

        if (eventsTimer >= 1)
        {
            eventsPerSecond = game.DebugPointerEvents;
            game.DebugPointerEvents = 0;
            eventsTimer = 0;
        }

        // Where the game cursor is drawn on screen
        var cursor = game.Runner.GetNodeOrNull<Node3D>("HUD/Grid/Cursor");
        var camera = game.Runner.Camera;
        cursorOnScreen = cursor != null && camera != null && !camera.IsPositionBehind(cursor.GlobalPosition);

        if (cursorOnScreen)
            cursorScreen = camera.UnprojectPosition(cursor.GlobalPosition);

        var settings = attempt.Settings;
        string mode =
            settings.AbsoluteInput ? "absolute"
            : settings.TabletInput ? $"tablet (sensitivity {(settings.OverrideTabletSensitivity ? "on" : "off")})"
            : "relative";
        var center = game.CursorManager.MappingCenter();
        string mapping = settings.TabletInput
            ? $"center {center.X:F0}, {center.Y:F0}  offset {game.DebugPointer.X - center.X:F0}, {game.DebugPointer.Y - center.Y:F0}  {game.CursorManager.PixelsPerUnit():F1} px/unit"
            : "n/a";

        info.Text =
            $"pointer {game.DebugPointer.X:F0}, {game.DebugPointer.Y:F0}   last move {game.DebugRelative.X:F1}, {game.DebugRelative.Y:F1}\n"
            + $"input {mode}   mouse mode {Input.MouseMode}   events/s {eventsPerSecond}\n"
            + $"tablet mapping {mapping}  source {(HyprlandCursor.Available ? "hyprland" : "godot")}\n"
            + $"cursor (grid) {attempt.CursorPosition.X:F3}, {attempt.CursorPosition.Y:F3}   raw {attempt.RawCursorPosition.X:F3}, {attempt.RawCursorPosition.Y:F3}\n"
            + $"viewport {canvas.GetViewportRect().Size}   window {DisplayServer.WindowGetSize()}   driver {DisplayServer.GetName()}";

        canvas.QueueRedraw();
    }

    private void draw()
    {
        var game = Game.Instance;

        if (game == null)
            return;

        var pointer = game.DebugPointer;

        if (cursorOnScreen)
        {
            canvas.DrawLine(pointer, cursorScreen, new Color(1, 1, 1, 0.5f), 2);
            canvas.DrawArc(cursorScreen, 14, 0, Mathf.Tau, 32, cursor_color, 3);
        }

        // Crosshair on the real pointer
        canvas.DrawLine(pointer + new Vector2(-16, 0), pointer + new Vector2(16, 0), pointer_color, 2);
        canvas.DrawLine(pointer + new Vector2(0, -16), pointer + new Vector2(0, 16), pointer_color, 2);
        canvas.DrawCircle(pointer, 3, pointer_color);
    }
}
