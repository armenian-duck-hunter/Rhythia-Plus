using System;
using System.IO;
using System.Runtime.InteropServices;
using Godot;
using SQLite;
using SQLitePCL;

/// <summary>
/// Rhythia+ keeps its own user folder, separate from the original Rhythia client's, so the two never overwrite each
/// other's data. On the first launch the Rhythia data (maps, scores, replays, skins, settings) is copied over once.
/// Maps are hard linked rather than copied where possible, so they don't take up the space twice
/// </summary>
public static class RhythiaImport
{
    // Rebuilt by Godot or not worth carrying over
    private static readonly string[] skipped = ["shader_cache", "vulkan", "logs", "objectdb_snapshots", "user_folder_path.txt"];

    private static int linked;
    private static int copied;

    /// <summary>
    /// Copy the original client's user data into <paramref name="destination"/>, if there is any. Only call this on
    /// the first launch, before anything else reads the user folder
    /// </summary>
    public static void Run(string destination)
    {
        string source = findRhythiaFolder(destination);

        if (source == null)
            return;

        try
        {
            Logger.Log($"Importing Rhythia data from {source}");

            linked = 0;
            copied = 0;
            copyFolder(source, destination, true);
            fixMapPaths(source, destination);

            File.WriteAllText(Path.Combine(destination, "imported_from_rhythia.txt"), $"Imported from {source} on {DateTime.Now:yyyy-MM-dd HH:mm}\n");

            Logger.Log($"Imported Rhythia data: {linked} files linked, {copied} copied");
        }
        catch (Exception exception)
        {
            Logger.Error($"Couldn't import Rhythia data: {exception.Message}");
        }
    }

    /// <summary>
    /// The original client's user folder: its default location next to ours, or wherever it was moved to with
    /// Set User Folder Path
    /// </summary>
    private static string findRhythiaFolder(string destination)
    {
        string folder = Path.Combine(Path.GetDirectoryName(destination.TrimEnd('/', '\\')) ?? "", "Rhythia");
        string pointer = Path.Combine(folder, "user_folder_path.txt");

        if (File.Exists(pointer))
        {
            foreach (string line in File.ReadAllLines(pointer))
            {
                string moved = line.TrimEnd('\r');

                if (moved.StartsWith("CurrentDir:") && Directory.Exists(moved["CurrentDir:".Length..]))
                    folder = moved["CurrentDir:".Length..];
            }
        }

        bool same = Path.GetFullPath(folder).TrimEnd('/', '\\') == Path.GetFullPath(destination).TrimEnd('/', '\\');

        return !same && Directory.Exists(folder) ? folder : null;
    }

    private static void copyFolder(string source, string destination, bool root)
    {
        Directory.CreateDirectory(destination);

        foreach (string file in Directory.GetFiles(source))
        {
            string name = Path.GetFileName(file);
            string target = Path.Combine(destination, name);

            if ((root && Array.IndexOf(skipped, name) >= 0) || File.Exists(target))
                continue;

            // Maps are written once and never edited in place, so both clients can share the same files. Everything
            // else (settings, scores, the database) gets its own copy so each client can change it freely
            if (isInMaps(file) && hardLink(file, target))
            {
                linked++;
                continue;
            }

            File.Copy(file, target);
            copied++;
        }

        foreach (string folder in Directory.GetDirectories(source))
        {
            string name = Path.GetFileName(folder);

            if (root && Array.IndexOf(skipped, name) >= 0)
                continue;

            copyFolder(folder, Path.Combine(destination, name), false);
        }
    }

    private static bool isInMaps(string file) => file.Replace('\\', '/').Contains("/maps/");

    /// <summary>
    /// The map cache stores each map's full path, so point the copied entries at our maps folder. Otherwise they'd
    /// look missing and get re-added, losing favorites
    /// </summary>
    private static void fixMapPaths(string source, string destination)
    {
        string database = Path.Combine(destination, "data.db");

        if (!File.Exists(database))
            return;

        string from = source.Replace('\\', '/').TrimEnd('/');
        string to = destination.Replace('\\', '/').TrimEnd('/');

        Batteries.Init();
        using var connection = new SQLiteConnection(database);
        int updated = connection.Execute(
            "UPDATE Map SET FolderPath = ? || substr(FolderPath, ?) WHERE substr(FolderPath, 1, ?) = ?",
            to,
            from.Length + 1,
            from.Length,
            from
        );

        Logger.Log($"Pointed {updated} cached maps at the Rhythia+ maps folder");
    }

    private static bool hardLink(string existing, string link)
    {
        try
        {
            return OperatingSystem.IsWindows() ? CreateHardLinkW(link, existing, IntPtr.Zero) : link_unix(existing, link) == 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int link_unix(string oldpath, string newpath);
}
