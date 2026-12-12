using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using OggVorbisEncoder;

/// <summary>
/// Turns any song into Ogg Vorbis, the one format every part of the game can play. Uses ffmpeg when it's around (on
/// PATH or next to the game) since it reads everything (flac, wav, m4a, opus...) at the best quality, otherwise a
/// built-in encoder that handles mp3, ogg and wav
/// </summary>
public static class AudioConverter
{
    public enum Format
    {
        Unknown,
        OggVorbis,
        OggOther,
        Mp3,
        Wav,
        Flac,
        Mp4,
    }

    public static Format Detect(byte[] audio)
    {
        if (audio == null || audio.Length < 12)
            return Format.Unknown;

        string head = System.Text.Encoding.ASCII.GetString(audio, 0, 4);

        if (head == "OggS")
        {
            // The first page holds the codec header: Vorbis is "\x01vorbis", Opus is "OpusHead"
            string firstPage = System.Text.Encoding.ASCII.GetString(audio, 0, Math.Min(audio.Length, 128));
            return firstPage.Contains("vorbis", StringComparison.Ordinal) ? Format.OggVorbis : Format.OggOther;
        }

        if (head == "fLaC")
            return Format.Flac;

        if (head == "RIFF" && System.Text.Encoding.ASCII.GetString(audio, 8, 4) == "WAVE")
            return Format.Wav;

        if (System.Text.Encoding.ASCII.GetString(audio, 4, 4) == "ftyp")
            return Format.Mp4;

        if (head.StartsWith("ID3", StringComparison.Ordinal) || (audio[0] == 0xFF && (audio[1] & 0xE0) == 0xE0))
            return Format.Mp3;

        return Format.Unknown;
    }

    /// <summary>
    /// Whether Godot can play this as it is (Ogg Vorbis or mp3)
    /// </summary>
    public static bool IsPlayable(byte[] audio) => Detect(audio) is Format.OggVorbis or Format.Mp3;

    /// <summary>
    /// The song as Ogg Vorbis, or null (with the reason) if it couldn't be converted. Slow for long songs, so call it
    /// off the main thread
    /// </summary>
    public static byte[] ToOgg(byte[] audio, out string error)
    {
        error = null;

        if (Detect(audio) == Format.OggVorbis)
            return audio;

        if (findFfmpeg() is string ffmpeg && withFfmpeg(ffmpeg, audio) is byte[] converted)
            return converted;

        try
        {
            var pcm = decode(audio);

            if (pcm == null)
            {
                error = "This format needs ffmpeg to convert. Install it, or put ffmpeg next to the game";
                return null;
            }

            return encode(pcm.Value.samples, pcm.Value.channels, pcm.Value.rate);
        }
        catch (Exception exception)
        {
            error = $"Couldn't convert the song: {exception.Message}";
            Logger.Error(error);
            return null;
        }
    }

    // ffmpeg

    private static string findFfmpeg()
    {
        string name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        string beside = Path.Combine(Path.GetDirectoryName(Godot.OS.GetExecutablePath()) ?? "", name);

        if (File.Exists(beside))
            return beside;

        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string candidate = Path.Combine(folder, name);

            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static byte[] withFfmpeg(string ffmpeg, byte[] audio)
    {
        string input = Path.Combine(Path.GetTempPath(), $"rhythiaplus-convert-{Guid.NewGuid():N}");
        string output = input + ".ogg";

        try
        {
            File.WriteAllBytes(input, audio);

            var start = new ProcessStartInfo(ffmpeg)
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            foreach (
                string argument in new[] { "-v", "error", "-y", "-i", input, "-vn", "-map_metadata", "-1", "-c:a", "libvorbis", "-q:a", "6", output }
            )
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start);
            string errors = process.StandardError.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode != 0 || !File.Exists(output))
            {
                Logger.Error($"ffmpeg couldn't convert the song: {errors.Trim()}");
                return null;
            }

            return File.ReadAllBytes(output);
        }
        catch (Exception exception)
        {
            Logger.Error($"Couldn't run ffmpeg: {exception.Message}");
            return null;
        }
        finally
        {
            File.Delete(input);
            File.Delete(output);
        }
    }

    // Built-in fallback: decode to float samples, then encode Vorbis

    private static (float[][] samples, int channels, int rate)? decode(byte[] audio)
    {
        switch (Detect(audio))
        {
            case Format.Mp3:
            {
                using var reader = new NLayer.MpegFile(new MemoryStream(audio));
                return (split(read(buffer => reader.ReadSamples(buffer, 0, buffer.Length)), reader.Channels), reader.Channels, reader.SampleRate);
            }

            case Format.OggOther:
                return null;

            case Format.Wav:
                return decodeWav(audio);

            default:
                return null;
        }
    }

    private static float[] read(Func<float[], int> readInto)
    {
        var all = new List<float>();
        float[] buffer = new float[65536];
        int count;

        while ((count = readInto(buffer)) > 0)
            all.AddRange(new ArraySegment<float>(buffer, 0, count));

        return [.. all];
    }

    // Interleaved to one array per channel
    private static float[][] split(float[] interleaved, int channels)
    {
        int frames = interleaved.Length / channels;
        float[][] split = new float[channels][];

        for (int channel = 0; channel < channels; channel++)
        {
            split[channel] = new float[frames];

            for (int frame = 0; frame < frames; frame++)
                split[channel][frame] = interleaved[frame * channels + channel];
        }

        return split;
    }

    private static (float[][] samples, int channels, int rate)? decodeWav(byte[] audio)
    {
        int position = 12;
        int channels = 0;
        int rate = 0;
        int bits = 0;
        int format = 0;

        while (position + 8 <= audio.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(audio, position, 4);
            int size = BitConverter.ToInt32(audio, position + 4);
            int body = position + 8;

            if (id == "fmt ")
            {
                format = BitConverter.ToInt16(audio, body);
                channels = BitConverter.ToInt16(audio, body + 2);
                rate = BitConverter.ToInt32(audio, body + 4);
                bits = BitConverter.ToInt16(audio, body + 14);

                // WAVE_FORMAT_EXTENSIBLE keeps the real format in its sub-format
                if (format == 0xFFFE && size >= 26)
                    format = BitConverter.ToInt16(audio, body + 24);
            }
            else if (id == "data" && channels > 0)
            {
                int length = Math.Min(size, audio.Length - body);
                int bytesPerSample = bits / 8;
                int frames = length / (bytesPerSample * channels);
                float[][] samples = new float[channels][];

                for (int channel = 0; channel < channels; channel++)
                    samples[channel] = new float[frames];

                for (int frame = 0; frame < frames; frame++)
                {
                    for (int channel = 0; channel < channels; channel++)
                    {
                        int at = body + (frame * channels + channel) * bytesPerSample;
                        samples[channel][frame] = (format, bits) switch
                        {
                            (3, 32) => BitConverter.ToSingle(audio, at),
                            (_, 16) => BitConverter.ToInt16(audio, at) / 32768f,
                            (_, 24) => ((audio[at] | (audio[at + 1] << 8) | (audio[at + 2] << 16)) << 8 >> 8) / 8388608f,
                            (_, 32) => BitConverter.ToInt32(audio, at) / 2147483648f,
                            (_, 8) => (audio[at] - 128) / 128f,
                            _ => 0,
                        };
                    }
                }

                return (samples, channels, rate);
            }

            position = body + size + (size & 1);
        }

        return null;
    }

    private static byte[] encode(float[][] samples, int channels, int rate)
    {
        using var output = new MemoryStream();

        var info = VorbisInfo.InitVariableBitRate(channels, rate, 0.6f);
        var ogg = new OggStream(new Random().Next());

        ogg.PacketIn(HeaderPacketBuilder.BuildInfoPacket(info));
        ogg.PacketIn(HeaderPacketBuilder.BuildCommentsPacket(new Comments()));
        ogg.PacketIn(HeaderPacketBuilder.BuildBooksPacket(info));
        flush(ogg, output, true);

        var state = ProcessingState.Create(info);
        const int chunk = 4096;
        int frames = samples[0].Length;

        for (int start = 0; start < frames; start += chunk)
        {
            int length = Math.Min(chunk, frames - start);
            float[][] block = new float[channels][];

            for (int channel = 0; channel < channels; channel++)
            {
                block[channel] = new float[length];
                Array.Copy(samples[channel], start, block[channel], 0, length);
            }

            state.WriteData(block, length);
            drain(state, ogg, output);
        }

        state.WriteEndOfStream();
        drain(state, ogg, output);
        flush(ogg, output, true);

        return output.ToArray();
    }

    private static void drain(ProcessingState state, OggStream ogg, Stream output)
    {
        while (!ogg.Finished && state.PacketOut(out OggPacket packet))
        {
            ogg.PacketIn(packet);
            flush(ogg, output, false);
        }
    }

    private static void flush(OggStream ogg, Stream output, bool force)
    {
        while (ogg.PageOut(out OggPage page, force))
        {
            output.Write(page.Header, 0, page.Header.Length);
            output.Write(page.Body, 0, page.Body.Length);
        }
    }
}
