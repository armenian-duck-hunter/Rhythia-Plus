using System;

/// <summary>
/// A dropdown entry that runs something when picked rather than becoming the setting's value
/// </summary>
public record SettingsListAction(string Title, Action OnSelected);
