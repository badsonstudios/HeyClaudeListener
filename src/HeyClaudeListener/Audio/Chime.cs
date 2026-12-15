using System.Media;

namespace HeyClaudeListener.Audio;

/// <summary>A short two-note chime, synthesised in memory (no asset file).</summary>
internal static class Chime
{
    private static readonly Lazy<byte[]> Wav = new(Build);

    public static void Play()
    {
        try
        {
            var player = new SoundPlayer(new MemoryStream(Wav.Value));
            player.Play(); // async, returns immediately
        }
        catch { /* no output device: not worth failing a wake over */ }
    }

    private static byte[] Build()
    {
        const int rate = 22050;
        var samples = new List<float>();
        void Tone(double hz, double seconds, double volume)
        {
            int n = (int)(rate * seconds);
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / rate;
                double env = Math.Min(1, i / (rate * 0.005)) * Math.Exp(-4 * t / seconds); // quick attack, decay
                samples.Add((float)(volume * env * Math.Sin(2 * Math.PI * hz * t)));
            }
        }
        Tone(880, 0.09, 0.35);   // A5
        Tone(1318.5, 0.16, 0.35); // E6
        return WavFile.Encode(samples.ToArray(), rate);
    }
}

/// <summary>Minimal 16-bit mono PCM WAV encoder.</summary>
internal static class WavFile
{
    public static byte[] Encode(float[] samples, int sampleRate)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataBytes = samples.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + dataBytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(sampleRate); w.Write(sampleRate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(dataBytes);
        foreach (var s in samples) w.Write((short)Math.Clamp(s * 32767f, short.MinValue, short.MaxValue));
        w.Flush();
        return ms.ToArray();
    }
}
