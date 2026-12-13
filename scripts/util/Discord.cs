using DiscordRPC;

public class Discord
{
    private static string appId = "1231699688340590722";
    public static DiscordRpcClient Client { get; private set; }

    static Discord()
    {
        // TODO: Add logging here
        Client = new DiscordRpcClient(appId) { };

        Client.Initialize();

        string version = (string)Godot.ProjectSettings.GetSetting("application/config/version");

        // The "Playing ..." title is the Discord application's name, so Rhythia+ goes in the details and the logo text
        Client.SetPresence(
            new RichPresence()
            {
                Details = $"Rhythia+ {version}",
                Assets = new Assets() { LargeImageKey = "short", LargeImageText = "Rhythia+" },
            }
        );
    }
}
