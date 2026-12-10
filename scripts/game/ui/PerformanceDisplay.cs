using Godot;

/// <summary>
/// Live pp in the bottom middle cell, mirroring the combo counter (the star rating sits next to the timer, see Progress)
/// </summary>
public partial class PerformanceDisplay : UIComponent
{
    private Label3D pp;

    public override void Init()
    {
        if (pp == null)
            build();

        pp.Visible = !Runner.Attempt.Settings.SuperSimpleHUD;
    }

    public override void Process(double delta, Attempt attempt)
    {
        pp.Text = $"{attempt.LivePP:N0}pp";

        // Dimmer when the play can't award pp (failed, paused, start from, unrankable mods)
        var outline = pp.OutlineModulate;
        outline.A = attempt.Ranked || attempt.IsReplay ? 0.39f : 0.15f;
        pp.OutlineModulate = outline;
    }

    private void build()
    {
        var hud = GetParent();

        // Copy the combo counter so the font and look match, mirrored into the bottom middle cell
        var combo = hud.GetNode<Label3D>("Combo/Label");
        pp = (Label3D)combo.Duplicate();
        pp.Text = "0pp";

        // Flip the tilt by negating the basis' y/z cross terms (same as the speed label under the grid). Reading an
        // angle back out of the scaled basis doesn't work
        var basis = combo.Transform.Basis;
        basis.Y = new Vector3(basis.Y.X, basis.Y.Y, -basis.Y.Z);
        basis.Z = new Vector3(basis.Z.X, -basis.Z.Y, basis.Z.Z);

        var origin = combo.Transform.Origin;
        pp.Transform = new Transform3D(basis, new Vector3(origin.X, -origin.Y, origin.Z));
        AddChild(pp);
    }
}
