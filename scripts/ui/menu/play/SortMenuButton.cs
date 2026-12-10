using System;
using System.Linq;
using Godot;

public partial class SortMenuButton : Button, ISkinnable
{
    [Export]
    private Control panel;

    [Export]
    private Button order;

    [Export]
    private Label orderLabel;

    [Export]
    private VBoxContainer buttons;

    private Button previousButton;

    public override void _Ready()
    {
        Toggled += toggle;
        order.Pressed += toggleOrder;
        SkinManager.Instance.Loaded += UpdateSkin;

        previousButton = buttons.GetNode<Button>("Alphabetical");

        // Same look as the other sort options, matched to MapList.SortType by name
        var lastPlayed = (Button)buttons.GetNode<Button>("Mappers").Duplicate();
        lastPlayed.Name = "LastPlayed";
        lastPlayed.Text = "Last Played";
        lastPlayed.Disabled = false;
        buttons.AddChild(lastPlayed);

        var starRating = (Button)buttons.GetNode<Button>("Mappers").Duplicate();
        starRating.Name = "StarRating";
        starRating.Text = "Star Rating";
        starRating.Disabled = false;
        buttons.AddChild(starRating);

        foreach (Button button in buttons.GetChildren().Cast<Button>())
        {
            button.Pressed += () => selectSort(button);
        }

        UpdateSkin(SkinManager.Instance.Skin);

        // Show the sort restored from last time, once the map list has loaded it
        Callable.From(showCurrentSort).CallDeferred();
    }

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventMouseButton mouseButton && mouseButton.Pressed)
        {
            Rect2 rect = new(panel.GlobalPosition, panel.Size);
            Rect2 rect2 = new(GlobalPosition, Size);

            if (!rect.HasPoint(mouseButton.Position) && !rect2.HasPoint(mouseButton.Position))
            {
                ButtonPressed = false;
            }
        }
    }

    public void UpdateSkin(SkinProfile skin)
    {
        order.Icon = MapList.Instance.Ascending.Value ? skin.SortAscendButtonImage : skin.SortButtonImage;
        Icon = order.Icon;
    }

    private void toggle(bool toggled)
    {
        panel.Visible = toggled;
    }

    private void selectSort(Button button)
    {
        if (Enum.TryParse<MapList.SortType>(button.Name, true, out var result) && MapList.Instance.Sorting.Value != result)
        {
            previousButton?.Disabled = false;
            button.Disabled = true;
            previousButton = button;

            MapList.Instance.Sorting.Value = result;
        }
    }

    private void showCurrentSort()
    {
        if (MapList.Instance == null)
            return;

        foreach (Button button in buttons.GetChildren().Cast<Button>())
        {
            bool current = Enum.TryParse<MapList.SortType>(button.Name, true, out var type) && type == MapList.Instance.Sorting.Value;
            button.Disabled = current;

            if (current)
                previousButton = button;
        }

        orderLabel.Text = MapList.Instance.Ascending.Value ? "Ascending" : "Descending";
        UpdateSkin(SkinManager.Instance.Skin);
    }

    private void toggleOrder()
    {
        var skin = SkinManager.Instance.Skin;

        MapList.Instance.Ascending.Value = !MapList.Instance.Ascending.Value;
        orderLabel.Text = MapList.Instance.Ascending.Value ? "Ascending" : "Descending";
        order.Icon = MapList.Instance.Ascending.Value ? skin.SortAscendButtonImage : skin.SortButtonImage;

        Icon = order.Icon;
    }
}
