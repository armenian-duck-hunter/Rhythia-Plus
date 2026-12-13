using System.Collections.Generic;
using System.Linq;
using Godot;

public partial class Game : BaseScene
{
    [Export]
    public Runner Runner;

    [Export]
    public PauseMenu Menu;

    [Export]
    public PlaytestOverlay PlaytestOverlay;

    [Export]
    public ReplayManager ReplayManager { get; private set; }

    [Export]
    public PlayerInputController PlayerInputController { get; private set; }

    [Export]
    public CursorManager CursorManager { get; private set; }

    [Signal]
    public delegate void StartTempPauseEventHandler(Attempt attempt);

    public static Game Instance;
    public static Attempt Attempt;
    public static bool StartQueued = false;
    private static double fadeoutToggleValue = -1;

    /// <summary>
    /// Most of the grid a single relative input event may move the cursor, in grid units
    /// </summary>
    private const double max_relative_step = 1.0;

    // For the Show Real Cursor debug overlay
    public Vector2 DebugPointer { get; private set; } = Vector2.Zero;
    public Vector2 DebugRelative { get; private set; } = Vector2.Zero;
    public int DebugPointerEvents { get; set; } = 0;

    public override void _Ready()
    {
        base._Ready();

        Instance = this;

        ReplayManager ??= GetNode<ReplayManager>("ReplayManager");
        CursorManager ??= GetNode<CursorManager>("CursorManager");
        PlayerInputController ??= GetNode<PlayerInputController>("PlayerInputController");

        var hud = Runner.GetNode("HUD");
        hud.AddChild(new PerformanceDisplay { Name = "Performance" });
        hud.AddChild(new MatchLeaderboard { Name = "MatchLeaderboard" });
        hud.AddChild(new MatchCountdown { Name = "MatchCountdown" });
        hud.AddChild(new FailTint { Name = "FailTint" });
        AddChild(new SpectatorOverlay());
        AddChild(new OutsideCursor());
        AddChild(new RealCursorDebug());

        if (CursorManager == null)
            Logger.Error("No CursorManager found!");
        if (PlayerInputController == null)
            Logger.Error("No PlayerInputController found!");

        PlayerInputController.OnMouseMove += (relative, absolute) =>
        {
            // Recorded before anything can ignore the event, so the debug overlay shows what really arrived
            DebugPointer = absolute;
            DebugRelative = relative;
            DebugPointerEvents++;

            if (!takesCursorInput())
                return;

            if (Attempt.Settings.AbsoluteInput)
            {
                // Take mouse position difference between center of the viewport
                // This is to make the mouse position the same as relative if it was locked, or confined
                // The event position is in viewport space, so measure the center there too
                Vector2 absolutePosition = absolute - GetViewport().GetVisibleRect().Size / 2;

                // Multiply by 0.582f to make it 1:1 to absolute scale on nightly
                CursorManager.UpdateCursor(absolutePosition * 0.582f);
            }
            else
            {
                if (Attempt.Settings.TabletInput)
                {
                    // On Hyprland the cursor is read from the compositor every frame instead (see _Process), the pen
                    // events XWayland hands us are squeezed
                    if (HyprlandCursor.Available)
                        return;

                    CursorManager.UpdateCursorMapped(absolute);
                    Attempt.DistanceMM += relative.Length() / Attempt.Settings.Sensitivity / 57.5;
                    return;
                }

                // Tablets through XWayland sometimes report one huge bogus jump, at the start of a map or when
                // the pen comes back into range, which throws the cursor into a corner. No real movement crosses
                // this much of the grid in a single input event, so drop it
                double step = relative.Length() * Attempt.Settings.Sensitivity * Attempt.Settings.FoV / 70 / 120;

                if (step > max_relative_step)
                    return;

                CursorManager.UpdateCursor(relative);
            }
            Attempt.DistanceMM += relative.Length() / Attempt.Settings.Sensitivity / 57.5;
        };

        PlayerInputController.OnLeftMouseButton += isPressed => { };

        PlayerInputController.OnTogglePaused += () =>
        {
            // Pausing once the notes have started (and before the last one) disqualifies the play. Multiplayer keeps
            // the map running behind the menu, so opening it there isn't a pause
            if (
                !Attempt.IsReplay
                && !Attempt.Multiplayer
                && !Menu.Shown
                && Runner.ObjectIndicesStart[typeof(Note)] > 0
                && Attempt.Progress < Attempt.Map.Notes[^1].Millisecond
            )
            {
                Attempt.Qualifies = false;
            }

            if (SettingsManager.Shown)
            {
                SettingsMenu.Instance.HideMenu();
            }
            else
            {
                if (Rhythia.TempMode && !PlaytestOverlay.PlaytestInit)
                    return;
                Menu.ShowMenu(!Menu.Shown);
            }
        };

        PlayerInputController.OnToggleReplayViewerVisibility += () =>
        {
            if (Attempt.IsReplay)
            {
                ReplayManager.ShowReplayViewer(Attempt);
            }
        };

        PlayerInputController.OnToggleShowOrthonogalCamera += () =>
        {
            if (Attempt.IsReplay)
            {
                ReplayManager.ShowOrthonogalCamera(Attempt);
            }
        };

        PlayerInputController.OnPauseOrSkipPressed += () =>
        {
            if (Attempt.IsReplay)
            {
                ReplayManager.TogglePause();
            }
            else if (PlaytestOverlay.PlaytestInit == false && Rhythia.TempMode)
            {
                PlaytestOverlay.UpdatePlaytestOverlay(false);
            }
            else
            {
                // Multiplayer votes instead, everyone still playing has to agree so the map stays in sync
                if (Attempt.Multiplayer && Lobby.InRoom)
                {
                    if (Attempt.CanSkip && !Runner.Spectating)
                        Lobby.VoteSkip(Runner.ObjectIndicesStart[typeof(Note)]);

                    return;
                }

                Runner.Skip();

                // Space To Pause
                // if (!Attempt.CanSkip && Attempt.Settings.SpaceToPause)
                // {
                // 	EmitSignal(SignalName.StartTempPause, Attempt);
                // }
            }
        };

        // PlayerInputController.OnPauseOrSkipReleased += () =>
        // {

        // };
        PlayerInputController.OnToggleFade += () =>
        {
            double val;

            if (Attempt.Settings.FadeOut.Value > 0)
            {
                fadeoutToggleValue = Attempt.Settings.FadeOut.Value;
                val = 0;
            }
            else
            {
                val = fadeoutToggleValue == -1 ? 100 : fadeoutToggleValue;
            }

            Attempt.Settings.FadeOut.Value = val;
        };

        PlayerInputController.OnTogglePushback += () => Attempt.Settings.Pushback.Value = !Attempt.Settings.Pushback;
        PlayerInputController.OnRestartPressed += Restart;
        PlayerInputController.OnRegrabCursor += RegrabCursor;
    }

    public override void Load()
    {
        base.Load();

        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);

        MenuCursor.Instance.UpdateVisible(false, false);
        SceneManager.Space?.UpdateState(true);
        SceneManager.Space?.UpdateMap(Attempt.Map);

        var focused = SceneManager.Root.GetViewport().GuiGetFocusOwner();
        focused?.ReleaseFocus();

        Input.MouseMode = gameplayMouseMode();
        Input.UseAccumulatedInput = false;

        Runner.Attempt = Attempt;
        ReplayManager.InitReplayLength();
        ReplayManager.ShowReplayViewer(Runner.Attempt, Runner.Attempt.IsReplay);
        ReplayManager.ShowOrthonogalCamera(Runner.Attempt, Runner.Attempt.IsReplay);

        Menu.HideMenu(true);

        if (Runner.Attempt.IsReplay)
        {
            ReplayManager.CurrentMode = ReplayManager.Mode.PLAYBACK;
        }
        else if (Runner.Attempt.Settings.RecordReplays && !Runner.Attempt.Modifiers.Exists(mod => mod is AutoplayModifier))
        {
            ReplayManager.NewReplay(Runner.Attempt);
            ReplayManager.CurrentMode = ReplayManager.Mode.RECORD;
        }
        else
        {
            ReplayManager.CurrentMode = ReplayManager.Mode.NONE;
        }

        Logger.Log($"Replay Mode: {ReplayManager.CurrentMode}");

        Runner.Play();
        StartQueued = false;

        // Tablet: start the cursor under the pointer rather than in the middle, so it doesn't jump on the first move
        if (Attempt.Settings.TabletInput && !Attempt.IsReplay)
            Callable
                .From(() =>
                {
                    if (!Runner.Playing || Attempt.IsReplay)
                        return;

                    HyprlandCursor.RefreshWindow();
                    lastHyprlandCursor = null;

                    var pointer = HyprlandCursor.Get(GetViewport().GetVisibleRect().Size) ?? GetViewport().GetMousePosition();
                    CursorManager.UpdateCursorMapped(pointer);
                })
                .CallDeferred();

        // Waits at the start until every player has loaded, then counts down together
        if (Attempt.Multiplayer)
            Lobby.MatchLoaded();

        // The same countdown in single player, if it's turned on
        Runner.CountdownEndsAt = !Attempt.Multiplayer && !Attempt.IsReplay && Attempt.Settings.Countdown ? Time.GetTicksMsec() + 3000 : 0;

        if (!Attempt.IsReplay && !MapEditor.Playtesting)
        {
            Stats.Instance.Attempts++;
            Attempt.Map.PlayCount++;
            MapManager.Update(Attempt.Map);

            // The attempt plays a fresh copy of the map, so stamp the one in the map list for sorting by last played
            var listed = MapManager.Maps.FirstOrDefault(map => map.Name == Attempt.Map.Name);

            if (listed != null)
            {
                listed.LastPlayed = Time.GetUnixTimeFromSystem();
                MapManager.Update(listed);
            }
        }

        if (Rhythia.TempMode && !PlaytestOverlay.PlaytestInit)
        {
            PlaytestOverlay.Attempt = Attempt;
            PlaytestOverlay.Runner = Runner;
            PlaytestOverlay.UpdatePlaytestOverlay(true);
        }
    }

    private Input.MouseModeEnum gameplayMouseMode() =>
        Attempt.Settings.AbsoluteInput || Attempt.IsReplay ? Input.MouseModeEnum.Visible
        // Tablet input maps the pointer's position from an anchor, so it can roam freely (hidden, not locked)
        : Attempt.Settings.TabletInput ? Input.MouseModeEnum.Hidden
        : Input.MouseModeEnum.Captured;

    /// <summary>
    /// Release and re-grab the pointer like a fresh map start, for when it doesn't grab properly (e.g. tablets on Linux)
    /// </summary>
    public void RegrabCursor()
    {
        if (!Runner.Playing || Attempt.IsReplay || Menu.Shown)
            return;

        Input.MouseMode = Input.MouseModeEnum.Visible;

        // Drop any overshoot past the edge so the cursor responds right away from where it is
        Attempt.RawCursorPosition = Attempt.CursorPosition;

        GetTree().CreateTimer(0.1).Timeout += () =>
        {
            if (Runner.Playing && !Menu.Shown)
                Input.MouseMode = gameplayMouseMode();
        };

        _ = ToastNotification.Notify("Cursor regrabbed");
    }

    private bool takesCursorInput()
    {
        if (!Runner.Playing || Attempt.IsReplay || Attempt.Modifiers.Exists(mod => mod is AutoplayModifier))
            return false;

        // In multiplayer the map runs on behind the pause menu, and spectators follow someone else's cursor
        return !(Runner.Spectating || (Attempt.Multiplayer && Menu.Shown));
    }

    private Vector2? lastHyprlandCursor = null;

    public override void _Process(double delta)
    {
        // Tablet Input on Hyprland: the game doesn't touch the pen at all, it just puts the cursor wherever the real
        // desktop cursor is (which OpenTabletDriver controls)
        if (Attempt == null || !Attempt.Settings.TabletInput || Attempt.Settings.AbsoluteInput || !HyprlandCursor.Available)
            return;

        if (!takesCursorInput())
            return;

        var pointer = HyprlandCursor.Get(GetViewport().GetVisibleRect().Size);

        if (pointer is not Vector2 position || position == lastHyprlandCursor)
            return;

        if (lastHyprlandCursor is Vector2 last)
            Attempt.DistanceMM += (position - last).Length() / 57.5;

        lastHyprlandCursor = position;
        DebugPointer = position;
        CursorManager.UpdateCursorMapped(position);
    }

    public override void _Notification(int what)
    {
        // The window may have moved or changed monitor while we were away
        if (what == NotificationApplicationFocusIn)
            HyprlandCursor.RefreshWindow();
    }

    public static void Play(
        Map map,
        double speed,
        double startFrom,
        CameraMode cameraMode,
        List<Modifier> mods,
        string[] players = null,
        Replay[] replays = null
    )
    {
        if (StartQueued)
            return;

        StartQueued = true;

        var parsedMap = MapParser.Decode(map.FolderPath, Rhythia.AudioFilePath);
        Attempt = new(parsedMap, speed, startFrom, cameraMode, mods, players, replays);

        SceneManager.Load("res://scenes/game.tscn");
    }

    public void Restart()
    {
        if (Lobby.InRoom)
        {
            _ = ToastNotification.Notify("Can't restart during a multiplayer match", 1);
            return;
        }

        Runner.Fail();
        Runner.Stop(false);

        var oldAttempt = Attempt;
        var map = MapParser.Decode(oldAttempt.Map.FolderPath, Rhythia.AudioFilePath);
        Attempt = new(
            map,
            oldAttempt.Speed,
            oldAttempt.StartFrom,
            oldAttempt.CameraMode,
            oldAttempt.Modifiers,
            oldAttempt.Players,
            oldAttempt.Replays
        );

        SceneManager.ReloadCurrentScene();
    }
}
