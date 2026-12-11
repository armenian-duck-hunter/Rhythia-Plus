using System;
using System.IO;
using Godot;

/// <summary>
/// The patch notes for each version, newest first, and whether the player has read the current one
/// </summary>
public static class Changelog
{
    public record Section(string Header, string[] Changes);

    public record Release(string Version, string Summary, Section[] Sections, string Link = null);

    public static readonly Release[] RELEASES =
    [
        new(
            "0.3.1",
            "Rhythia+ gets its own user folder",
            [
                new(
                    "User Data",
                    [
                        "Rhythia+ now keeps its data in its own RhythiaPlus folder, separate from Rhythia",
                        "Your Rhythia maps, scores, replays, skins and settings are imported automatically on first launch",
                        "Maps are shared between the two folders, so they don't take up space twice",
                    ]
                ),
                new("Fixes", ["The auto updater on Linux now installs the update instead of just closing the game"]),
            ]
        ),
        new(
            "0.3.0",
            "The first Rhythia+ release",
            [
                new(
                    "Multiplayer",
                    [
                        "Host or join a room by IP, no server needed",
                        "Maps you're missing are sent over by the host automatically",
                        "osu!-style lobby with players, map card, settings and chat",
                        "Queue modes: host only, all players, or round robin",
                        "Synced countdown before each map, and host force start",
                        "Live leaderboard next to the playfield and a match results screen",
                        "Failing keeps you in at 0.5x score, giving up lets you spectate",
                        "Vote to skip the rest of a map",
                    ]
                ),
                new(
                    "Performance Points",
                    [
                        "Every pass earns pp, weighted into a total like osu!",
                        "Star ratings in song select, rooms and in game, adjusted for speed",
                        "Live pp counter while you play",
                        "Click your pp in the top right to see your best plays and their replays",
                    ]
                ),
                new(
                    "Tablet",
                    [
                        "Tablet Input: the cursor follows your pen inside the play area",
                        "Override Tablet Sensitivity to apply your sensitivity to the tablet",
                        "Outside Cursor shows where your pen is when it leaves the play area",
                        "F4 regrabs the cursor if it gets stuck",
                    ]
                ),
                new(
                    "Customization",
                    [
                        "Create and edit note colorsets with a color picker",
                        "Custom cursor images and cursor color tint",
                        "New OLED game space: pitch black and completely still",
                        "Optional countdown before maps in singleplayer",
                    ]
                ),
                new("Song Select", ["Two new sorting methods: Last Played and Star Rating", "Sort selection is saved across game sessions"]),
            ]
        ),
        new("0.2.0", "The original Rhythia release Rhythia+ is built on", [], "https://github.com/Rhythia/Client/releases/tag/0.2.0"),
    ];

    public static string CurrentVersion => (string)ProjectSettings.GetSetting("application/config/version");

    public static Release Current => Array.Find(RELEASES, release => release.Version == CurrentVersion) ?? RELEASES[0];

    private static string seenPath => $"{Constants.USER_FOLDER}/changelog_seen.txt";

    /// <summary>
    /// The last version whose notes the player has read
    /// </summary>
    public static string SeenVersion
    {
        get
        {
            try
            {
                return File.Exists(seenPath) ? File.ReadAllText(seenPath).Trim() : "";
            }
            catch
            {
                return "";
            }
        }
    }

    public static bool HasUnread => SeenVersion != CurrentVersion;

    public static void MarkRead()
    {
        try
        {
            File.WriteAllText(seenPath, CurrentVersion);
        }
        catch (Exception exception)
        {
            Logger.Error($"Changelog: couldn't save that the notes were read: {exception.Message}");
        }
    }
}
