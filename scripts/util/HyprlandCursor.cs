using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Godot;

/// <summary>
/// Reads the real cursor position straight from Hyprland. Through XWayland, tablet pen positions arrive squeezed into
/// part of the window, but Hyprland's own cursor is where OpenTabletDriver put it, so the game can use that instead
/// of handling the pen at all
/// </summary>
public static class HyprlandCursor
{
    private static readonly string socket_path = findSocket();

    private static Vector2 windowOrigin;
    private static Vector2 windowSize;
    private static bool hasWindow;

    public static bool Available => socket_path != null;

    /// <summary>
    /// Where the game window sits on the desktop, needed to turn desktop positions into window positions. Call when
    /// the window may have moved (map start, coming back to the window)
    /// </summary>
    public static void RefreshWindow()
    {
        hasWindow = false;

        string reply = request("j/activewindow");

        if (reply == null)
            return;

        try
        {
            using var json = JsonDocument.Parse(reply);
            var root = json.RootElement;

            if (!root.TryGetProperty("at", out var at) || !root.TryGetProperty("size", out var size))
                return;

            windowOrigin = new Vector2(at[0].GetSingle(), at[1].GetSingle());
            windowSize = new Vector2(size[0].GetSingle(), size[1].GetSingle());
            hasWindow = windowSize.X > 0 && windowSize.Y > 0;
        }
        catch (Exception exception)
        {
            Logger.Error($"Hyprland: couldn't read the window position: {exception.Message}");
        }
    }

    /// <summary>
    /// The cursor in viewport pixels, or null if Hyprland can't be reached
    /// </summary>
    public static Vector2? Get(Vector2 viewportSize)
    {
        if (!Available)
            return null;

        if (!hasWindow)
            RefreshWindow();

        if (!hasWindow)
            return null;

        string reply = request("j/cursorpos");

        if (reply == null)
            return null;

        try
        {
            using var json = JsonDocument.Parse(reply);
            var desktop = new Vector2(json.RootElement.GetProperty("x").GetSingle(), json.RootElement.GetProperty("y").GetSingle());

            return (desktop - windowOrigin) * viewportSize / windowSize;
        }
        catch
        {
            return null;
        }
    }

    private static string request(string command)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(socket_path));
            socket.Send(Encoding.UTF8.GetBytes(command));

            var reply = new StringBuilder();
            byte[] buffer = new byte[4096];
            int read;

            while ((read = socket.Receive(buffer)) > 0)
                reply.Append(Encoding.UTF8.GetString(buffer, 0, read));

            return reply.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static string findSocket()
    {
        string signature = System.Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE");
        string runtime = System.Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");

        if (string.IsNullOrEmpty(signature))
            return null;

        foreach (string folder in new[] { $"{runtime}/hypr/{signature}", $"/tmp/hypr/{signature}" })
        {
            if (File.Exists($"{folder}/.socket.sock"))
                return $"{folder}/.socket.sock";
        }

        return null;
    }
}
