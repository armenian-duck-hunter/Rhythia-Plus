using System;
using System.Collections.Generic;
using Godot;

/// <summary>
/// Class containing all gameplay related logic regarding the cursor.
/// </summary>
public partial class CursorManager : Node
{
    [Export]
    private Runner runner;

    [Export]
    private PlayerInputController playerInputController;

    [Export]
    private ReplayManager replayManager;

    [Export]
    private MeshInstance3D cursorMesh;

    [Export]
    private Camera3D camera;

    private SettingsProfile settings;
    private float sensitivity;
    private List<MeshInstance3D> cursors;
    private Transform3D defaultCameraTransform = Transform3D.Identity;

    [Signal]
    public delegate void OnCursorUpdatedEventHandler(Vector2 position);

    public override void _Ready()
    {
        defaultCameraTransform = camera.Transform;

        cursorMesh ??= GetNode<MeshInstance3D>("Cursor");
        playerInputController ??= GetNode<PlayerInputController>("/PlayerInputController");
        replayManager ??= GetNode<ReplayManager>("ReplayManager");
    }

    public override void _EnterTree()
    {
        PointerOutside = false;

        settings = Game.Attempt.IsReplay ? Game.Attempt.Replays[0].Settings : Game.Attempt.Settings;
        cursorMesh.Transform = Transform3D.Identity;
        cursors = [cursorMesh];

        if (defaultCameraTransform != Transform3D.Identity)
        {
            camera.Transform = defaultCameraTransform;
        }

        var parent = cursorMesh.GetParent();

        if (Game.Attempt.IsReplay)
        {
            for (int i = 1; i < Game.Attempt.Replays.Length; i++)
            {
                cursors.Add(cursorMesh.Duplicate() as MeshInstance3D);
                parent.AddChild(cursors[i]);
            }
        }
    }

    public override void _ExitTree()
    {
        if (cursors.Count > 1)
        {
            for (int i = 1; i < cursors.Count; i++)
            {
                cursors[i].QueueFree();
            }

            cursors.RemoveRange(1, cursors.Count - 1);
        }
    }

    public override void _Process(double delta)
    {
        if (!runner.Playing)
            return;

        updateCursorRotation(delta);
    }

    public void ShowCursor(int cursorIndex = 0, bool instant = true)
    {
        if (instant)
        {
            cursors[cursorIndex].Transparency = 1 - (float)(double)settings.CursorOpacity;
        }
        else
        {
            CreateTween().TweenProperty(cursors[cursorIndex], "transparency", 1, 0.5);
        }
    }

    public void HideCursor(int cursorIndex = 0, bool instant = true)
    {
        ShowCursor(cursorIndex, instant);
    }

    public void UpdateCursor(Vector2 inputDelta, int cursorIndex = 0)
    {
        EmitSignalOnCursorUpdated(inputDelta);

        sensitivity = (float)(double)settings.Sensitivity;

        if (settings.AbsoluteInput && !runner.Attempt.IsReplay)
        {
            sensitivity = (float)(double)settings.AbsoluteSensitivity;
        }

        sensitivity *= (float)(double)settings.FoV / 70f;

        if (settings.AbsoluteInput || runner.Attempt.IsReplay)
        {
            repositionAbsolute();
        }

        var attempt = runner.Attempt;

        attempt.CameraMode.Process(attempt, replayManager, camera, cursors[cursorIndex], inputDelta, sensitivity);
    }

    /// <summary>
    /// Screen pixels the drawn cursor moves per grid unit. The camera follows the cursor by the parallax amount, so
    /// that part of the movement doesn't show on screen
    /// </summary>
    public float PixelsPerUnit()
    {
        var grid = cursorMesh.GetParent<Node3D>();
        float projected = (camera.UnprojectPosition(grid.ToGlobal(Vector3.Right)) - camera.UnprojectPosition(grid.ToGlobal(Vector3.Zero))).Length();

        return projected * Math.Max(0.1f, 1 - (float)(double)settings.CameraParallax);
    }

    /// <summary>
    /// Last real pointer position for tablet input, and whether it's past the edge of the play area
    /// </summary>
    public Vector2 PointerPosition { get; private set; }

    public bool PointerOutside { get; private set; }

    /// <summary>
    /// How big the drawn cursor is on screen, in pixels
    /// </summary>
    public float CursorScreenSize()
    {
        var grid = cursorMesh.GetParent<Node3D>();
        float pixels = (camera.UnprojectPosition(grid.ToGlobal(Vector3.Right)) - camera.UnprojectPosition(grid.ToGlobal(Vector3.Zero))).Length();

        return cursorMesh.GetAabb().Size.X * cursorMesh.Scale.X * pixels;
    }

    /// <summary>
    /// Where the pointer has to be for the cursor to sit in the middle of the grid
    /// </summary>
    public Vector2 MappingCenter() => camera.GetViewport().GetVisibleRect().Size / 2;

    /// <summary>
    /// Tablet input, like osu!: the cursor goes straight to where the pointer is on screen, clamped to the play area.
    /// The pointer can roam the whole screen, leaving the area holds the cursor at the edge and coming back puts it
    /// right under the pointer again, so nothing drifts. Override Tablet Sensitivity scales it around the middle,
    /// otherwise it's 1:1 with the real pointer
    /// </summary>
    public void UpdateCursorMapped(Vector2 pointer, int cursorIndex = 0)
    {
        settings ??= runner.Attempt.Settings;

        var offset = pointer - MappingCenter();
        EmitSignalOnCursorUpdated(offset);

        sensitivity = 120f / PixelsPerUnit() * (settings.OverrideTabletSensitivity ? (float)(double)settings.Sensitivity : 1f);

        var target = offset * sensitivity / 120f;
        PointerPosition = pointer;
        PointerOutside = Math.Abs(target.X) > Constants.BOUNDS.X || Math.Abs(target.Y) > Constants.BOUNDS.Y;
        repositionAbsolute();

        var attempt = runner.Attempt;
        attempt.CameraMode.Process(attempt, replayManager, camera, cursors[cursorIndex], offset, sensitivity);
    }

    public void UpdateAutoplayCursor(Vector2 position)
    {
        if (!position.IsFinite())
            return;

        EmitSignalOnCursorUpdated(position);

        var attempt = runner.Attempt;
        position = position.Clamp(-Constants.BOUNDS, Constants.BOUNDS);

        if (attempt.CameraMode is CameraSpin)
        {
            Vector3 target = new(position.X, position.Y, 0);
            Vector3 previousCursor = new(attempt.CursorPosition.X, attempt.CursorPosition.Y, 0);
            var origin = new Vector3(0, 0, 3.5f) + previousCursor * (float)attempt.Settings.CameraParallax;

            var targetRotation = Basis.LookingAt(target - origin, Vector3.Up);
            var targetEuler = targetRotation.GetEuler();
            float pitch = targetEuler.X - camera.Rotation.X;
            float yaw = Mathf.AngleDifference(camera.Rotation.Y, targetEuler.Y);

            var mouseDelta = new Vector2(-yaw, -pitch) * (120f * Mathf.Pi);

            attempt.CameraMode.Process(attempt, replayManager, camera, cursors[0], mouseDelta, 1f);
            return;
        }

        attempt.RawCursorPosition = position;
        attempt.CursorPosition = position;

        Vector3 cursorPosition = new(position.X, position.Y, 0);
        camera.Position = new Vector3(0, 0, 3.76f) + cursorPosition * (float)settings.CameraParallax;
        camera.Rotation = Vector3.Zero;

        cursors[0].Position = cursorPosition;
    }

    // Reset everything to zero so it doesn't have infinite sensitivity
    private void repositionAbsolute()
    {
        camera.Rotation = Vector3.Zero;
        runner.Attempt.RawCursorPosition = Vector2.Zero;
        runner.Attempt.CursorPosition = Vector2.Zero;
    }

    private void updateCursorRotation(double delta) =>
        cursorMesh.RotationDegrees += Vector3.Back * (float)(double)settings.CursorRotation * (float)delta;
}
