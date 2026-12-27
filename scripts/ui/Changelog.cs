using System;
using System.IO;
using System.Linq;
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
            "0.5.1",
            "Steam invites in one place",
            [
                new(
                    "Steam multiplayer",
                    [
                        "New Invites button on the multiplayer page lists the latest invite from each friend, with a count",
                        "Join an invite with one click, or dismiss it",
                        "Invites to rooms that have closed disappear on their own",
                    ]
                ),
            ]
        ),
        new(
            "0.5.0",
            "Play with friends through Steam",
            [
                new(
                    "Steam multiplayer",
                    [
                        "Host a friends-only room on Steam, no IP addresses or port forwarding needed",
                        "Friends join from your Steam profile, a Steam invite, or by pasting your lobby ID",
                        "Invite opens an in-game list of your online Steam friends with their profile pictures",
                        "Steam players show their profile picture in the room",
                        "Direct IP still works the same as before, and the game runs fine without Steam",
                    ]
                ),
                new("Multiplayer", ["Everyone in a room needs 0.5.0"]),
            ]
        ),
        new(
            "0.4.8",
            "A big star rating and pp rebalance",
            [
                new(
                    "Star ratings",
                    [
                        "Speed counts for more than jump distance: very wide off-grid jumps no longer outrate fast full-board ones",
                        "Back-and-forth jumps and maps that stay hard the whole way through rate higher",
                        "Very fast slider lines get extra credit, so the hardest ones can sit above jump maps",
                    ]
                ),
                new(
                    "pp",
                    [
                        "Maps above 7 stars are worth more, so the hardest maps pull further ahead",
                        "Jump maps keep their star rating but don't get the extra top-end pp that fast sliders and streams do",
                        "Star ratings and your plays are recalculated",
                    ]
                ),
                new(
                    "Fixes",
                    [
                        "The pp tab opens without a lag spike",
                        "Clicking a score in the pp tab opens its results",
                        "Leaving the results screen sets the song back to your chosen speed",
                    ]
                ),
                new("Multiplayer", ["Everyone in a room needs 0.4.8, so pp and star ratings match"]),
            ]
        ),
        new(
            "0.4.7",
            "Pausing disqualifies again, and editor dragging fixes",
            [
                new("Gameplay", ["Pausing during a solo play disqualifies it again"]),
                new("pp", ["Sliders are worth a little more, and star ratings and plays are recalculated"]),
                new(
                    "Map Editor",
                    [
                        "Notes off the side of the board can be grabbed and dragged back",
                        "Dragging a group of notes stops at the edge together, so none get pushed off the board",
                    ]
                ),
                new("Discord", ["Your Discord status shows Rhythia+ and its version"]),
                new("Stats", ["New Time in Editor stat for all the time spent in the map editor"]),
            ]
        ),
        new(
            "0.4.6",
            "Fairer pp for speed changes and jump bursts",
            [
                new(
                    "pp",
                    [
                        "Maps are now rated from their notes at the speed you play, instead of an estimate",
                        "Slowed-down plays are worth much less and sped-up plays much more, like a map that hard",
                        "Jumps out of stacked notes and stacked bursts are no longer overrated",
                        "Star ratings and your existing plays are recalculated",
                    ]
                ),
                new("Song Select", ["The selected map's stars, difficulty graph and results use its real rating at your speed"]),
                new("Interface", ["See-through menu buttons blur what's behind them"]),
            ]
        ),
        new(
            "0.4.5",
            "A new results screen and speed-rated pp",
            [
                new(
                    "Results",
                    [
                        "New results screen with accuracy, score, max combo, notes hit, misses and pp",
                        "Shows how much your total pp went up, including when you beat your own score",
                        "The difficulty graph replaces the hit graph, with your misses marked on the line",
                        "Maps without a cover show the menu background",
                        "Clicking View on a score opens its results, with Watch Replay from there",
                    ]
                ),
                new(
                    "pp",
                    [
                        "Maps are now rated at the speed you play them, so speed-ups are worth more on harder maps",
                        "The pp multiplier next to Speed in song select shows this for the selected map",
                        "Your existing plays are recalculated",
                    ]
                ),
                new(
                    "Song Select",
                    [
                        "The song preview starts 2 seconds before the map's first difficulty spike",
                        "The difficulty graph shows the map's normal song time at any speed",
                    ]
                ),
                new("Interface", ["Rhythia+ panels blur what's behind them"]),
            ]
        ),
        new(
            "0.4.4",
            "A cleaner look for the Rhythia+ menus",
            [
                new(
                    "Interface",
                    [
                        "Rhythia+ menus now match the rest of the game: see-through black panels with red highlights",
                        "Buttons and list rows look and react like the game's own",
                        "Long explanations are gone, with short labels instead",
                        "The editor's shortcut list is now a compact table",
                    ]
                ),
            ]
        ),
        new(
            "0.4.3",
            "Updating works properly again",
            [
                new(
                    "Fixes",
                    [
                        "Pressing Update no longer loads into the main menu halfway through the download and crashes later",
                        "If an update can't be downloaded or installed, the game says so and starts normally",
                    ]
                ),
            ]
        ),
        new(
            "0.4.2",
            "Fixes for the start-from slider and Windows updates",
            [
                new(
                    "Fixes",
                    [
                        "The start-from slider in song select no longer jumps to the end of the song",
                        "Updating on Windows no longer shows a Fail Fast error, the game closes cleanly before installing",
                        "If you skip versions, the patch notes now show every version you missed, newest first",
                    ]
                ),
            ]
        ),
        new(
            "0.4.1",
            "Difficulty graphs, modifier pp and aim accuracy",
            [
                new(
                    "Song Select",
                    [
                        "New DIFFICULTY button: a graph of the map's star rating over the song, hover for each stretch",
                        "The total pp multiplier (speed and modifiers) shows next to the Speed and Modifiers titles",
                    ]
                ),
                new(
                    "Modifier pp",
                    [
                        "Modifiers now give bonus pp: Strobe +30%, Vortex +10%, Ghost +10%, Earthquake +5%, Chaos +2.5%",
                        "Bonuses add together, and No Fail and Autoplay give no pp",
                        "Your existing modded plays are recalculated with the bonus",
                    ]
                ),
                new(
                    "Aim Accuracy",
                    [
                        "A second accuracy for how close to the middle of the notes you hit, the same precision pp uses",
                        "Shown under the main accuracy in game, on results, replays, leaderboards and multiplayer",
                    ]
                ),
                new("Fixes", ["Dragging notes in the editor keeps working if the mouse leaves the editor and comes back"]),
            ]
        ),
        new(
            "0.4.0",
            "The map editor",
            [
                new(
                    "Map Editor",
                    [
                        "New Map Editor on the main menu: make new maps, edit yours, or import one to edit",
                        "Place notes on the grid with the mouse or Q W E / A S D / Z X C, with quantum (off-grid) placement",
                        "Timeline with waveform, bar and beat ticks, drag to scroll, right drag to select, drag selections to move",
                        "Timing points, BPM tapper, osu! timing import, metronome and beat snap up to 1/32",
                        "Pattern tools: flip, rotate, scale, Bezier curves, paste reversed and pattern binds 0-9",
                        "Bookmarks, autosave, undo and redo, and the last 5 saves kept as history",
                        "Playtest from anywhere in the map, with no pp or scores recorded",
                    ]
                ),
                new(
                    "Collaborative Mapping",
                    [
                        "Host a mapping session from the Map Editor screen and share a 4-digit code",
                        "Friends join with your IP and the code, and everyone edits the same map live",
                        "See everyone's selection and playhead on the timeline in their color",
                    ]
                ),
                new(
                    "WIP Maps",
                    [
                        "Work in progress maps live in their own WIP folder and give no pp until marked complete",
                        "WIP Maps toggle in song select, with Mark Complete and Mark WIP buttons",
                        "WIP maps shared in multiplayer install into the other player's WIP folder",
                    ]
                ),
                new(
                    "Fixes",
                    [
                        "Songs in any format (flac, wav, m4a...) are converted to ogg so they always play",
                        "Notifications show on top of the editor and other overlays",
                        "Fixed a crash when quitting after playing a map",
                    ]
                ),
            ]
        ),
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

    /// <summary>
    /// The releases to show on launch, newest first: every version since the one last seen (so skipping versions
    /// doesn't hide their notes), or just the current one for someone who's never seen any
    /// </summary>
    public static Release[] Unread()
    {
        var current = parse(CurrentVersion);

        if (parse(SeenVersion) is not Version seen || current == null)
            return [Current];

        var missed = RELEASES
            .Where(release => parse(release.Version) is Version version && version > seen && version <= current)
            .OrderByDescending(release => parse(release.Version))
            .ToArray();

        return missed.Length > 0 ? missed : [Current];
    }

    private static Version parse(string version) => Version.TryParse(version?.Trim().TrimStart('v'), out var parsed) ? parsed : null;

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
