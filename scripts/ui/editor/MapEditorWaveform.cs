using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

/// <summary>
/// Loudness peaks of the song for drawing a waveform on the editor timeline. Godot can't decode audio to samples
/// offline, so mp3 goes through NLayer and ogg through NVorbis, on a background thread
/// </summary>
public sealed class MapEditorWaveform
{
    /// <summary>
    /// Peaks per second of audio
    /// </summary>
    public const int RESOLUTION = 200;

    /// <summary>
    /// Peak level (0 to 1) for each 1/RESOLUTION of a second, empty until decoding finishes
    /// </summary>
    public float[] Peaks { get; private set; } = [];

    public bool Ready { get; private set; }

    public static MapEditorWaveform Decode(byte[] audio)
    {
        var waveform = new MapEditorWaveform();

        if (audio == null || audio.Length < 4)
            return waveform;

        Task.Run(() =>
        {
            try
            {
                waveform.Peaks = Encoding.ASCII.GetString(audio, 0, 4) == "OggS" ? decodeOgg(audio) : decodeMp3(audio);
                waveform.Ready = true;
            }
            catch (Exception exception)
            {
                Logger.Error($"Editor: couldn't decode the waveform: {exception.Message}");
            }
        });

        return waveform;
    }

    /// <summary>
    /// The loudest peak between two times, for one pixel column of the waveform
    /// </summary>
    public float PeakBetween(double fromMs, double toMs)
    {
        if (!Ready || Peaks.Length == 0)
            return 0;

        int from = Math.Max(0, (int)(fromMs / 1000 * RESOLUTION));
        int to = Math.Min(Peaks.Length - 1, (int)(toMs / 1000 * RESOLUTION));
        float peak = 0;

        for (int i = from; i <= to; i++)
            peak = Math.Max(peak, Peaks[i]);

        return peak;
    }

    private static float[] decodeMp3(byte[] audio)
    {
        using var reader = new NLayer.MpegFile(new MemoryStream(audio));
        return collect(reader.SampleRate, reader.Channels, buffer => reader.ReadSamples(buffer, 0, buffer.Length));
    }

    private static float[] decodeOgg(byte[] audio)
    {
        using var reader = new NVorbis.VorbisReader(new MemoryStream(audio), false);
        return collect(reader.SampleRate, reader.Channels, buffer => reader.ReadSamples(buffer, 0, buffer.Length));
    }

    // Interleaved samples in, one peak per bucket out
    private static float[] collect(int sampleRate, int channels, Func<float[], int> read)
    {
        int bucketSize = Math.Max(1, sampleRate / RESOLUTION * channels);
        var peaks = new System.Collections.Generic.List<float>();
        float[] buffer = new float[bucketSize * 64];
        float peak = 0;
        int inBucket = 0;
        int count;

        while ((count = read(buffer)) > 0)
        {
            for (int i = 0; i < count; i++)
            {
                peak = Math.Max(peak, Math.Abs(buffer[i]));

                if (++inBucket >= bucketSize)
                {
                    peaks.Add(Math.Min(1, peak));
                    peak = 0;
                    inBucket = 0;
                }
            }
        }

        if (inBucket > 0)
            peaks.Add(Math.Min(1, peak));

        return [.. peaks];
    }
}
