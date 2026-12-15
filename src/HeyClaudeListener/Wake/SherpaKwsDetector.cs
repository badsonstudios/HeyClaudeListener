using HeyClaudeListener.Settings;
using Serilog;
using SherpaOnnx;

namespace HeyClaudeListener.Wake;

/// <summary>
/// Open-vocabulary keyword spotting with sherpa-onnx: any typed phrase, no training.
/// Phrases are tokenized with the model's bpe.model and applied by creating a fresh stream.
/// </summary>
public sealed class SherpaKwsDetector : IWakeWordDetector
{
    public const string ModelFolderName = "kws";

    private readonly object _gate = new();
    private readonly KeywordSpotter _spotter;
    private readonly PhraseTokenizer _tokenizer;
    private readonly Func<Sensitivity, KwsTuning> _tuning;
    private readonly ILogger _log;
    private OnlineStream? _stream;
    private Dictionary<string, string> _displayToPhrase = new();
    private Sensitivity _sensitivity;

    public string Name => "Keyword spotter";

    /// <summary>How many piece-spellings of each phrase to listen for (1 = canonical only).</summary>
    public int AlternativeSpellings { get; set; } = 4;
    public event Action<WakeDetection>? Detected;

    /// <summary>True when every file the engine needs is present in <paramref name="dir"/>.</summary>
    public static bool ModelPresent(string dir) =>
        File.Exists(Path.Combine(dir, "tokens.txt")) && File.Exists(Path.Combine(dir, "bpe.model"))
        && Find(dir, "encoder") is not null && Find(dir, "decoder") is not null && Find(dir, "joiner") is not null;

    public SherpaKwsDetector(string modelDir, Func<Sensitivity, KwsTuning> tuning, ILogger log)
    {
        _tuning = tuning;
        _log = log;
        _tokenizer = new PhraseTokenizer(Path.Combine(modelDir, "bpe.model"), Path.Combine(modelDir, "tokens.txt"));

        var config = new KeywordSpotterConfig();
        config.FeatConfig.SampleRate = 16000;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Transducer.Encoder = Find(modelDir, "encoder")!;
        config.ModelConfig.Transducer.Decoder = Find(modelDir, "decoder")!;
        config.ModelConfig.Transducer.Joiner = Find(modelDir, "joiner")!;
        config.ModelConfig.Tokens = Path.Combine(modelDir, "tokens.txt");
        config.ModelConfig.NumThreads = 1;
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.Debug = 0;
        config.MaxActivePaths = 4;
        config.NumTrailingBlanks = 1;
        config.KeywordsScore = 1.5f;
        config.KeywordsThreshold = 0.25f;
        // The spotter needs some keywords at creation; real ones are applied per stream in Configure.
        // Pass them as a UTF-8 file: KeywordsBuf is marshalled as ANSI, which turns "▁" into "?" and makes
        // the native side abort the whole process.
        string seedFile = Path.Combine(Path.GetTempPath(), $"hcl-kws-seed-{Environment.ProcessId}-{Guid.NewGuid():N}.txt");
        File.WriteAllText(seedFile, _tokenizer.KeywordLine("activate tron", 1.5, 0.25) + "\n", new System.Text.UTF8Encoding(false));
        config.KeywordsFile = seedFile;
        try
        {
            _spotter = new KeywordSpotter(config);
        }
        finally
        {
            try { File.Delete(seedFile); } catch { }
        }
        _log.Information("Keyword spotter loaded from {Dir} ({Encoder})", modelDir, Path.GetFileName(config.ModelConfig.Transducer.Encoder));
    }

    public void Configure(IReadOnlyList<string> phrases, Sensitivity sensitivity)
    {
        var t = _tuning(sensitivity);
        var lines = new List<string>();
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in phrases)
        {
            lines.AddRange(_tokenizer.KeywordLines(p, t.Boost, t.Threshold, AlternativeSpellings)); // throws ArgumentException for bad phrases
            map[PhraseTokenizer.Normalize(p).Replace(' ', '_')] = p;
        }

        lock (_gate)
        {
            _stream?.Dispose();
            _stream = _spotter.CreateStream(string.Join('/', lines));
            _displayToPhrase = map;
            _sensitivity = sensitivity;
        }
        _log.Information("Keyword spotter listening for {Lines}", lines);
    }

    public void Process(float[] frame)
    {
        WakeDetection? hit = null;
        lock (_gate)
        {
            if (_stream is null) return;
            _stream.AcceptWaveform(AudioRate, frame);
            while (_spotter.IsReady(_stream))
            {
                _spotter.Decode(_stream);
                var r = _spotter.GetResult(_stream);
                if (!string.IsNullOrEmpty(r.Keyword))
                {
                    _spotter.Reset(_stream);
                    string phrase = _displayToPhrase.GetValueOrDefault(r.Keyword, r.Keyword.Replace('_', ' '));
                    // sherpa-onnx doesn't report a score; log the threshold that was passed.
                    hit = new WakeDetection(phrase, _tuning(_sensitivity).Threshold, Name);
                    break;
                }
            }
        }
        if (hit is not null) Detected?.Invoke(hit);
    }

    private const int AudioRate = 16000;

    /// <summary>Prefer the int8 files (smaller, faster), else fp32.</summary>
    private static string? Find(string dir, string part)
    {
        if (!Directory.Exists(dir)) return null;
        var files = Directory.GetFiles(dir, $"{part}*.onnx");
        return files.FirstOrDefault(f => f.Contains(".int8.", StringComparison.OrdinalIgnoreCase)) ?? files.FirstOrDefault();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _stream?.Dispose();
            _stream = null;
        }
        _spotter.Dispose();
    }
}
