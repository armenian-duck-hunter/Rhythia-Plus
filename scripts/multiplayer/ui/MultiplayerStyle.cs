using System;
using Godot;

/// <summary>
/// Shared look for the multiplayer screens, matching themes/theme.tres
/// </summary>
public static class MultiplayerStyle
{
    public static readonly Color ACCENT = new(0.788f, 0f, 0.27f);
    public static readonly Color BACKGROUND = new(0.094f, 0.094f, 0.094f);
    public static readonly Color CARD_COLOR = new(0.06f, 0.06f, 0.06f, 0.85f);
    public static readonly Color CARD_LIGHT = new(1, 1, 1, 0.05f);
    public static readonly Color DIM = new(1, 1, 1, 0.55f);
    public static readonly Color FAINT = new(1, 1, 1, 0.3f);
    public static readonly Color GREEN = new(0.36f, 0.86f, 0.5f);
    public static readonly Color BLUE = new(0.4f, 0.68f, 1f);
    public static readonly Color RED = new(1f, 0.4f, 0.42f);
    public static readonly Color YELLOW = new(1f, 0.82f, 0.35f);
    public static readonly Color GOLD = new(1f, 0.8f, 0.3f);
    public static readonly Color SILVER = new(0.8f, 0.85f, 0.92f);
    public static readonly Color BRONZE = new(0.86f, 0.56f, 0.33f);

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

    public static StyleBoxFlat Box(Color bg, int radius = 8, int padX = 16, int padY = 12)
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
        var card = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        card.AddThemeStyleboxOverride("panel", Box(bg ?? CARD_COLOR, 10, padX, padY));

        return card;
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
    /// Give a button a solid fill in the given color with hover/pressed/disabled variants
    /// </summary>
    public static void Colorize(Button button, Color color)
    {
        button.AddThemeStyleboxOverride("normal", Box(color, 6, 20, 8));
        button.AddThemeStyleboxOverride("hover", Box(color.Lightened(0.15f), 6, 20, 8));
        button.AddThemeStyleboxOverride("pressed", Box(color.Darkened(0.2f), 6, 20, 8));
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        button.AddThemeStyleboxOverride("disabled", Box(new Color(color.Darkened(0.5f), 0.6f), 6, 20, 8));
        button.AddThemeColorOverride("font_color", Colors.White);
        button.AddThemeColorOverride("font_hover_color", Colors.White);
        button.AddThemeColorOverride("font_pressed_color", Colors.White);
        button.AddThemeColorOverride("font_disabled_color", new Color(1, 1, 1, 0.45f));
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
