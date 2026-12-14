using System;
using Godot;

/// <summary>
/// Shared look for the multiplayer screens, matching themes/theme.tres
/// </summary>
public static class MultiplayerStyle
{
    public static readonly Color ACCENT = new(0.788f, 0f, 0.27f);
    public static readonly Color BACKGROUND = new(0, 0, 0, 0.88f);
    public static readonly Color CARD_COLOR = new(0, 0, 0, 0.6f);
    public static readonly Color CARD_LIGHT = new(0, 0, 0, 0.4f);
    public static readonly Color DIM = new(1, 1, 1, 0.55f);
    public static readonly Color FAINT = new(1, 1, 1, 0.3f);
    public static readonly Color GREEN = new(0.36f, 0.86f, 0.5f);
    public static readonly Color BLUE = new(0.4f, 0.68f, 1f);
    public static readonly Color RED = new(1f, 0.4f, 0.42f);
    public static readonly Color YELLOW = new(1f, 0.82f, 0.35f);
    public static readonly Color GOLD = new(1f, 0.8f, 0.3f);
    public static readonly Color SILVER = new(0.8f, 0.85f, 0.92f);
    public static readonly Color BRONZE = new(0.86f, 0.56f, 0.33f);

    private static readonly Shader blur_shader = GD.Load<Shader>("res://scripts/shaders/ui_blur.gdshader");

    public static readonly Theme THEME = GD.Load<Theme>("res://themes/theme.tres");
    public static readonly Font REGULAR = loadSharpFont("res://fonts/Roboto/Roboto-Regular.ttf");
    public static readonly Font MEDIUM = loadSharpFont("res://fonts/Roboto/Roboto-Medium.ttf");
    public static readonly Font BOLD = loadSharpFont("res://fonts/Roboto/Roboto-Bold.ttf");
    public static readonly Font BLACK = loadSharpFont("res://fonts/Roboto/Roboto-Black.ttf");

    /// <summary>
    /// Copy of a font rendered as MSDF, so text stays crisp when the menu is scaled up.
    /// A copy so the rest of the game keeps its normal font rendering
    /// </summary>
    private static Font loadSharpFont(string path)
    {
        var source = GD.Load<FontFile>(path);

        return new FontFile
        {
            Data = source.Data,
            MultichannelSignedDistanceField = true,
            MsdfPixelRange = 16,
            MsdfSize = 64,
        };
    }

    /// <summary>
    /// Text inputs pick their font from the theme, so they need the sharp font set explicitly
    /// </summary>
    public static T SharpInput<T>(T input, int size = 16)
        where T : Control
    {
        var lineEdit = input is SpinBox spinBox ? spinBox.GetLineEdit() : input as LineEdit;

        lineEdit?.AddThemeFontOverride("font", REGULAR);
        lineEdit?.AddThemeFontSizeOverride("font_size", size);

        return input;
    }

    /// <summary>
    /// Multiplayer screens are laid out at this size, then scaled up uniformly to fit the window
    /// </summary>
    public static readonly Vector2 REFERENCE_SIZE = new(1280, 720);

    public static float UiScale(Vector2 size) => Mathf.Max(1, Mathf.Min(size.X / REFERENCE_SIZE.X, size.Y / REFERENCE_SIZE.Y));

    public static Color RankColor(int rank) =>
        rank switch
        {
            1 => GOLD,
            2 => SILVER,
            3 => BRONZE,
            _ => DIM,
        };

    public static StyleBoxFlat Box(Color bg, int radius = 4, int padX = 16, int padY = 12)
    {
        var box = new StyleBoxFlat
        {
            BgColor = bg,
            ContentMarginLeft = padX,
            ContentMarginRight = padX,
            ContentMarginTop = padY,
            ContentMarginBottom = padY,
            AntiAliasing = true,
        };
        box.SetCornerRadiusAll(radius);

        return box;
    }

    public static Label Label(string text, int size = 16, Font font = null, Color? color = null)
    {
        var label = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeFontOverride("font", font ?? MEDIUM);
        label.AddThemeFontSizeOverride("font_size", size);

        if (color != null)
            label.AddThemeColorOverride("font_color", color.Value);

        return label;
    }

    /// <summary>
    /// Small rounded tag, e.g. HOST / READY
    /// </summary>
    public static Label Pill(string text, Color color, int size = 12)
    {
        var label = Label(text, size, BOLD, color);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        label.AddThemeStyleboxOverride("normal", Box(new Color(color, 0.16f), 4, 8, 3));

        return label;
    }

    public static PanelContainer Card(Color? bg = null, int padX = 16, int padY = 12)
    {
        var color = bg ?? CARD_COLOR;
        var card = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Pass };

        // See-through black panels blur what's behind them: the blur shader fills the box with the blurred screen,
        // darkened as much as the black would have. Lighter panels (often inside another card) stay plain, since
        // they'd blur the screen from before their parent card was drawn
        if (color.R < 0.01f && color.G < 0.01f && color.B < 0.01f && color.A >= 0.5f && color.A < 1)
        {
            card.AddThemeStyleboxOverride("panel", Box(Colors.White, 4, padX, padY));
            card.Material = Blur(1 - color.A);
        }
        else
        {
            card.AddThemeStyleboxOverride("panel", Box(color, 4, padX, padY));
        }

        return card;
    }

    /// <summary>
    /// Put a blur behind every see-through button under <paramref name="root"/> that isn't already on a panel (like
    /// the home menu's buttons), shaped like the button's own box. The blur is a child drawn behind its button
    /// </summary>
    public static void BlurBehindButtons(Node root)
    {
        foreach (var child in root.GetChildren())
        {
            // Anything inside a filled panel already has a backdrop
            if (child is Panel or PanelContainer && child is Control panel && hasBackdrop(panel, "panel"))
                continue;

            if (child is Button button && !button.Flat && hasBackdrop(button, "normal", true))
            {
                BlurBehind(button);
                continue;
            }

            BlurBehindButtons(child);
        }
    }

    // One blur material shared by every blurred button, so they draw together
    private static ShaderMaterial shared_blur;

    /// <summary>
    /// Put a blur behind one see-through button, shaped like its box (once)
    /// </summary>
    public static void BlurBehind(Button button)
    {
        if (button.GetNodeOrNull("BehindBlur") != null || button.GetThemeStylebox("normal") is not StyleBoxFlat)
            return;

        var shape = (StyleBoxFlat)button.GetThemeStylebox("normal");
        var box = new StyleBoxFlat { BgColor = Colors.White, AntiAliasing = shape.AntiAliasing };
        box.CornerRadiusTopLeft = shape.CornerRadiusTopLeft;
        box.CornerRadiusTopRight = shape.CornerRadiusTopRight;
        box.CornerRadiusBottomRight = shape.CornerRadiusBottomRight;
        box.CornerRadiusBottomLeft = shape.CornerRadiusBottomLeft;

        var blur = new Panel
        {
            Name = "BehindBlur",
            ShowBehindParent = true,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Material = shared_blur ??= Blur(),
        };
        blur.AddThemeStyleboxOverride("panel", box);
        blur.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        blur.OffsetLeft = -shape.ExpandMarginLeft;
        blur.OffsetTop = -shape.ExpandMarginTop;
        blur.OffsetRight = shape.ExpandMarginRight;
        blur.OffsetBottom = shape.ExpandMarginBottom;
        button.AddChild(blur, false, Node.InternalMode.Front);
    }

    /// <summary>
    /// Whether a control's box is a see-through fill (for buttons) or a solid enough fill to sit on (for panels)
    /// </summary>
    private static bool hasBackdrop(Control control, string style, bool seeThrough = false)
    {
        if (control.GetThemeStylebox(style) is not StyleBoxFlat { DrawCenter: true } box)
            return false;

        return seeThrough ? box.BgColor.A is > 0.05f and < 0.95f : box.BgColor.A >= 0.3f || control.Material != null;
    }

    /// <summary>
    /// The blur behind see-through panels, at a brightness
    /// </summary>
    public static ShaderMaterial Blur(float brightness = 1)
    {
        var material = new ShaderMaterial { Shader = blur_shader };
        material.SetShaderParameter("brightness", brightness);

        return material;
    }

    public static Button Button(string text, Action onPressed, Color? color = null, int size = 16, int minWidth = 0, int height = 40)
    {
        var button = new Button
        {
            Text = text,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None,
            CustomMinimumSize = new Vector2(minWidth, height),
        };
        button.AddThemeFontOverride("font", BOLD);
        button.AddThemeFontSizeOverride("font_size", size);

        if (onPressed != null)
            button.Pressed += onPressed;

        if (color != null)
            Colorize(button, color.Value);

        return button;
    }

    /// <summary>
    /// Style a button like the theme's: see-through black with a colored bottom edge that turns white on hover.
    /// Neutral colors get the red accent edge, other colors also tint the fill
    /// </summary>
    public static void Colorize(Button button, Color color)
    {
        bool neutral = color.S < 0.15f;
        var edge = neutral ? ACCENT : new Color(color, 1);
        var tint = neutral ? new Color(0, 0, 0, 0.6f) : new Color(edge.R * 0.22f, edge.G * 0.22f, edge.B * 0.22f, 0.75f);

        button.AddThemeStyleboxOverride("normal", edged(tint, edge));
        button.AddThemeStyleboxOverride("hover", edged(neutral ? new Color(0.094f, 0.094f, 0.094f, 0.85f) : tint.Lightened(0.08f), Colors.White));
        button.AddThemeStyleboxOverride("pressed", edged(new Color(0.125f, 0.125f, 0.125f, 0.9f), Colors.White));
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        button.AddThemeStyleboxOverride("disabled", edged(new Color(0, 0, 0, 0.235f), new Color(edge, 0.25f)));
        button.AddThemeColorOverride("font_color", Colors.White);
        button.AddThemeColorOverride("font_hover_color", Colors.White);
        button.AddThemeColorOverride("font_pressed_color", Colors.White);
        button.AddThemeColorOverride("font_disabled_color", new Color(1, 1, 1, 0.4f));
    }

    /// <summary>
    /// Panel shaped like the main menu's buttons: the small top-left and bottom-left corners and a red left edge,
    /// over a blur of whatever is behind it. Add its contents to <paramref name="content"/>
    /// </summary>
    public static PanelContainer MenuCard(out MarginContainer content, float alpha = 0.47f, int padX = 16, int padY = 12)
    {
        var card = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        card.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());

        // The blur shader keeps the box's shape and alpha but fills it with the blurred screen
        var blurBox = menuBox(Colors.White);
        var blur = new Panel { MouseFilter = Control.MouseFilterEnum.Ignore, Material = Blur() };
        blur.AddThemeStyleboxOverride("panel", blurBox);
        card.AddChild(blur);

        var tintBox = menuBox(new Color(0, 0, 0, alpha));
        tintBox.BorderWidthLeft = 2;
        tintBox.BorderColor = ACCENT;
        var tint = new Panel { MouseFilter = Control.MouseFilterEnum.Ignore };
        tint.AddThemeStyleboxOverride("panel", tintBox);
        card.AddChild(tint);

        content = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        content.AddThemeConstantOverride("margin_left", padX);
        content.AddThemeConstantOverride("margin_right", padX);
        content.AddThemeConstantOverride("margin_top", padY);
        content.AddThemeConstantOverride("margin_bottom", padY);
        card.AddChild(content);

        return card;
    }

    private static StyleBoxFlat menuBox(Color bg)
    {
        var box = Box(bg, 8, 0, 0);
        box.CornerRadiusTopLeft = 2;
        box.CornerRadiusBottomLeft = 2;

        return box;
    }

    /// <summary>
    /// Style a full-width list row like the home menu's buttons: see-through black with a red left edge on hover
    /// </summary>
    public static void RowButton(Button button)
    {
        var hover = Box(new Color(0.1f, 0.1f, 0.1f, 0.6f), 4, 0, 0);
        hover.BorderWidthLeft = 2;
        hover.BorderColor = ACCENT;
        var pressed = (StyleBoxFlat)hover.Duplicate();
        pressed.BorderColor = Colors.White;

        button.AddThemeStyleboxOverride("normal", Box(new Color(0, 0, 0, 0.45f), 4, 0, 0));
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
    }

    private static StyleBoxFlat edged(Color bg, Color edge)
    {
        var box = Box(bg, 4, 16, 6);
        box.BorderWidthBottom = 2;
        box.BorderColor = edge;
        box.BorderBlend = true;

        return box;
    }

    public static void Clear(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            node.RemoveChild(child);
            child.QueueFree();
        }
    }
}
