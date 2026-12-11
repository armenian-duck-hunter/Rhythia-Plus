using Godot;

/// <summary>
/// Opens the in-game patch notes for every version
/// </summary>
public partial class ReleaseNotesButton : Button
{
    public override void _Ready()
    {
        base._Ready();

        Pressed += ChangelogPanel.ShowAll;
    }
}
