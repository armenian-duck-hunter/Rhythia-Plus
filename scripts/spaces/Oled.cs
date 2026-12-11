using Godot;

namespace Spaces;

/// <summary>
/// Pitch black and completely still: nothing in the background reacts to hits or the map
/// </summary>
public partial class Oled : BaseSpace
{
    public override void _Process(double delta) { }

    public override void OnHit(uint combo) { }

    public override void UpdateMap(Map map) { }
}
