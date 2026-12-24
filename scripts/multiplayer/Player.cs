public class Player(string name = "Player")
{
    public string Name { get; set; } = name;
    public long Id { get; set; } = 1;
    public bool Ready { get; set; } = false;

    /// <summary>
    /// Whether this player has the room's current map installed
    /// </summary>
    public bool HasMap { get; set; } = true;

    /// <summary>
    /// Map download progress from 0 to 1, or -1 when not downloading
    /// </summary>
    public float Download { get; set; } = -1;

    /// <summary>
    /// The player's weighted total pp, shown in the lobby
    /// </summary>
    public double TotalPP { get; set; } = 0;

    /// <summary>
    /// Set by the host from the Steam connection, 0 for direct IP players
    /// </summary>
    public long SteamId { get; set; } = 0;

    // Live match stats
    public bool Playing { get; set; } = false;
    public bool Finished { get; set; } = false;
    public bool Alive { get; set; } = true;
    public uint Score { get; set; } = 0;
    public uint Combo { get; set; } = 0;
    public uint MaxCombo { get; set; } = 0;
    public uint Misses { get; set; } = 0;
    public double Accuracy { get; set; } = 100;
    public double Progress { get; set; } = 0;
    public double PP { get; set; } = 0;

    public double AimAccuracy { get; set; } = 100;

    public void ResetStats()
    {
        Playing = false;
        Finished = false;
        Alive = true;
        Score = 0;
        Combo = 0;
        MaxCombo = 0;
        Misses = 0;
        Accuracy = 100;
        Progress = 0;
        PP = 0;
    }

    public override string ToString() => $"{Name}";
}
