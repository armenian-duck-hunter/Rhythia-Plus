using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;

public partial class MapInfoContainer : Panel, ISkinnable
{
    /// <summary>
    /// Parsed map reference
    /// </summary>
    public Map Map;

    public Leaderboard Leaderboard = new();

    private readonly PackedScene leaderboardScoreTemplate = ResourceLoader.Load<PackedScene>("res://prefabs/score_panel.tscn");

    // Info & main buttons

    [ExportCategory("Info")]
    [Export]
    private Control info;

    [Export]
    private ColorRect dim;

    [Export]
    private TextureRect coverBackground;

    [Export]
    private TextureRect cover;

    [Export]
    private Control infoSubholder;

    [Export]
    private RichTextLabel mainLabel;
    private string mainLabelFormat;

    [Export]
    private RichTextLabel extraLabel;
    private string extraLabelFormat;

    [Export]
    private LinkPopupButton artistLink;
    private string artistLinkFormat;

    [Export]
    private Button exportButton;
    private Button wipButton;

    private void updateWipButton()
    {
        if (wipButton == null || Map == null)
            return;

        wipButton.Text = Map.Wip ? "MARK COMPLETE" : "MARK WIP";
        wipButton.TooltipText = Map.Wip ? "WIP maps give no pp" : "Move to WIP (no pp)";
    }

    [Export]
    private Button favoriteButton;

    [Export]
    private Button videoButton;

    [Export]
    private FileDialog videoDialog;

    [Export]
    private Button copyButton;

    [Export]
    private FileDialog copyDialog;

    [Export]
    private Button deleteButton;

    // Actions panel

    [ExportCategory("Actions")]
    [Export]
    private Control actions;

    [Export]
    private FlatPreview preview;

    // [Export]
    // private Panel previewHolder;

    // [Export]
    // private Panel modesHolder;

    // [Export]
    // private Panel modifiersHolder;

    [Export]
    private Control speedHolder;

    [Export]
    private HBoxContainer speedPresets;

    [Export]
    private Control playHolder;

    [Export]
    private Button startButton;

    // Leaderboard

    [ExportCategory("Leaderboards")]
    [Export]
    private Control leaderboard;

    [Export]
    private ScrollContainer lbScrollContainer;

    [Export]
    private VBoxContainer lbContainer;

    [Export]
    private Button lbExpand;

    [Export]
    private Button lbHide;

    // Misc

    private ShaderMaterial outlineMaterial;

    // The total pp multiplier (speed x modifier bonuses), shown just right of both the "Modifiers" and "Speed" titles
    private readonly List<(Label title, Label multiplier)> ppMultipliers = [];

    private void setupPPMultiplier()
    {
        foreach (string section in new[] { "Modifiers", "Speed" })
        {
            var title = GetNodeOrNull<Label>($"Actions/ScrollContainer/Holder/{section}/Label");

            if (title == null)
                continue;

            var multiplier = new Label
            {
                MouseFilter = MouseFilterEnum.Pass,
                VerticalAlignment = VerticalAlignment.Center,
                CustomMinimumSize = title.CustomMinimumSize,
                TooltipText = "pp multiplier",
            };

            if (title.LabelSettings?.Duplicate() is LabelSettings settings)
            {
                settings.FontSize = Math.Max(10, settings.FontSize - 2);
                multiplier.LabelSettings = settings;
            }

            title.GetParent().AddChild(multiplier);
            title.Resized += updatePPMultiplier;
            ppMultipliers.Add((title, multiplier));
        }

        Lobby.Instance.ModifiersChanged += _ => updatePPMultiplier();
        Lobby.Instance.SpeedChanged += _ => updatePPMultiplier();
        Callable.From(updatePPMultiplier).CallDeferred();
    }

    private string rawMap;
    private double rawValue;
    private (string Map, double Speed, double Stars)? speedStars;

    /// <summary>
    /// The selected map's stars at the chosen speed, rated from its notes at that speed (the list only estimates)
    /// </summary>
    private double selectedStars(double rating)
    {
        double speed = Lobby.Speed;

        if (Map == null || Math.Abs(speed - 1) < 1e-6)
            return rating;

        if (speedStars is not var (map, cachedSpeed, cached) || map != Map.Name || Math.Abs(cachedSpeed - speed) > 1e-6)
        {
            cached = PerformanceCalculator.StarRating(Map.Notes, speed);
            speedStars = (Map.Name, speed, cached);
        }

        return cached;
    }

    /// <summary>
    /// How much the speed changes this map's pp. Its raw difficulty is worked out once per map
    /// </summary>
    private double speedMultiplier(double speed)
    {
        if (Map == null)
            return speed;

        if (rawMap != Map.Name)
        {
            rawMap = Map.Name;
            rawValue = PerformanceCalculator.PPDifficulty(Map.Notes);
        }

        return PerformanceCalculator.SpeedMultiplier(Map.Notes, rawValue, speed);
    }

    private void updatePPMultiplier()
    {
        var modifiers = Lobby.Modifiers;
        bool ranked = modifiers.All(mod => mod.Rankable);

        // The map is rated at the chosen speed, and the modifier bonuses add on top
        double total = PerformanceCalculator.ModifierMultiplier(modifiers) * speedMultiplier(Lobby.Speed);

        string text = ranked ? $"{total:0.0##}x pp" : "No pp";
        var color =
            !ranked ? new Color(1f, 0.45f, 0.45f)
            : total > 1.0005 ? new Color(0.45f, 0.95f, 0.55f)
            : total < 0.9995 ? new Color(1f, 0.75f, 0.4f)
            : new Color(1, 1, 1, 0.45f);

        foreach (var (title, multiplier) in ppMultipliers)
        {
            if (!IsInstanceValid(title) || !IsInstanceValid(multiplier))
                continue;

            multiplier.Text = text;

            if (multiplier.LabelSettings != null)
                multiplier.LabelSettings.FontColor = color;
            else
                multiplier.AddThemeColorOverride("font_color", color);

            // Sits just after the centered title text
            var font = title.LabelSettings?.Font ?? title.GetThemeFont("font");
            int size = title.LabelSettings?.FontSize ?? title.GetThemeFontSize("font_size");
            float textWidth = font.GetStringSize(title.Text, HorizontalAlignment.Left, -1, size).X;

            multiplier.Position = title.Position + new Vector2(title.Size.X / 2 + textWidth / 2 + 10, 0);
            multiplier.Size = new Vector2(multiplier.GetMinimumSize().X, title.Size.Y);
        }
    }

    public override void _Ready()
    {
        mainLabelFormat = mainLabel.Text;
        setupPPMultiplier();
        Callable.From(() => MultiplayerStyle.BlurBehindButtons(this)).CallDeferred();

        Lobby.Instance.SpeedChanged += _ =>
        {
            if (Map != null)
                updateStarRating();
        };

        StarRatingCache.Updated += mapName =>
        {
            if (Map != null && (mapName == null || mapName == Map.Name))
                updateStarRating();
        };
        extraLabelFormat = extraLabel.Text;
        artistLinkFormat = artistLink.Text;
        outlineMaterial = info.GetNode<Panel>("Outline").Material as ShaderMaterial;

        exportButton.Pressed += () =>
        {
            string exportPath = $"{Constants.USER_FOLDER}/export/";
            string exportFilePath = Path.Combine(exportPath, $"{Map.Name}.phxm");

            _ = ToastNotification.Notify($"Exporting to {exportFilePath}", 1);
            MapParser.ExportEncode(Map);

            _ = ToastNotification.Notify($"Done! Opening export...", 0);

            OS.ShellShowInFileManager(exportFilePath);
        };

        // Edit, beside Export: opens the map in the editor
        var editButton = new Button
        {
            Text = "EDIT",
            TooltipText = "Open this map in the editor",
            FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            Theme = exportButton.Theme,
            CustomMinimumSize = new Vector2(0, exportButton.Size.Y),
        };
        editButton.AddThemeFontSizeOverride("font_size", 13);
        editButton.Pressed += () => MapEditor.OpenMap(Map);

        // The difficulty spike graph for the selected map
        var graphButton = new Button
        {
            Text = "DIFFICULTY",
            TooltipText = "Difficulty graph",
            FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            Theme = exportButton.Theme,
            CustomMinimumSize = new Vector2(0, exportButton.Size.Y),
        };
        graphButton.AddThemeFontSizeOverride("font_size", 13);
        graphButton.Pressed += () => DifficultyGraph.Open(Map);
        exportButton.GetParent().AddChild(graphButton);
        exportButton.GetParent().MoveChild(graphButton, exportButton.GetIndex());
        exportButton.GetParent().AddChild(editButton);
        exportButton.GetParent().MoveChild(editButton, exportButton.GetIndex());

        // Mark Complete on a WIP map (so it gives pp), Mark WIP on a finished one
        wipButton = new Button
        {
            FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            Theme = exportButton.Theme,
            CustomMinimumSize = new Vector2(0, exportButton.Size.Y),
        };
        wipButton.AddThemeFontSizeOverride("font_size", 13);
        wipButton.Pressed += () =>
        {
            MapManager.SetWip(Map, !Map.Wip);
            updateWipButton();
        };
        exportButton.GetParent().AddChild(wipButton);
        exportButton.GetParent().MoveChild(wipButton, editButton.GetIndex());

        favoriteButton.Pressed += () =>
        {
            Map.Favorite = !Map.Favorite;
            MapManager.Update(Map);

            var skin = SkinManager.Instance.Skin;

            favoriteButton.TooltipText = Map.Favorite ? "Unfavorite" : "Favorite";
            favoriteButton.Icon = Map.Favorite ? skin.UnfavoriteButtonImage : skin.FavoriteButtonImage;
        };

        //videoButton.Pressed += () =>
        //{
        //    videoDialog.Popup();
        //};

        //videoDialog.FileSelected += (file) =>
        //{
        //    MapManager.InsertVideo(Map, file);
        //};

        // copyButton.Pressed += () =>
        // {
        //     copyDialog.Popup();
        // };

        // copyDialog.FileSelected += (path) =>
        // {
        //     File.Copy(Map.FolderPath, path);
        //     _ = ToastNotification.Notify($"Copied to {path}");
        // };

        deleteButton.Pressed += () =>
        {
            MapManager.Delete(Map);
        };

        void updateOffset()
        {
            infoSubholder.OffsetLeft = coverBackground.Size.X + 8;
        }

        coverBackground.Connect("resized", Callable.From(updateOffset));

        Modulate = Color.Color8(255, 255, 255, 0);

        // Speed setup

        var speedSlider = speedHolder.GetNode<HSlider>("HSlider");
        var speedEdit = speedHolder.GetNode<LineEdit>("LineEdit");

        void displaySpeed(double speed)
        {
            if (!IsInstanceValid(speedSlider))
            {
                return;
            }

            speed *= 100;

            double rounded = Math.Round(speed * 10) / 10;

            if (Math.Abs(rounded - speed) <= Mathf.Epsilon)
            {
                speed = rounded;
            }

            speedSlider.SetValueNoSignal(speed);
            speedEdit.Text = speed.ToString(CultureInfo.InvariantCulture);
        }

        displaySpeed(Lobby.Speed);

        Lobby.Instance.SpeedChanged += displaySpeed;

        void applySpeed()
        {
            if (!double.TryParse(speedEdit.Text, CultureInfo.InvariantCulture, out double value))
            {
                value = 100;
            }

            value = Math.Clamp(value, 25, 1000) / 100;

            Lobby.SetSpeed(value);

            if (SoundManager.Map?.Name == Map.Name && SoundManager.Song.Playing)
            {
                SoundManager.Song.PitchScale = (float)Lobby.Speed;
            }
        }

        speedEdit.FocusExited += applySpeed;
        speedEdit.TextSubmitted += (_) =>
        {
            applySpeed();
        };
        speedSlider.ValueChanged += (value) =>
        {
            speedEdit.Text = value.ToString(CultureInfo.InvariantCulture);
            applySpeed();
        };

        // StartFrom setup

        var startFromSlider = playHolder.GetNode<HSlider>("HSlider");
        var startFromEdit = playHolder.GetNode<LineEdit>("LineEdit");

        void displayStartFrom(double startFrom)
        {
            if (!IsInstanceValid(startFromSlider))
            {
                return;
            }

            int length = Map != null ? Map.Length : 1;

            startFromSlider.SetValueNoSignal(startFrom / length);
            startFromEdit.Text = Util.String.FormatTime(startFrom / 1000);
            updateStartButton();
        }

        // In a room the button picks or queues the map instead of starting it
        Lobby.RoomUpdated += () =>
        {
            if (IsInstanceValid(startButton))
                updateStartButton();
        };

        Lobby.Instance.StartFromChanged += displayStartFrom;

        void applyStartFrom(string input = null, bool seek = true)
        {
            input ??= startFromEdit.Text == "" ? startFromEdit.PlaceholderText : startFromEdit.Text;

            double value = 0;
            string[] split = input.Split(":");

            // Seconds first, then minutes. Array.Reverse explicitly: with System.Linq in scope, split.Reverse() is
            // Linq's, which returns a reversed copy and leaves this array as it was
            Array.Reverse(split);

            if (split.Length > 1 && split[1].IsValidFloat())
            {
                value += 60 * split[1].ToFloat();
            }

            if (double.TryParse(split[0], CultureInfo.InvariantCulture, out double inputValue))
            {
                if (inputValue < 1)
                {
                    inputValue *= Map.Length / 1000;
                }

                value += inputValue;
            }

            value = Math.Clamp(value * 1000, 0, Map.Length);

            Lobby.SetStartFrom(value);

            if (SoundManager.Map?.Name != Map.Name)
            {
                SoundManager.StartMapSelectionPlayback(Map);
            }

            if (seek && SoundManager.Song.Playing)
            {
                preview.Seek(Lobby.StartFrom);
                SoundManager.Song.Seek((float)Lobby.StartFrom / 1000);
            }
        }

        startFromEdit.FocusExited += () =>
        {
            applyStartFrom();
        };
        startFromEdit.TextSubmitted += (_) =>
        {
            applyStartFrom();
        };
        startFromSlider.ValueChanged += value =>
        {
            applyStartFrom((Math.Round(value * Map.Length) / 1000).ToString("F2", CultureInfo.InvariantCulture), false);
        };
        startFromSlider.DragEnded += changed =>
        {
            if (changed)
            {
                applyStartFrom();
            }
        };

        //

        startButton.Pressed += () =>
        {
            if (Lobby.InRoom)
            {
                Lobby.PlayPressed();
                return;
            }

            Game.Play(Map, Lobby.Speed, Lobby.StartFrom, Lobby.CameraMode, Lobby.Modifiers);
        };

        // Leaderboard

        var lbExpandHover = lbExpand.GetNode<Panel>("Hover");

        void tweenExpandHover(bool show)
        {
            CreateTween()
                .SetEase(Tween.EaseType.Out)
                .SetTrans(Tween.TransitionType.Quart)
                .TweenProperty(lbExpandHover, "modulate", Color.Color8(255, 255, 255, (byte)(show ? 255 : 0)), 0.25);
        }

        lbExpand.MouseEntered += () =>
        {
            tweenExpandHover(true);
        };
        lbExpand.MouseExited += () =>
        {
            tweenExpandHover(false);
        };
        lbExpand.Pressed += () =>
        {
            toggleLeaderboard(true);
        };
        lbHide.Pressed += () =>
        {
            toggleLeaderboard(false);
        };

        //

        SkinManager.Instance.Loaded += UpdateSkin;

        UpdateSkin();
    }

    public override void _Process(double delta)
    {
        outlineMaterial?.SetShaderParameter("cursor_position", GetViewport().GetMousePosition());
    }

    public override void _Input(InputEvent @event)
    {
        // Don't react underneath the pp panel (scrolling, shortcuts, typing into search)
        if (MainMenu.OverlayOpen)
            return;

        if (@event is InputEventMouseButton mouseButton && mouseButton.Pressed)
        {
            switch (mouseButton.ButtonIndex)
            {
                case MouseButton.Right:
                    toggleLeaderboard(false);
                    break;
            }
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        // Don't react underneath the pp panel (scrolling, shortcuts, typing into search)
        if (MainMenu.OverlayOpen)
            return;

        if (@event is InputEventMouseButton mouseButton && mouseButton.Pressed)
        {
            switch (mouseButton.ButtonIndex)
            {
                case MouseButton.Left:
                    toggleLeaderboard(false);
                    break;
            }
        }
    }

    public void Setup(Map map)
    {
        if (map == null)
            return;

        if (Name == map.Name)
        {
            return;
        }

        Map = map;
        Name = map.Name;
        updatePPMultiplier();

        // Transition

        Position = Vector2.Zero;
        Scale = Vector2.One;

        info.OffsetLeft -= 64;
        info.OffsetRight -= 64;
        actions.OffsetLeft -= 80;
        actions.OffsetRight -= 80;
        leaderboard.OffsetLeft -= 96;
        leaderboard.OffsetRight -= 96;

        Tween inTween = CreateTween().SetEase(Tween.EaseType.Out).SetParallel();
        inTween.SetTrans(Tween.TransitionType.Quint).TweenProperty(info, "offset_left", 0, 0.5);
        inTween.TweenProperty(info, "offset_right", 0, 0.5);
        inTween.SetTrans(Tween.TransitionType.Quart).TweenProperty(actions, "offset_left", 0, 0.6);
        inTween.TweenProperty(actions, "offset_right", 0, 0.6);
        inTween.SetTrans(Tween.TransitionType.Cubic).TweenProperty(leaderboard, "offset_left", 0, 0.7);
        inTween.TweenProperty(leaderboard, "offset_right", 0, 0.7);

        OffsetRight = 0;
        Position += Vector2.Left * 64;

        // Info

        var difficultyColor = Constants.DIFFICULTY_COLORS[Math.Clamp(map.Difficulty, 0, Constants.DIFFICULTY_COLORS.Length - 1)];

        mainLabel.Text = string.Format(
            CultureInfo.CurrentCulture,
            mainLabelFormat,
            Util.String.SanitizeBBCode(map.PrettyTitle),
            difficultyColor.ToHtml(),
            Util.String.SanitizeBBCode(map.DifficultyName),
            Util.String.SanitizeBBCode(map.PrettyMappers)
        );
        mainLabelBase = mainLabel.Text;
        updateStarRating();

        extraLabel.Text = string.Format(
            CultureInfo.CurrentCulture,
            extraLabelFormat,
            Util.String.FormatTime(map.Length / 1000),
            map.Notes.Length,
            Util.String.SanitizeBBCode(map.Name)
        );

        coverBackground.SelfModulate = difficultyColor;
        cover.Texture = map.Cover;
        favoriteButton.TooltipText = map.Favorite ? "Unfavorite" : "Favorite";
        favoriteButton.Icon = map.Favorite ? SkinManager.Instance.Skin.UnfavoriteButtonImage : SkinManager.Instance.Skin.FavoriteButtonImage;
        updateWipButton();

        artistLink.Visible = map.ArtistLink != "";
        artistLink.Text = string.Format(CultureInfo.CurrentCulture, artistLinkFormat, map.ArtistPlatform);

        artistLink.UpdateLink(map.ArtistLink);

        // Actions

        Lobby.SetStartFrom(0);

        LoadLeaderboard(map);

        preview.Setup(map, true);
    }

    public void Refresh()
    {
        Setup(Map);
        LoadLeaderboard(Map);
    }

    private string mainLabelBase = "";

    private void updateStartButton()
    {
        if (!Lobby.InRoom)
        {
            string from = Lobby.StartFrom > 0 ? $" ({Util.String.FormatTime(Lobby.StartFrom / 1000)})" : "";
            startButton.Text = $"START{from}";
        }
        else
        {
            // Host only mode: only the host picks, everyone else just heads back
            startButton.Text = Lobby.Mode == QueueMode.HostOnly && !Lobby.IsHost ? "BACK TO LOBBY" : "ADD MAP";
        }
    }

    /// <summary>
    /// Star rating on its own line under the difficulty
    /// </summary>
    private void updateStarRating()
    {
        if (!IsInstanceValid(this) || !IsInstanceValid(mainLabel))
            return;

        double? stars = StarRatingCache.Get(Map);
        mainLabel.Text = stars is double rating ? $"{mainLabelBase}\n[color=#ffd166]{selectedStars(rating):F2}★[/color]" : mainLabelBase;
    }

    public void LoadLeaderboard(Map map)
    {
        // Leaderboard

        Leaderboard = new();

        if (File.Exists($"{Constants.USER_FOLDER}/pbs/{map.Name}"))
        {
            Leaderboard = new(map.Name, $"{Constants.USER_FOLDER}/pbs/{map.Name}");
        }

        leaderboard.Visible = Leaderboard.Valid && Leaderboard.ScoreCount > 0;

        foreach (Node child in lbContainer.GetChildren())
        {
            lbContainer.RemoveChild(child);
            child.QueueFree();
        }

        for (int i = 0; i < Math.Min(8, Leaderboard.ScoreCount); i++)
        {
            ScorePanel panel = leaderboardScoreTemplate.Instantiate<ScorePanel>();

            lbContainer.AddChild(panel);
            panel.Setup(Leaderboard.Scores[i]);
            panel.GetNode<ColorRect>("Background").Color = Color.Color8(255, 255, 255, (byte)(i % 2 * 8));

            panel.Button.Pressed += () =>
            {
                toggleLeaderboard(false);
            };
        }
    }

    public Tween Transition(bool show)
    {
        Tween tween = CreateTween().SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic).SetParallel();
        float time = show ? 0.4f : 0.3f;

        PivotOffset = Size / 2;

        tween.TweenProperty(this, "modulate", Color.Color8(255, 255, 255, (byte)(show ? 255 : 0)), time);
        tween.TweenProperty(this, "position", show ? Vector2.Zero : Vector2.Down * 24, time);
        tween.TweenProperty(this, "scale", Vector2.One * (show ? 1f : 0.9f), time);
        tween.Chain();

        return tween;
    }

    public void UpdateSkin(SkinProfile skin = null)
    {
        skin ??= SkinManager.Instance.Skin;

        coverBackground.Texture = skin.MapInfoCoverBackgroundImage;
        speedPresets.GetNode("MinusMinus").GetNode<SpeedPresetButton>("SpeedPresetButton").Icon = skin.SpeedPresetMinusMinusButtonImage;
        speedPresets.GetNode("Minus").GetNode<SpeedPresetButton>("SpeedPresetButton").Icon = skin.SpeedPresetMinusButtonImage;
        speedPresets.GetNode("Middle").GetNode<SpeedPresetButton>("SpeedPresetButton").Icon = skin.SpeedPresetMiddleButtonImage;
        speedPresets.GetNode("Plus").GetNode<SpeedPresetButton>("SpeedPresetButton").Icon = skin.SpeedPresetPlusButtonImage;
        speedPresets.GetNode("PlusPlus").GetNode<SpeedPresetButton>("SpeedPresetButton").Icon = skin.SpeedPresetPlusPlusButtonImage;
    }

    private void toggleLeaderboard(bool show)
    {
        lbExpand.Visible = !show;
        lbHide.Visible = show;
        lbScrollContainer.VerticalScrollMode = show ? ScrollContainer.ScrollMode.Auto : ScrollContainer.ScrollMode.ShowNever;

        foreach (Node node in lbContainer.GetChildren())
        {
            if (node is ScorePanel panel)
            {
                panel.Button.Visible = show;
            }
        }

        Tween tween = CreateTween().SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Quart).SetParallel();

        tween.TweenProperty(leaderboard, "offset_top", -100 * (show ? Math.Min(4, Leaderboard.ScoreCount) : 1), 0.25);
        tween.TweenProperty(dim, "color", Color.Color8(0, 0, 0, (byte)(show ? 128 : 0)), 0.25);

        if (!show)
        {
            tween.TweenProperty(lbScrollContainer, "scroll_vertical", 0, 0.15);
        }
    }
}
