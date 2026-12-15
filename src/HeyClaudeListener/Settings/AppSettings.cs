using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HeyClaudeListener.Settings;

public enum WakeEngine { KeywordSpotter, WindowsSpeech, TrainedModel }
public enum Sensitivity { Low, Medium, High }
public enum LauncherMode { Auto, DesktopApp, Browser, ClickPoint, FocusOnly }

/// <summary>Threshold/boost pair for the sherpa-onnx keyword spotter (the "#" and ":" values in a keyword line).</summary>
public sealed class KwsTuning
{
    public double Threshold { get; set; }
    public double Boost { get; set; }
}

/// <summary>Where the user taught the voice button, relative to the Claude window's client area (0..1).</summary>
public sealed class ClickPoint
{
    public string ProcessName { get; set; } = "claude";
    public double RelX { get; set; }
    public double RelY { get; set; }
}

public sealed class NetworkTriggerSettings
{
    public bool Enabled { get; set; }
    public int Port { get; set; } = 47811;
    public string Token { get; set; } = "";
}

/// <summary>Everything in %LOCALAPPDATA%\HeyClaudeListener\settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>One or more wake phrases; any of them wakes the app.</summary>
    public List<string> WakePhrases { get; set; } = ["Activate Tron"];

    public WakeEngine Engine { get; set; } = WakeEngine.KeywordSpotter;
    public string? TrainedModelFile { get; set; }
    public Sensitivity Sensitivity { get; set; } = Sensitivity.Medium;

    /// <summary>Per-level keyword spotter values. Editable in the file for tuning.</summary>
    public Dictionary<Sensitivity, KwsTuning> KwsSensitivity { get; set; } = new()
    {
        [Sensitivity.Low] = new() { Threshold = 0.35, Boost = 1.0 },
        [Sensitivity.Medium] = new() { Threshold = 0.25, Boost = 1.5 },
        [Sensitivity.High] = new() { Threshold = 0.15, Boost = 2.0 },
    };

    /// <summary>Per-level minimum confidence for Windows speech.</summary>
    public Dictionary<Sensitivity, double> SpeechConfidence { get; set; } = new()
    {
        [Sensitivity.Low] = 0.85,
        [Sensitivity.Medium] = 0.70,
        [Sensitivity.High] = 0.55,
    };

    /// <summary>Per-level score threshold for a trained openWakeWord model.</summary>
    public Dictionary<Sensitivity, double> TrainedModelThreshold { get; set; } = new()
    {
        [Sensitivity.Low] = 0.7,
        [Sensitivity.Medium] = 0.5,
        [Sensitivity.High] = 0.35,
    };

    /// <summary>MMDevice id of the microphone; null follows the Windows default communications device.</summary>
    public string? MicrophoneId { get; set; }

    public LauncherMode Launcher { get; set; } = LauncherMode.Auto;
    public ClickPoint? ClickPoint { get; set; }
    public string BrowserUrl { get; set; } = "https://claude.ai/messages";

    /// <summary>Global hotkey that toggles pause, e.g. "Ctrl+Alt+H". Empty to disable.</summary>
    public string PauseHotkey { get; set; } = "Ctrl+Alt+H";

    /// <summary>If the end of a chat can't be detected, listening resumes after this many minutes.</summary>
    public int IdleTimeoutMinutes { get; set; } = 10;

    public double CooldownSeconds { get; set; } = 2.0;
    public bool Chime { get; set; } = true;

    public NetworkTriggerSettings NetworkTrigger { get; set; } = new();

    /// <summary>Off by default. Saves the last 3 s of audio around a trigger for tuning.</summary>
    public bool DebugSaveAudio { get; set; }

    /// <summary>Clamp values a hand edit could have broken and fill in anything missing.</summary>
    public void Normalize()
    {
        WakePhrases = (WakePhrases ?? []).Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (WakePhrases.Count == 0) WakePhrases.Add("Activate Tron");

        var defaults = new AppSettings(skipToken: true);
        KwsSensitivity ??= defaults.KwsSensitivity;
        SpeechConfidence ??= defaults.SpeechConfidence;
        TrainedModelThreshold ??= defaults.TrainedModelThreshold;
        foreach (var s in Enum.GetValues<Sensitivity>())
        {
            KwsSensitivity.TryAdd(s, defaults.KwsSensitivity[s]);
            SpeechConfidence.TryAdd(s, defaults.SpeechConfidence[s]);
            TrainedModelThreshold.TryAdd(s, defaults.TrainedModelThreshold[s]);
        }

        IdleTimeoutMinutes = Math.Clamp(IdleTimeoutMinutes, 1, 24 * 60);
        CooldownSeconds = Math.Clamp(CooldownSeconds, 0.5, 60);
        NetworkTrigger ??= new();
        NetworkTrigger.Port = NetworkTrigger.Port is > 0 and < 65536 ? NetworkTrigger.Port : 47811;
        if (string.IsNullOrWhiteSpace(NetworkTrigger.Token)) NetworkTrigger.Token = NewToken();
        if (string.IsNullOrWhiteSpace(BrowserUrl)) BrowserUrl = defaults.BrowserUrl;
        PauseHotkey ??= "";
    }

    public AppSettings() : this(skipToken: false) { }

    private AppSettings(bool skipToken)
    {
        if (!skipToken) NetworkTrigger.Token = NewToken();
    }

    public static string NewToken()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        return RandomNumberGenerator.GetString(chars, 32);
    }
}

/// <summary>Loads and saves <see cref="AppSettings"/> as JSON.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HeyClaudeListener");

    public string Folder { get; }
    public string SettingsPath => Path.Combine(Folder, "settings.json");
    public string LogFolder => Path.Combine(Folder, "logs");
    public string DebugFolder => Path.Combine(Folder, "debug");

    /// <summary>Set when the file existed but couldn't be read; the bad file is left alone.</summary>
    public string? LoadError { get; private set; }

    public SettingsStore(string? folder = null) => Folder = folder ?? DefaultFolder;

    public AppSettings Load()
    {
        Directory.CreateDirectory(Folder);
        LoadError = null;
        if (!File.Exists(SettingsPath))
        {
            var fresh = new AppSettings();
            Save(fresh);
            return fresh;
        }

        try
        {
            string text = File.ReadAllText(SettingsPath);
            var s = JsonSerializer.Deserialize<AppSettings>(text, Json) ?? new AppSettings();
            s.Normalize();
            // Write back if anything was filled in (new fields, a generated token) so values stay stable.
            if (JsonSerializer.Serialize(s, Json) != text) Save(s);
            return s;
        }
        catch (Exception ex)
        {
            // Don't overwrite a hand-edited file with a typo; run on defaults and say so.
            LoadError = ex.Message;
            var s = new AppSettings();
            s.Normalize();
            return s;
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Folder);
        string tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Json));
        File.Move(tmp, SettingsPath, overwrite: true);
    }
}
