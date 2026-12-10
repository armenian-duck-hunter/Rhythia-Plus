using System.Collections.Generic;

/// <summary>
/// Who gets to pick maps, like osu!'s queue modes
/// </summary>
public enum QueueMode
{
    /// <summary>
    /// Only the host picks, the map stays selected between matches
    /// </summary>
    HostOnly,

    /// <summary>
    /// Anyone can queue maps, played first come first served
    /// </summary>
    AllPlayers,

    /// <summary>
    /// Anyone can queue maps, players take turns
    /// </summary>
    RoundRobin,
}

/// <summary>
/// A map someone picked to play, along with the settings they picked it with
/// </summary>
public class QueueItem
{
    public int Id { get; set; }
    public long OwnerId { get; set; }
    public string OwnerName { get; set; } = "";

    public string MapName { get; set; } = "";
    public string MapHash { get; set; } = "";
    public string Title { get; set; } = "";
    public string Mappers { get; set; } = "";
    public string DifficultyName { get; set; } = "";
    public int Difficulty { get; set; }
    public int Length { get; set; }

    /// <summary>
    /// Star rating at 1x, worked out by whoever picked the map so players still downloading it can see it too
    /// </summary>
    public double Stars { get; set; }

    public double Speed { get; set; } = 1;
    public double StartFrom { get; set; }
    public string CameraMode { get; set; } = "";
    public string[] Mods { get; set; } = [];

    public QueueItem Clone() => (QueueItem)MemberwiseClone();
}

/// <summary>
/// The host's view of what plays next, synced to everyone
/// </summary>
public class RoomInfo
{
    public QueueMode Mode { get; set; } = QueueMode.HostOnly;

    /// <summary>
    /// What the next match will play, or null if nothing is picked
    /// </summary>
    public QueueItem Current { get; set; }

    /// <summary>
    /// Items after <see cref="Current"/>, in play order
    /// </summary>
    public List<QueueItem> Upcoming { get; set; } = [];
}
