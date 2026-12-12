using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class MapManager : Node
{
    public static Bindable<Map> Selected { get; set; } = new(null);

    public static List<Map> Maps { get; set; } = [];

    public static event Action<Map> MapDeleted;

    public static event Action<Map> MapUpdated;

    public static bool Initialized = false;

    public static event Action<List<Map>> MapsInitialized;

    public override void _Ready()
    {
        MapCache.Initialize();
        Task.Run(() =>
        {
            MapCache.Load(true);

            if (!Initialized)
            {
                Initialized = true;
                MapsInitialized?.Invoke(Maps);
            }
        });
    }

    public static void Select(Map map)
    {
        Selected.Value = GetMapById(map.Id);
    }

    public static Map GetMapById(int id)
    {
        //     return Maps.Where(x => x.Id == id).First();
        return Maps.FirstOrDefault(x => x.Id == id);
    }

    public static void Update(Map map)
    {
        MapCache.UpdateMap(map);
        MapUpdated?.Invoke(map);
    }

    /// <summary>
    /// Mark a map as work in progress (no pp, listed under WIP maps) or complete. Written into its metadata.json so
    /// the flag goes wherever the map goes
    /// </summary>
    public static void SetWip(Map map, bool wip)
    {
        string from = MapUtil.FolderOf(map.Name, map.Wip);
        string to = Path.Combine(wip ? MapUtil.WipFolder : MapsFolder, map.Name).Replace('\\', '/');
        string metadataPath = Path.Combine(to, "metadata.json");

        try
        {
            // The map moves between the maps and WIP folders
            if (Path.GetFullPath(from) != Path.GetFullPath(to))
            {
                if (Directory.Exists(to))
                    throw new IOException($"there's already a map called {map.Name} in the {(wip ? "WIP" : "maps")} folder");

                Directory.CreateDirectory(Path.GetDirectoryName(to));
                Directory.Move(from, to);
            }

            Variant parsed = Json.ParseString(File.ReadAllText(metadataPath));

            if (parsed.VariantType != Variant.Type.Dictionary)
                throw new InvalidDataException("metadata.json isn't an object");

            var metadata = parsed.AsGodotDictionary();
            metadata["Wip"] = wip;
            File.WriteAllText(metadataPath, Json.Stringify(metadata, "\t"));

            // Keep the cache in step so it doesn't think the map changed on disk
            string objectsPath = Path.Combine(to, "objects.phxmo");
            map.MetadataObjectHash = Convert.ToHexStringLower(Util.Misc.HashFiles([metadataPath, objectsPath]));
            map.LastModifiedMetadata = File.GetLastWriteTime(metadataPath).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception exception)
        {
            Logger.Error($"Couldn't change {map.Name} to {(wip ? "WIP" : "complete")}: {exception.Message}");
            _ = ToastNotification.Notify("Couldn't update the map", 2);
            return;
        }

        map.Wip = wip;
        map.FolderPath = to;

        foreach (var listed in Maps.Where(listed => listed.Name == map.Name && listed != map))
        {
            listed.Wip = wip;
            listed.FolderPath = to;
        }

        Update(map);
        PPDatabase.NotifyMapsChanged();
        _ = ToastNotification.Notify(wip ? $"{map.PrettyTitle} moved to WIP maps" : $"{map.PrettyTitle} marked complete");
    }

    public static void InsertVideo(Map map, string path)
    {
        Godot.FileAccess file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
        byte[] videoBuffer = file.GetBuffer((long)file.GetLength());
        file.Close();

        map.VideoBuffer = videoBuffer;

        var oldmap = MapParser.Decode(map.FolderPath);

        map.Mappers = map.CachedMappers.Split("_");
        map.AudioBuffer = oldmap.AudioBuffer;
        map.CoverBuffer = oldmap.CoverBuffer;

        Directory.Delete(map.FolderPath);

        MapParser.Encode(map);
        map.FolderPath = MapCache.GetMd5Checksum(map.FolderPath);
        Update(map);
    }

    public static void RemoveVideo(Map map)
    {
        _ = Godot.FileAccess.Open(map.FolderPath, Godot.FileAccess.ModeFlags.Read);

        map.VideoBuffer = null;

        var oldmap = MapParser.Decode(map.FolderPath);

        map.Mappers = map.PrettyMappers.Split(" ");
        map.AudioBuffer = oldmap.AudioBuffer;
        map.CoverBuffer = oldmap.CoverBuffer;

        File.Delete(map.FolderPath);

        MapParser.Encode(map);
        map.MetadataObjectHash = MapCache.GetMd5Checksum(map.FolderPath);
        Update(map);
    }

    public static void Delete(Map map)
    {
        try
        {
            try
            {
                Directory.Delete(map.FolderPath, true);
                if (!Directory.Exists(map.FolderPath))
                {
                    Logger.Log($"{map.Title} has been deleted");
                }
            }
            catch
            {
                if (File.Exists(map.FolderPath) || Directory.Exists(map.FolderPath))
                {
                    Logger.Error("Unable to delete map");
                    return;
                }
            }

            MapCache.RemoveMap(map);
            Maps.RemoveAll(x => x.Id == map.Id);

            Callable
                .From(() =>
                {
                    _ = ToastNotification.Notify($"Deleted {map.PrettyTitle}!");
                })
                .CallDeferred();
            Callable.From(() => MapDeleted?.Invoke(map)).CallDeferred();
        }
        catch (Exception e)
        {
            Logger.Error(e.Message);
        }
    }

    public static void Sanitize(Map map)
    {
        string sanitizedTitle = Util.String.SanitizeZalgo(map.PrettyTitle);
        string sanitizedMappers = Util.String.SanitizeZalgo(map.PrettyMappers);
        string sanitizedDiffName = Util.String.SanitizeZalgo(map.DifficultyName);

        bool updated = sanitizedTitle != map.PrettyTitle || sanitizedMappers != map.PrettyMappers || sanitizedDiffName != map.DifficultyName;

        if (updated)
        {
            map.PrettyTitle = sanitizedTitle;
            map.PrettyMappers = sanitizedMappers;
            map.DifficultyName = sanitizedDiffName;

            Update(map);
            Logger.Log($"Sanitized map {map.Name}");
        }
    }

    public static string MapsFolder => $"{Constants.USER_FOLDER}/maps";
}
