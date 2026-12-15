using HeyClaudeListener.Settings;

namespace HeyClaudeListener.Wake;

public sealed record WakeDetection(string Phrase, double Score, string Engine);

/// <summary>A wake-word engine. Fed 80 ms frames of 16 kHz mono float audio from one thread.</summary>
public interface IWakeWordDetector : IDisposable
{
    string Name { get; }

    /// <summary>Raised on the audio thread when a phrase is heard. The detector resets itself first.</summary>
    event Action<WakeDetection>? Detected;

    /// <summary>Apply new phrases/sensitivity right away (no restart). Throws <see cref="ArgumentException"/> for a phrase it can't use.</summary>
    void Configure(IReadOnlyList<string> phrases, Sensitivity sensitivity);

    void Process(float[] frame);
}

/// <summary>Checks a typed wake phrase. Errors block saving; warnings are shown but allowed.</summary>
public static class PhraseValidator
{
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "hey", "hi", "hello", "okay", "ok", "yes", "no", "yeah", "so", "the", "a", "and", "oh", "um", "uh", "right", "well", "you", "i",
    };

    public static (List<string> Errors, List<string> Warnings) Check(IEnumerable<string> phrases)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var list = phrases.Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (list.Count == 0) errors.Add("Type at least one wake phrase.");

        foreach (var p in list)
        {
            var words = PhraseTokenizer.Normalize(p).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2) errors.Add($"\"{p}\": use 2 to 5 words; one word false-triggers a lot.");
            else if (words.Length > 5) errors.Add($"\"{p}\": use 2 to 5 words; long phrases get missed.");
            else if (words.All(CommonWords.Contains))
                warnings.Add($"\"{p}\": only everyday words, so it will false-trigger in normal talk.");
            else if (words.Sum(w => w.Length) < 7)
                warnings.Add($"\"{p}\": quite short; a longer or more unusual phrase triggers less by accident.");
        }
        return (errors, warnings);
    }
}
