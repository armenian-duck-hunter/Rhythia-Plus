using System.IO;

internal static class MapUtil
{
    public static string MapsFolder => $"{Constants.USER_FOLDER}/maps";

    /// <summary>
    /// Work in progress maps live here instead of the maps folder until they're marked complete
    /// </summary>
    public static string WipFolder => $"{Constants.USER_FOLDER}/wip";

    /// <summary>
    /// Where a map's folder is: the WIP folder for WIP maps, the maps folder otherwise
    /// </summary>
    public static string FolderOf(Map map) => FolderOf(map.Name, map.Wip);

    /// <summary>
    /// Where a map's folder is by name. Prefers the folder matching the WIP flag when given, but falls back to
    /// wherever the map actually is
    /// </summary>
    public static string FolderOf(string name, bool? wip = null)
    {
        string inWip = $"{WipFolder}/{name}";
        string inMaps = $"{MapsFolder}/{name}";

        return wip switch
        {
            true => Directory.Exists(inWip) || !Directory.Exists(inMaps) ? inWip : inMaps,
            false => Directory.Exists(inMaps) || !Directory.Exists(inWip) ? inMaps : inWip,
            _ => Directory.Exists(inWip) && !Directory.Exists(inMaps) ? inWip : inMaps,
        };
    }

    public static bool IsInWipFolder(string path) =>
        Path.GetFullPath(path).Replace('\\', '/').StartsWith(Path.GetFullPath(WipFolder).Replace('\\', '/') + "/", System.StringComparison.Ordinal);

    public static string MapsCacheFolder => $"{Constants.USER_FOLDER}/cache/maps";
}
