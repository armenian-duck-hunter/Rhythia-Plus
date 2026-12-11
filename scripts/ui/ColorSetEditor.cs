using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using S = MultiplayerStyle;

/// <summary>
/// Create or edit a note colorset with color pickers: any number of colors (1+), saved to the user folder's
/// colorsets folder in the format the skin already reads
/// </summary>
public partial class ColorSetEditor : CanvasLayer
{
    private static ColorSetEditor instance;

    public static bool IsOpen => IsInstanceValid(instance) && instance.root.Visible;

    private Control root;
    private Control content;
    private Label title;
    private LineEdit nameInput;
    private HBoxContainer preview;
    private HFlowContainer swatches;
    private Button deleteButton;

    private readonly List<Color> colors = [];
    private string editing;

    private static string folder => $"{Constants.USER_FOLDER}/colorsets";

    /// <summary>
    /// Open the editor. A colorset name edits that file, null (or one with no file, like "skin") starts a new colorset
    /// from the colors currently in use
    /// </summary>
    public static void Open(string name)
    {
        if (!IsInstanceValid(instance))
        {
            instance = new ColorSetEditor();
            SceneManager.Instance.AddChild(instance);
        }

        instance.show(name);
    }

    public override void _Ready()
    {
        Layer = 128;

        root = new Control { Visible = false, Theme = S.THEME };
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.Resized += updateLayout;
        AddChild(root);

        // Swallows clicks so the settings menu underneath doesn't react
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.7f), MouseFilter = Control.MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(dim);

        content = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddChild(content);

        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        content.AddChild(center);

        var card = S.Card(S.BACKGROUND, 32, 26);
        card.CustomMinimumSize = new Vector2(660, 0);
        center.AddChild(card);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 12);
        card.AddChild(column);

        title = S.Label("New colorset", 26, S.BLACK);
        column.AddChild(title);

        column.AddChild(S.Label("NAME", 12, S.BOLD, S.FAINT));
        nameInput = S.SharpInput(new LineEdit { MaxLength = 40, CustomMinimumSize = new Vector2(0, 40) });
        column.AddChild(nameInput);

        column.AddChild(S.Label("PREVIEW", 12, S.BOLD, S.FAINT));
        preview = new HBoxContainer();
        preview.AddThemeConstantOverride("separation", 4);
        column.AddChild(preview);

        column.AddChild(S.Label("COLORS  ·  notes cycle through these in order", 12, S.BOLD, S.FAINT));
        swatches = new HFlowContainer();
        swatches.AddThemeConstantOverride("h_separation", 10);
        swatches.AddThemeConstantOverride("v_separation", 10);
        column.AddChild(swatches);

        column.AddChild(S.Button("+ Add color", addColor, new Color(1, 1, 1, 0.12f), 15, height: 38));

        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 10);
        column.AddChild(footer);

        deleteButton = S.Button("Delete", delete, S.RED.Darkened(0.35f), height: 42);
        footer.AddChild(deleteButton);
        footer.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        footer.AddChild(S.Button("Cancel", close, new Color(1, 1, 1, 0.12f), minWidth: 110, height: 42));
        footer.AddChild(S.Button("Save", save, S.ACCENT, minWidth: 130, height: 42));

        Callable.From(updateLayout).CallDeferred();
    }

    public override void _Input(InputEvent @event)
    {
        if (root.Visible && @event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
        {
            close();
            GetViewport().SetInputAsHandled();
        }
    }

    private void updateLayout()
    {
        // Resized can fire while _Ready is still building the panel, before content exists
        if (content == null || root.Size.X <= 0 || root.Size.Y <= 0)
            return;

        // Laid out at the reference size and scaled to the window, like the other menus
        float scale = S.UiScale(root.Size);
        content.Position = Vector2.Zero;
        content.Scale = new Vector2(scale, scale);
        content.Size = root.Size / scale;
    }

    private void show(string name)
    {
        colors.Clear();

        string path = name == null ? null : $"{folder}/{name}.txt";

        if (path != null && name != "skin" && File.Exists(path))
        {
            editing = name;
            title.Text = "Edit colorset";
            nameInput.Text = name;
            colors.AddRange(read(path));
        }
        else
        {
            // New: start from whatever's in use now so it's a tweak rather than from scratch
            editing = null;
            title.Text = "New colorset";
            nameInput.Text = uniqueName("Custom");
            colors.AddRange(SkinManager.Instance.Skin.NoteColors ?? []);
        }

        if (colors.Count == 0)
            colors.Add(Colors.White);

        deleteButton.Visible = editing != null;
        rebuild();
        root.Visible = true;
    }

    private void close() => root.Visible = false;

    private void rebuild()
    {
        S.Clear(swatches);

        for (int i = 0; i < colors.Count; i++)
        {
            int index = i;

            var entry = new VBoxContainer();
            entry.AddThemeConstantOverride("separation", 4);

            var picker = new ColorPickerButton
            {
                Color = colors[i],
                EditAlpha = false,
                CustomMinimumSize = new Vector2(72, 56),
                MouseDefaultCursorShape = Control.CursorShape.PointingHand,
                TooltipText = $"Color {i + 1}",
            };
            picker.ColorChanged += color =>
            {
                colors[index] = color;
                updatePreview();
            };
            entry.AddChild(picker);

            var remove = S.Button("✕", () => removeColor(index), new Color(1, 1, 1, 0.08f), 13, 72, 26);
            remove.Disabled = colors.Count <= 1;
            remove.TooltipText = "Remove this color";
            entry.AddChild(remove);

            swatches.AddChild(entry);
        }

        updatePreview();
    }

    private void updatePreview()
    {
        S.Clear(preview);

        foreach (var color in colors)
        {
            var swatch = new Panel { CustomMinimumSize = new Vector2(Math.Max(18, 560f / Math.Max(colors.Count, 1) - 4), 28) };
            swatch.AddThemeStyleboxOverride("panel", S.Box(color, 4, 0, 0));
            preview.AddChild(swatch);
        }
    }

    private void addColor()
    {
        colors.Add(colors.Count > 0 ? colors[^1] : Colors.White);
        rebuild();
    }

    private void removeColor(int index)
    {
        if (colors.Count <= 1 || index < 0 || index >= colors.Count)
            return;

        colors.RemoveAt(index);
        rebuild();
    }

    private void save()
    {
        string name = sanitize(nameInput.Text);

        if (name == "" || name == "skin")
        {
            _ = ToastNotification.Notify("Give the colorset a name", 1);
            return;
        }

        Directory.CreateDirectory(folder);
        File.WriteAllText($"{folder}/{name}.txt", string.Join(",", colors.Select(color => color.ToHtml(false))));

        // Renamed while editing: the new file replaces the old one
        if (editing != null && editing != name && File.Exists($"{folder}/{editing}.txt"))
            File.Delete($"{folder}/{editing}.txt");

        select(name);
        _ = ToastNotification.Notify($"Saved colorset {name}");
        close();
    }

    private void delete()
    {
        if (editing == null)
            return;

        string path = $"{folder}/{editing}.txt";

        if (File.Exists(path))
            File.Delete(path);

        var settings = SettingsManager.Instance.Settings;
        bool wasSelected = settings.NoteColors.Value == editing;

        _ = ToastNotification.Notify($"Deleted colorset {editing}");
        editing = null;

        // Back to the skin's colors if the deleted one was in use
        select(wasSelected ? "skin" : settings.NoteColors.Value);
        close();
    }

    /// <summary>
    /// Refresh the dropdown and use this colorset, reloading the skin even if it was already selected
    /// </summary>
    private static void select(string name)
    {
        var settings = SettingsManager.Instance.Settings;

        SettingsManager.RefreshUserContent();

        if (settings.NoteColors.Value == name)
            SkinManager.Load();
        else
            settings.NoteColors.Value = name;

        SettingsManager.RefreshUserContent();
        SettingsMenu.Instance?.RefreshList(settings.NoteColors);
    }

    private static IEnumerable<Color> read(string path) =>
        File.ReadAllText(path)
            .StripEdges()
            .ReplaceLineEndings(",")
            .Split(",", StringSplitOptions.RemoveEmptyEntries)
            .Select(hex => Util.Misc.ParseColor(hex.Trim(), Colors.White));

    private static string sanitize(string name)
    {
        name = (name ?? "").Trim();

        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid.ToString(), "");

        return name.Trim('.', ' ');
    }

    private static string uniqueName(string baseName)
    {
        string name = baseName;

        for (int i = 2; File.Exists($"{folder}/{name}.txt"); i++)
            name = $"{baseName} {i}";

        return name;
    }
}
