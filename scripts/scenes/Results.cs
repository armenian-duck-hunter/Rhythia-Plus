using System;
using System.Collections.Generic;
using Godot;
using S = MultiplayerStyle;

public partial class Results : BaseScene
{
    private SettingsProfile settings;

    private static Panel footer;
    private static Panel holder;
    private static TextureRect cover;

    public static double LastFrame = 0;
    public static Vector2 MousePosition = Vector2.Zero;

    public override void _Ready()
    {
        base._Ready();

        settings = SettingsManager.Instance.Settings;

        footer = GetNode<Panel>("Footer");
        holder = GetNode<Panel>("Holder");
        cover = GetNode<TextureRect>("Cover");

        // stops menu music after going to results scene
        SoundManager.MenuMusic?.Stop();

        Input.MouseMode = settings.UseCursorInMenus ? Input.MouseModeEnum.Hidden : Input.MouseModeEnum.Visible;
        MenuCursor.Instance.Visible = settings.UseCursorInMenus;

        var attempt = Game.Attempt;

        buildLayout(attempt);

        bool hasCover = false;

        if (attempt.Map.CoverBuffer != null)
        {
            Image img = Util.Misc.LoadImageFromBuffer(attempt.Map.CoverBuffer);
            if (img != null)
            {
                cover.Texture = ImageTexture.CreateFromImage(img);
                GetNode<TextureRect>("CoverBackground").Texture = cover.Texture;
                hasCover = true;
            }
        }

        // Without a cover the menu's space shows through instead of a flat background
        GetNode<CanvasItem>("Background").Visible = hasCover;
        GetNode<CanvasItem>("CoverBackground").Visible = hasCover;
        cover.Visible = hasCover;

        // if (SettingsManager.Instance.Settings.AutoplayJukebox.Value && LegacyRunner.CurrentAttempt.Map.AudioBuffer != null)

        if (attempt.Map.AudioBuffer != null)
        {
            if (!SoundManager.Song.Playing)
            {
                SoundManager.Song.Play();
            }
        }

        SoundManager.Song.PitchScale = (float)attempt.Speed;

        if (!attempt.Map.Ephemeral)
        {
            // SoundManager.JukeboxIndex = SoundManager.JukeboxQueueInverse[attempt.Map.ID];
        }

        Button replayButton = footer.GetNode<Button>("Replay");

        foreach (string name in new[] { "Back", "Play", "Replay" })
        {
            var button = footer.GetNode<Button>(name);
            button.Flat = false;
            button.AddThemeFontOverride("font", S.BOLD);
            button.AddThemeFontSizeOverride("font_size", 18);
            S.Colorize(button, name == "Play" ? S.ACCENT : Colors.White);
        }

        footer.GetNode<Button>("Back").Pressed += Stop;
        footer.GetNode<Button>("Play").Pressed += Replay;
        replayButton.Visible = !attempt.Map.Ephemeral;

        if (!FileAccess.FileExists(attempt.ReplayPath) && !attempt.IsReplay)
        {
            // This can be multiple reasons, so I am just going to disable the notification
            // _ = ToastNotification.Notify("Replay desync detected! Sum didn't match notes hit", 2);
            replayButton.Visible = false;
        }

        replayButton.Pressed += () =>
        {
            string path;

            if (attempt.IsReplay)
            {
                path = $"{Constants.USER_FOLDER}/replays/{attempt.Replays[0].ID}.phxr";
            }
            else
            {
                path = attempt.ReplayPath;
            }

            if (FileAccess.FileExists(path))
            {
                Replay replay = new(path);
                SoundManager.Song.Stop();

                Game.Play(MapParser.Decode(replay.MapFilePath), replay.Speed, replay.StartFrom, replay.CameraMode, replay.Modifiers, null, [replay]);
            }
        };
    }

    private Control content;

    /// <summary>
    /// The results, laid out like the other menus: see-through black cards with the stats, and the map's difficulty
    /// graph with your misses at the bottom
    /// </summary>
    private void buildLayout(Attempt attempt)
    {
        // The scene's own labels and hit graph are replaced by this layout
        foreach (var child in holder.GetChildren())
        {
            if (child is CanvasItem item)
                item.Visible = false;
        }

        content = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        holder.AddChild(content);
        holder.Resized += updateLayout;

        var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", 32);
        margin.AddThemeConstantOverride("margin_right", 32);
        margin.AddThemeConstantOverride("margin_top", 20);
        margin.AddThemeConstantOverride("margin_bottom", 20);
        content.AddChild(margin);

        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 12);
        margin.AddChild(column);

        var map = attempt.Map;
        double stars = attempt.StarsAtSpeed;

        // Header: title, status, map info, speed and modifiers
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 16);
        column.AddChild(header);

        var titles = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        titles.AddThemeConstantOverride("separation", 2);
        header.AddChild(titles);

        var title = S.Label((attempt.IsReplay && !attempt.FromScore ? "[REPLAY] " : "") + map.PrettyTitle, 34, S.BLACK);
        title.ClipText = true;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        titles.AddChild(title);

        var info = S.Label($"{map.DifficultyName}  ·  by {map.PrettyMappers}  ·  {stars:0.00}★", 16, S.MEDIUM, S.DIM);
        info.ClipText = true;
        info.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        titles.AddChild(info);

        var modsRow = new HBoxContainer();
        modsRow.AddThemeConstantOverride("separation", 8);
        modsRow.AddChild(S.Label($"{attempt.Speed:0.00}x", 18, S.BOLD));

        foreach (var mod in attempt.Modifiers)
        {
            modsRow.AddChild(
                new TextureRect
                {
                    Texture = Util.Misc.GetModIcon(mod.Name),
                    CustomMinimumSize = new Vector2(26, 26),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    TooltipText = mod.Name,
                }
            );
        }

        titles.AddChild(modsRow);

        string status =
            attempt.IsReplay ? attempt.Replays[0].Status
            : attempt.Alive ? (attempt.Qualifies ? "PASSED" : "DISQUALIFIED")
            : "FAILED";
        var statusColor =
            status == "PASSED" ? S.GREEN
            : status == "FAILED" ? S.RED
            : S.YELLOW;
        var statusPill = S.Pill(status, statusColor, 20);
        statusPill.SizeFlagsVertical = Control.SizeFlags.ShrinkBegin;
        header.AddChild(statusPill);

        // Stats
        var stats = new HBoxContainer();
        stats.AddThemeConstantOverride("separation", 10);
        column.AddChild(stats);

        // Older saved scores may not have their aim accuracy
        bool aimKnown = !attempt.FromScore || PPDatabase.GetAimAccuracy(attempt.Replays[0].ID) != null;
        stats.AddChild(statCard("ACCURACY", $"{attempt.Accuracy:F2}%", aimKnown ? $"Aim accuracy: {attempt.AimAccuracy:F2}%" : null));
        stats.AddChild(statCard("SCORE", $"{attempt.Score:N0}"));
        stats.AddChild(statCard("MAX COMBO", $"{attempt.MaxCombo:N0}x"));
        stats.AddChild(statCard("NOTES", $"{attempt.Hits:N0} / {map.Notes.Length:N0}"));
        stats.AddChild(statCard("MISSES", $"{attempt.Misses:N0}", null, attempt.Misses == 0 ? S.GREEN : null));

        if (attempt.FromScore)
        {
            stats.AddChild(
                attempt.RecordedPP is double saved
                    ? statCard("PP", $"{saved:N0}pp")
                    : statCard("PP", "0pp", attempt.Alive ? "Unranked" : "Failed", S.FAINT)
            );
        }
        else if (attempt.RecordedPP is double pp)
        {
            string gain = $"+{Math.Max(0, attempt.PPGain):N0}pp total";
            stats.AddChild(statCard("PP", $"{pp:N0}pp", gain, null, attempt.PPGain >= 0.5 ? S.GREEN : S.FAINT));
        }
        else if (attempt.IsReplay)
        {
            stats.AddChild(statCard("PP", $"{attempt.PP:N0}pp", "Replay"));
        }
        else
        {
            string reason =
                !attempt.Alive ? "Failed"
                : map.Wip ? "WIP map"
                : "Unranked";
            stats.AddChild(statCard("PP", "0pp", reason, S.FAINT));
        }

        // Difficulty over the song, with the misses. Click it to hear that part
        var graphCard = S.MenuCard(out var graphContent, 0.7f, 14, 12);
        graphCard.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        column.AddChild(graphCard);

        var (sections, length, overall) = DifficultyGraph.Compute(map, attempt.Speed);
        var plot = new DifficultyGraphPlot
        {
            Misses = attempt.MissTimes,
            DeathMs = attempt.Alive || (attempt.IsReplay && !attempt.FromScore) ? -1 : attempt.DeathTime,
            Seek = ms =>
            {
                if (!SoundManager.Song.Playing)
                    SoundManager.Song.Play();

                SoundManager.Song.Seek((float)(ms / 1000));
            },
            Playhead = () => SoundManager.Song.Playing ? SoundManager.Song.GetPlaybackPosition() * 1000 : null,
        };
        plot.Set(sections, length, overall);
        graphContent.AddChild(plot);

        Callable.From(updateLayout).CallDeferred();
    }

    private static PanelContainer statCard(string caption, string value, string note = null, Color? valueColor = null, Color? noteColor = null)
    {
        var card = S.MenuCard(out var inner, 0.55f, 16, 12);
        card.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 0);
        inner.AddChild(column);

        column.AddChild(S.Label(caption, 11, S.BOLD, S.FAINT));
        column.AddChild(S.Label(value, 26, S.BLACK, valueColor));

        if (note != null)
            column.AddChild(S.Label(note, 12, S.MEDIUM, noteColor ?? S.DIM));

        return card;
    }

    private const float bar_height = 72;

    private void updateLayout()
    {
        if (content == null || holder.Size.X <= 0 || holder.Size.Y <= 0)
            return;

        float scale = S.UiScale(holder.Size);
        var area = holder.Size - new Vector2(0, bar_height * 2);
        content.Position = new Vector2(0, bar_height);
        content.Scale = new Vector2(scale, scale);
        content.Size = area / scale;
    }

    public override void _Process(double delta)
    {
        ulong now = Time.GetTicksUsec();
        delta = (now - LastFrame) / 1000000;
        LastFrame = now;

        Vector2 size = GetViewport().GetVisibleRect().Size;

        holder.Position = holder.Position.Lerp((size / 2 - MousePosition) * (8 / size.Y), Math.Min(1, (float)delta * 16));
    }

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventKey eventKey && eventKey.Pressed)
        {
            switch (eventKey.PhysicalKeycode)
            {
                case Key.Escape:
                    Stop();
                    break;
                case Key.Quoteleft:
                    Replay();
                    break;
            }
        }
        else if (@event is InputEventMouseButton eventMouseButton && eventMouseButton.Pressed)
        {
            switch (eventMouseButton.ButtonIndex)
            {
                case MouseButton.Xbutton1:
                    Stop();
                    break;
            }
        }
    }

    public override void Load()
    {
        base.Load();

        SceneManager.Space?.UpdateState(false);
        SceneManager.Space?.UpdateMap(Game.Attempt.Map);

        DisplayServer.WindowSetVsyncMode(
            SettingsManager.Instance.Settings.VSyncMenus ? DisplayServer.VSyncMode.Adaptive : DisplayServer.VSyncMode.Disabled
        );
    }

    public void UpdateVolume()
    {
        // SoundManager.Song.VolumeDb = (float)SoundManager.ComputeVolumeDb((float)settings.VolumeMusic.Value, (float)settings.VolumeMaster.Value, 70);
        SoundManager.Song.VolumeDb =
            -80 + 70 * (float)Math.Pow(settings.VolumeMusic.Value / 100, 0.1) * (float)Math.Pow(settings.VolumeMaster.Value / 100, 0.1);
    }

    /// <summary>
    /// Show the results of a saved score, built from its replay, without playing it. The replay can be watched from
    /// there. Returns false when the replay can't be found or read
    /// </summary>
    public static bool ShowSavedScore(string attemptId, ulong score, double accuracy)
    {
        string replayPath = $"{Constants.USER_FOLDER}/replays/{attemptId}.phxr";

        if (!System.IO.File.Exists(replayPath))
            return false;

        global::Replay replay = new(replayPath);

        if (!replay.Valid)
            return false;

        var map = MapParser.Decode(replay.MapFilePath);

        // Show the score's results first, the replay can be watched from there
        var attempt = new Attempt(map, replay.Speed, replay.StartFrom, replay.CameraMode, replay.Modifiers, null, [replay]) { FromScore = true };
        uint combo = 0;

        for (ulong i = replay.FirstNote; i < replay.FirstNote + replay.ReplayNoteCount && i < (ulong)replay.Notes.Length; i++)
        {
            if (replay.Notes[i] >= 0)
            {
                attempt.Hits++;
                combo++;
                attempt.MaxCombo = Math.Max(attempt.MaxCombo, combo);
            }
            else
            {
                attempt.Misses++;
                combo = 0;

                if (i < (ulong)map.Notes.Length)
                    attempt.MissTimes.Add(map.Notes[i].Millisecond);
            }
        }

        attempt.Sum = attempt.Hits + attempt.Misses;
        attempt.Score = (uint)Math.Min(score, uint.MaxValue);
        attempt.Accuracy = accuracy;
        attempt.Alive = replay.Status != "FAILED";
        attempt.DeathTime = attempt.Alive ? -1 : replay.Length;
        attempt.RecordedPP = PPDatabase.GetPP(attemptId);

        if (PPDatabase.GetAimAccuracy(attemptId) is double aim)
            attempt.PrecisionSum = aim / 100 * attempt.Hits;

        Game.Attempt = attempt;
        SceneManager.Load("res://scenes/results.tscn");

        return true;
    }

    public static void Replay()
    {
        if (Lobby.InRoom)
        {
            _ = ToastNotification.Notify("Wait for the host to start the next match", 1);
            return;
        }

        var attempt = Game.Attempt;

        Map map = MapParser.Decode(attempt.Map.FolderPath);
        map.Ephemeral = attempt.Map.Ephemeral;
        SoundManager.Song.Stop();

        Game.Play(map, attempt.Speed, attempt.StartFrom, attempt.CameraMode, attempt.Modifiers);
    }

    public static void Stop()
    {
        if (Rhythia.TempMode)
        {
            Rhythia.Quit();
        }
        else
        {
            SceneManager.Load("res://scenes/main_menu.tscn");
        }

        //     if (!SettingsManager.Instance.Settings.AutoplayJukebox.Value)
        //     {
        //         SoundManager.StopScopedSession();
        //     }

        //     SoundManager.Song.PitchScale = (float)Lobby.Speed;
        //     SoundManager.UpdateVolume();
    }
}
