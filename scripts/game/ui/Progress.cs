using System;
using Godot;

public partial class Progress : UIComponent
{
    private Label3D label;

    public override void Init()
    {
        label = GetNode<Label3D>("Label");
        label.Visible = !Runner.Attempt.Settings.SuperSimpleHUD;
    }

    public override void Process(double delta, Attempt attempt)
    {
        string time = $"{Util.String.FormatTime(Math.Max(0, attempt.Progress) / 1000)} / {Util.String.FormatTime(attempt.Length / 1000)}";

        // Star rating at this speed to the right of the timer, in the same label so it stays centered with it
        string stars = $"{attempt.StarsAtSpeed:F2}★{(attempt.Ranked || attempt.IsReplay ? "" : " (unranked)")}";

        label.Text = $"{time}  ·  {stars}";
    }
}
