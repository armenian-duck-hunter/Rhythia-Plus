using System.Collections.Generic;
using Godot;

public class SettingsList<[MustBeVariant] T> : ISettingsList
{
    public SettingsList(T value)
    {
        SelectedValue = value;
        DefaultValue = value;
        Values.Add(value);
    }

    public T SelectedValue { get; set; } = default;

    public T DefaultValue { get; set; } = default;

    public List<T> Values { get; set; } = [];

    /// <summary>
    /// Entries shown after the values that run something instead of being selected, e.g. "Create new..."
    /// </summary>
    public List<SettingsListAction> Actions { get; set; } = [];

    IReadOnlyList<SettingsListAction> ISettingsList.Actions => Actions;

    Variant ISettingsList.DefaultValue => Variant.From(DefaultValue);

    Variant ISettingsList.SelectedValue
    {
        get => Variant.From(SelectedValue);
        set => SelectedValue = value.As<T>();
    }

    IList<Variant> ISettingsList.Values => VariantUtil.ToList(Values);
}
