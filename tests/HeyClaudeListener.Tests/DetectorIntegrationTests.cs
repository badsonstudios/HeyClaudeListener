using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using HeyClaudeListener.Audio;
using HeyClaudeListener.Settings;
using HeyClaudeListener.Wake;
using Serilog.Core;

namespace HeyClaudeListener.Tests;

/// <summary>
/// End-to-end check of each engine with synthesised speech (Windows text-to-speech), no mic needed.
/// Real-mic tuning is milestone 6; this just proves the pipeline hears a typed phrase.
/// </summary>
public class DetectorIntegrationTests
{
    private static readonly string KwsDir = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "src", "HeyClaudeListener", "models", "kws"));

    private static readonly AppSettings Defaults = new();

    /// <summary>TTS → 16 kHz mono float, padded with a second of silence each side.</summary>
    private static float[] Speak(string text)
    {
        using var synth = new SpeechSynthesizer();
        using var ms = new MemoryStream();
        synth.Rate = -1;
        synth.SetOutputToAudioStream(ms, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        synth.Speak(text);
        synth.SetOutputToNull();
        var bytes = ms.ToArray();
        var pad = new float[16000];
        var speech = new float[bytes.Length / 2];
        for (int i = 0; i < speech.Length; i++) speech[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        return [.. pad, .. speech, .. pad, .. pad];
    }

    private static List<WakeDetection> Run(IWakeWordDetector det, float[] audio, int waitMs = 0)
    {
        var hits = new List<WakeDetection>();
        det.Detected += d => { lock (hits) hits.Add(d); };
        var slicer = new FrameSlicer(AudioCapture.FrameSamples);
        slicer.Push(audio, det.Process);
        if (waitMs > 0) Thread.Sleep(waitMs);
        lock (hits) return hits.ToList();
    }

    private static SherpaKwsDetector? Kws(params string[] phrases)
    {
        if (!SherpaKwsDetector.ModelPresent(KwsDir)) return null;
        var d = new SherpaKwsDetector(KwsDir, s => Defaults.KwsSensitivity[s], Logger.None);
        d.Configure(phrases, Sensitivity.Medium);
        return d;
    }

    // "Hey Tron" is only heard by the keyword spotter for 3 of 10 TTS voices (see docs/TUNING-NOTES.md),
    // so the pipeline check uses a phrase it hears reliably.
    [Fact]
    public void Kws_hears_a_typed_phrase()
    {
        using var det = Kws("Hello Computer");
        if (det is null) return;
        var hits = Run(det, Speak("Hello Computer"));
        Assert.Single(hits);
        Assert.Equal("Hello Computer", hits[0].Phrase);
    }

    [Fact]
    public void Kws_ignores_other_speech()
    {
        using var det = Kws("Hey Tron");
        if (det is null) return;
        var hits = Run(det, Speak("The weather is nice today. I'm going to the store to buy some bread and coffee. Hey there, how are you?"));
        Assert.Empty(hits);
    }

    [Fact]
    public void Kws_changes_phrase_without_restart()
    {
        using var det = Kws("Hello Computer");
        if (det is null) return;
        det.Configure(["Hey Claude"], Sensitivity.Medium);
        Assert.Empty(Run(det, Speak("Hello Computer")));
        Assert.Single(Run(det, Speak("Hey Claude")));
    }

    [Fact]
    public void Windows_speech_hears_hey_tron()
    {
        using var det = new SystemSpeechDetector(s => Defaults.SpeechConfidence[s], Logger.None);
        det.Configure(["Hey Tron"], Sensitivity.Medium);
        var hits = Run(det, Speak("Hey Tron"), waitMs: 3000);
        Assert.NotEmpty(hits);
    }
}
