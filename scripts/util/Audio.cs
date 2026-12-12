using System.Text;
using Godot;

namespace Util;

public class Audio
{
    /// <summary>
    /// Silence, for maps without audio. Loaded as the imported resource: exported builds don't contain the raw mp3,
    /// so opening it as a file only works in the editor
    /// </summary>
    private static AudioStream quiet()
    {
        var stream = ResourceLoader.Load<AudioStream>("res://sounds/quiet.mp3");

        if (stream == null)
            Logger.Error("Could not load res://sounds/quiet.mp3");

        return stream;
    }

    public static AudioStream LoadStream(byte[] buffer)
    {
        AudioStream stream;

        if (buffer == null || buffer.Length < 4)
            return quiet();

        // Anything Godot can't decode (flac, wav, m4a stored as a map's song) would make a broken stream, so play
        // silence instead. The editor and importer convert those to ogg
        if (!AudioConverter.IsPlayable(buffer))
        {
            Logger.Error($"Audio in an unsupported format ({AudioConverter.Detect(buffer)}), playing silence");
            return quiet();
        }

        if (Encoding.UTF8.GetString(buffer[0..4]) == "OggS")
        {
            stream = AudioStreamOggVorbis.LoadFromBuffer(buffer);
        }
        else
        {
            stream = new AudioStreamMP3() { Data = buffer };
        }

        return stream;
    }

    public static AudioStream LoadFromFile(string path)
    {
        AudioStream stream;

        if (!System.IO.File.Exists(path))
            return quiet();

        string ext = System.IO.Path.GetExtension(path);

        stream = ext.ToLower() switch
        {
            ".mp3" => AudioStreamMP3.LoadFromFile(path),
            ".ogg" => AudioStreamOggVorbis.LoadFromFile(path),
            _ => quiet(),
        };

        return stream;
    }
}
