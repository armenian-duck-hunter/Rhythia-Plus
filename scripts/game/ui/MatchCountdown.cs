using Godot;

/// <summary>
/// Countdown in the middle of the grid: in multiplayer waiting for everyone to load, then 3, 2, 1, GO. Single player
/// shows the same countdown when the Countdown setting is on
/// </summary>
public partial class MatchCountdown : UIComponent
{
    private Label3D label;

    public override void Init()
    {
        if (label == null)
        {
            // Same font and outline style as the combo counter, centered on the grid and a little in front of it
            var combo = GetParent().GetNode<Label3D>("Combo/Label");
            label = (Label3D)combo.Duplicate();

            var basis = combo.Transform.Basis.Orthonormalized().Scaled(combo.Transform.Basis.Scale * 1.2f);
            label.Transform = new Transform3D(Basis.Identity.Scaled(basis.Scale), new Vector3(0, 0, combo.Transform.Origin.Z + 0.1f));
            label.Modulate = Colors.White;
            label.OutlineModulate = new Color(0, 0, 0, 0.6f);
            AddChild(label);
        }

        label.Visible = false;
    }

    public override void Process(double delta, Attempt attempt)
    {
        string text =
            Runner.Spectating ? null
            : attempt.Multiplayer ? Lobby.CountdownText
            : singlePlayerText();

        label.Visible = text != null;

        if (text != null)
        {
            label.Text = text;

            // Waiting is smaller and dimmer than the numbers
            bool waiting = text.Length > 3;
            label.FontSize = waiting ? 28 : 64;
            label.Modulate = waiting ? new Color(1, 1, 1, 0.7f) : Colors.White;
        }
    }

    private string singlePlayerText()
    {
        if (Runner.CountdownEndsAt == 0)
            return null;

        long remaining = (long)Runner.CountdownEndsAt - (long)Time.GetTicksMsec();

        if (remaining > 0)
            return $"{System.Math.Ceiling(remaining / 1000.0)}";

        return remaining > -600 ? "GO!" : null;
    }
}
