using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using HeyClaudeListener.Audio;
using HeyClaudeListener.Settings;
using HeyClaudeListener.Wake;
using Serilog;
using Serilog.Core;
using Xunit.Abstractions;

namespace HeyClaudeListener.Tests;

// Manual tuning tools: run with  dotnet test --filter FullyQualifiedName~EngineSweeps  after removing Skip. Uses Windows TTS voices, no mic.
public class EngineSweeps(ITestOutputHelper output)
{
    [Fact(Skip = "manual")]
    public void Phrases()
    {
        string dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "src", "HeyClaudeListener", "models", "kws"));
        using var synth0 = new SpeechSynthesizer();
        var voices = synth0.GetInstalledVoices().Select(v => v.VoiceInfo.Name).ToList();
        var t = new KwsTuning { Threshold = 0.25, Boost = 1.5 };
        foreach (var phrase in new[] { "Hey Tron", "Hey Claude", "Hello Computer", "Hey Siri", "Okay Tron", "Hey there Tron", "Wake up Tron", "Hello Tron" })
        {
            var row = new List<string>();
            foreach (var voice in voices)
            foreach (var rate in new[] { -2, 0 })
            {
                using var det = new SherpaKwsDetector(dir, _ => t, Logger.None);
                det.Configure([phrase], Sensitivity.Medium);
                int hits = 0;
                det.Detected += _ => hits++;
                new FrameSlicer(1280).Push(Speak(phrase, voice, rate), det.Process);
                row.Add(hits > 0 ? "Y" : ".");
            }
            output.WriteLine($"{phrase,-16} {string.Join(" ", row)}   ({row.Count(r => r == "Y")}/{row.Count})");
        }
        output.WriteLine("columns: " + string.Join(", ", voices.SelectMany(v => new[] { v + " slow", v })));
    }

    [Fact(Skip = "manual")]
    public void WindowsSpeechVoices()
    {
        using var synth0 = new SpeechSynthesizer();
        var voices = synth0.GetInstalledVoices().Select(v => v.VoiceInfo.Name).ToList();
        const string negText = "The weather is nice today. I'm going to the store to buy some bread and coffee. Hey there, how are you? " +
                               "Hey Ron, try on this jacket. The electron moved. Hey Tom, turn on the radio. They tried it again. Hey, turn it on.";
        foreach (var level in new[] { Sensitivity.Low, Sensitivity.Medium, Sensitivity.High })
        {
            var row = new List<string>();
            int falseHits = 0;
            foreach (var voice in voices)
            {
                foreach (var rate in new[] { -2, 0 })
                {
                    using var det = new SystemSpeechDetector(s => new AppSettings().SpeechConfidence[s], Logger.None);
                    det.Configure(["Hey Tron"], level);
                    int hits = 0;
                    det.Detected += _ => Interlocked.Increment(ref hits);
                    new FrameSlicer(1280).Push(Speak("Hey Tron", voice, rate), det.Process);
                    Thread.Sleep(1500);
                    row.Add(hits > 0 ? "Y" : ".");
                }
                using var neg = new SystemSpeechDetector(s => new AppSettings().SpeechConfidence[s], Logger.None);
                neg.Configure(["Hey Tron"], level);
                int fh = 0;
                neg.Detected += _ => Interlocked.Increment(ref fh);
                new FrameSlicer(1280).Push(Speak(negText, voice, 0), neg.Process);
                Thread.Sleep(2500);
                falseHits += fh;
            }
            output.WriteLine($"WinSpeech {level,-6} Hey Tron {string.Join(" ", row)}   ({row.Count(r => r == "Y")}/{row.Count})  false triggers on near-miss text: {falseHits}");
        }
    }

    [Fact(Skip = "manual")]
    public void WindowsSpeechDebug()
    {
        string log = Path.Combine(Path.GetTempPath(), "hcl-sr-debug.log");
        File.Delete(log);
        using (var logger = new Serilog.LoggerConfiguration().MinimumLevel.Verbose().WriteTo.File(log).CreateLogger())
        {
            foreach (var phrase in new[] { "Hey Tron", "Hey Claude" })
            {
                using var det = new SystemSpeechDetector(_ => 0.0, logger);
                det.Configure([phrase], Sensitivity.Medium);
                int hits = 0;
                det.Detected += _ => hits++;
                new FrameSlicer(1280).Push(Speak(phrase, "Microsoft Zira Desktop", 0), det.Process);
                Thread.Sleep(4000);
                output.WriteLine($"{phrase}: hits={hits}");
            }
        }
        output.WriteLine(File.ReadAllText(log));
    }

    [Fact(Skip = "manual")]
    public void Sweep()
    {
        string dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "src", "HeyClaudeListener", "models", "kws"));
        using var synth0 = new SpeechSynthesizer();
        var voices = synth0.GetInstalledVoices().Select(v => v.VoiceInfo.Name).ToList();
        output.WriteLine("Voices: " + string.Join(", ", voices));

        foreach (var voice in voices)
        foreach (var rate in new[] { -2, 0 })
        {
            var audio = Speak("Hey Tron", voice, rate);
            var neg = Speak("The weather is nice today. I'm going to the store to buy some bread and coffee. Hey there, how are you? " +
                            "Hey Ron, try on this jacket. The electron moved. Hey Tom, turn on the radio. They tried it again.", voice, 0);
            foreach (var alt in new[] { 1, 4, 8 })
            foreach (var (th, boost) in new[] { (0.25, 1.5), (0.15, 2.0) })
            {
                var t = new KwsTuning { Threshold = th, Boost = boost };
                using var det = new SherpaKwsDetector(dir, _ => t, Logger.None) { AlternativeSpellings = alt };
                det.Configure(["Hey Tron"], Sensitivity.Medium);
                int hits = 0;
                det.Detected += _ => hits++;
                new FrameSlicer(1280).Push(audio, det.Process);
                int pos = hits;
                hits = 0;
                new FrameSlicer(1280).Push(neg, det.Process);
                output.WriteLine($"{voice,-25} rate {rate,2}  alt {alt}  #{th} :{boost}  hit={pos}  false={hits}");
            }
        }
    }

    private static float[] Speak(string text, string? voice, int rate)
    {
        using var synth = new SpeechSynthesizer();
        if (voice is not null) synth.SelectVoice(voice);
        synth.Rate = rate;
        using var ms = new MemoryStream();
        synth.SetOutputToAudioStream(ms, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        synth.Speak(text);
        synth.SetOutputToNull();
        var b = ms.ToArray();
        var s = new float[b.Length / 2];
        for (int i = 0; i < s.Length; i++) s[i] = BitConverter.ToInt16(b, i * 2) / 32768f;
        var pad = new float[16000];
        return [.. pad, .. s, .. pad, .. pad];
    }
}
