using System;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using Godot;
using Octokit;
using Updatum;

public class Releases
{
    public static Version GetCurrentVersion => Version.Parse((string)ProjectSettings.GetSetting("application/config/version"));

    // Rhythia+ releases, not upstream Rhythia's, so an update never swaps the fork for the original client
    public static readonly UpdatumManager MANAGER = new("armenian-duck-hunter", "Rhythia-Plus", currentVersion: GetCurrentVersion)
    {
        AssetRegexPattern = $"{OS.GetName()}",
    };

    // TODO: Add update request in menus when updates are found
    public static void Initialize()
    {
        MANAGER.AutoUpdateCheckTimer.Interval = TimeSpan.FromHours(1).TotalMilliseconds;
    }

    public static async Task<bool> CheckForUpdatesAsync() => await MANAGER.CheckForUpdatesAsync();

    /// <summary>
    /// Download and install the latest release. True if the install started (the game is closing), false if
    /// anything failed so the caller can carry on
    /// </summary>
    public static async Task<bool> UpdateToLatest()
    {
        try
        {
            var release = await DownloadReleaseAsync();

            if (release == null)
                return false;

            return await InstallUpdateAsync(release);
        }
        catch (Exception exception)
        {
            Logger.Error($"Update: failed: {exception.Message}");
            return false;
        }
    }

    public static async Task<UpdatumDownloadedAsset> DownloadReleaseAsync(Release release = null)
    {
        release ??= MANAGER.LatestRelease;

        if (release == null)
        {
            return null;
        }

        var asset = await MANAGER.DownloadUpdateAsync(release);
        return asset;
    }

    public static async Task<bool> InstallUpdateAsync(UpdatumDownloadedAsset asset)
    {
        if (OS.HasFeature("editor") || OS.HasFeature("debug"))
        {
            Logger.Error("Can not install update while in editor/debug");
            return false;
        }

        if (asset == null || !asset.FileExists)
        {
            Logger.Error("Update: nothing was downloaded to install");
            return false;
        }

        // Updatum's Linux script closes the game with `pkill -f <exe name>`, which also matches the script's own
        // file name (/tmp/<exe name>-UpdatumAutoUpgrade.sh), so it kills itself before copying anything
        if (OS.GetName() == "Linux" && asset.FileExtension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            return installLinuxZip(asset);

        // Updatum's Windows installer ends the game abruptly while Godot is still running, which shows a
        // "Fail Fast Exception" box, and its robocopy step doesn't work under Wine. Same approach as Linux instead
        if (OS.GetName() == "Windows" && asset.FileExtension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            return installWindowsZip(asset);

        return await MANAGER.InstallUpdateAsync(asset);
    }

    /// <summary>
    /// Unpack the update next to the download, then hand off to a script that waits for this process (by ID) to exit,
    /// copies the new files over the install, and starts the new version
    /// </summary>
    /// <summary>
    /// Unpack the update, then hand off to a batch script that waits for this process to close (by ID), copies the
    /// new files over the install (retrying while they're still locked), and starts the new version. The game quits
    /// normally instead of being killed
    /// </summary>
    private static bool installWindowsZip(UpdatumDownloadedAsset asset)
    {
        try
        {
            string executable = OS.GetExecutablePath().Replace('/', '\\');
            string installFolder = Path.GetDirectoryName(executable);
            string extracted = Path.Combine(Path.GetTempPath(), $"RhythiaPlus-update-{asset.TagVersionStr}");

            if (Directory.Exists(extracted))
                Directory.Delete(extracted, true);

            ZipFile.ExtractToDirectory(asset.FilePath, extracted);

            // Start whichever executable the new release ships, falling back to the current one
            string newExecutable = Array.Find(Directory.GetFiles(extracted), file => file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            string launch = Path.Combine(installFolder, Path.GetFileName(newExecutable ?? executable));
            int pid = OS.GetProcessId();

            string script = Path.Combine(Path.GetTempPath(), "RhythiaPlus-update.bat");
            string[] lines =
            [
                "@echo off",
                "rem Rhythia+ updater: waits for the game to close, copies the new version over it, starts it",
                "setlocal enabledelayedexpansion",
                "set tries=0",
                ":wait",
                $"tasklist /FI \"PID eq {pid}\" 2>nul | find \"{pid}\" >nul",
                "if not errorlevel 1 (",
                "  set /a tries+=1",
                "  if !tries! lss 60 (",
                "    ping -n 2 127.0.0.1 >nul",
                "    goto wait",
                "  )",
                ")",
                "set tries=0",
                ":copy",
                $"xcopy \"{extracted}\\*\" \"{installFolder}\" /E /H /Y /I /Q >nul",
                "if errorlevel 1 (",
                "  set /a tries+=1",
                "  if !tries! lss 30 (",
                "    ping -n 2 127.0.0.1 >nul",
                "    goto copy",
                "  )",
                ")",
                $"rmdir /S /Q \"{extracted}\"",
                $"del /Q \"{asset.FilePath.Replace('/', '\\')}\"",
                $"cd /D \"{installFolder}\"",
                $"start \"\" \"{launch}\"",
                "(goto) 2>nul & del \"%~f0\"",
            ];

            File.WriteAllText(script, string.Join("\r\n", lines) + "\r\n");

            OS.CreateProcess("cmd.exe", ["/C", script]);
            Logger.Log($"Update: installing {asset.TagVersionStr} into {installFolder}");

            ((SceneTree)Engine.GetMainLoop()).Quit();

            return true;
        }
        catch (Exception exception)
        {
            Logger.Error($"Update: couldn't install: {exception.Message}");
            return false;
        }
    }

    private static bool installLinuxZip(UpdatumDownloadedAsset asset)
    {
        try
        {
            string executable = OS.GetExecutablePath();
            string installFolder = Path.GetDirectoryName(executable);
            string extracted = Path.Combine(Path.GetTempPath(), $"RhythiaPlus-update-{asset.TagVersionStr}");

            if (Directory.Exists(extracted))
                Directory.Delete(extracted, true);

            ZipFile.ExtractToDirectory(asset.FilePath, extracted);

            // Start whichever executable the new release ships, falling back to the current one
            string newExecutable = Array.Find(Directory.GetFiles(extracted), file => !file.EndsWith(".so"));
            string launch = Path.Combine(installFolder, Path.GetFileName(newExecutable ?? executable));

            string script = Path.Combine(Path.GetTempPath(), "RhythiaPlus-update.sh");
            File.WriteAllText(
                script,
                $$"""
                #!/usr/bin/env bash
                # Rhythia+ updater, waits for the game to close and copies the new version over it
                pid={{OS.GetProcessId()}}
                source={{quote(extracted)}}
                destination={{quote(installFolder)}}
                launch={{quote(launch)}}

                for _ in $(seq 1 60); do
                  kill -0 "$pid" 2>/dev/null || break
                  sleep 0.5
                done
                kill -KILL "$pid" 2>/dev/null

                cp -af "$source/." "$destination/" || exit 1
                chmod +x "$launch"
                rm -rf "$source" {{quote(asset.FilePath)}}

                cd "$destination"
                nohup "$launch" >/dev/null 2>&1 &
                rm -f -- "$0"

                """
            );

            OS.CreateProcess("bash", [script]);
            Logger.Log($"Update: installing {asset.TagVersionStr} into {installFolder}");

            ((SceneTree)Engine.GetMainLoop()).Quit();

            return true;
        }
        catch (Exception exception)
        {
            Logger.Error($"Update: couldn't install: {exception.Message}");
            return false;
        }
    }

    private static string quote(string value) => $"'{value.Replace("'", "'\\''")}'";
}
