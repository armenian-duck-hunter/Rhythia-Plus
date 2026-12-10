using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>
/// After failing in multiplayer (the map keeps going at reduced score), tint the playfield text and borders red so
/// it's obvious
/// </summary>
public partial class FailTint : UIComponent
{
    private static readonly Color tint = new(1, 0.6f, 0.6f);

    private readonly Dictionary<Label3D, (Color Fill, Color Outline)> labels = [];
    private readonly Dictionary<StandardMaterial3D, Color> materials = [];
    private bool tinted = false;

    public override void Init()
    {
        // Each map starts untinted
        restore();
    }

    public override void Process(double delta, Attempt attempt)
    {
        bool failed = attempt.Multiplayer && !attempt.Alive;

        if (failed && !tinted)
            apply();
        else if (!failed && tinted)
            restore();
    }

    private void apply()
    {
        var hud = GetParent();

        // Every bit of playfield text (combo, pp, timer, title, ...), collected now so labels made by other
        // components are included
        foreach (var label in findAll<Label3D>(hud))
        {
            // The combo and pp counters are hollow (outline only), so the outline needs the tint too
            labels[label] = (label.Modulate, label.OutlineModulate);
            label.Modulate *= tint;
            label.OutlineModulate *= tint;
        }

        // The side panels (score, accuracy, multiplier) are drawn onto quads, and the grid texture carries the borders
        foreach (string name in new[] { "PanelLeft", "PanelRight", "Grid" })
        {
            if (hud.GetNodeOrNull<MeshInstance3D>(name) is not MeshInstance3D mesh)
                continue;

            if ((mesh.MaterialOverride ?? mesh.GetActiveMaterial(0)) is StandardMaterial3D material && !materials.ContainsKey(material))
            {
                materials[material] = material.AlbedoColor;
                material.AlbedoColor *= tint;
            }
        }

        tinted = true;
    }

    private void restore()
    {
        foreach (var (label, (fill, outline)) in labels)
        {
            if (IsInstanceValid(label))
            {
                label.Modulate = fill;
                label.OutlineModulate = outline;
            }
        }

        foreach (var (material, color) in materials)
            material.AlbedoColor = color;

        labels.Clear();
        materials.Clear();
        tinted = false;
    }

    private static IEnumerable<T> findAll<T>(Node root)
        where T : Node => root.GetChildren().SelectMany(child => (child is T match ? [match] : Enumerable.Empty<T>()).Concat(findAll<T>(child)));
}
