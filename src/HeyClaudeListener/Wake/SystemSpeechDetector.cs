using System.Globalization;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using HeyClaudeListener.Settings;
using Serilog;

namespace HeyClaudeListener.Wake;

/// <summary>
/// Windows' built-in speech recogniser with a grammar made of the typed phrase(s). Needs nothing downloaded.
/// A wildcard "garbage" rule soaks up other speech so it isn't forced onto the wake phrase.
/// </summary>
public sealed class SystemSpeechDetector : IWakeWordDetector
{
    private const string WakeGrammar = "wake";
    private readonly SpeechRecognitionEngine _engine;
    private readonly PcmPipeStream _pipe = new();
    private readonly Func<Sensitivity, double> _confidence;
    private readonly ILogger _log;
    private double _minConfidence = 0.7;
    private bool _started;

    public string Name => "Windows speech";
    public event Action<WakeDetection>? Detected;

    public SystemSpeechDetector(Func<Sensitivity, double> confidence, ILogger log)
    {
        _confidence = confidence;
        _log = log;
        var info = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.Name == "en-US")
                   ?? SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en")
                   ?? throw new InvalidOperationException("No English Windows speech recogniser is installed.");
        _engine = new SpeechRecognitionEngine(info);
        _engine.SetInputToAudioStream(_pipe, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        _engine.SpeechRecognized += OnRecognized;
        _engine.SpeechRecognitionRejected += (_, e) =>
            _log.Verbose("Windows speech rejected: {Text} {Conf:F2}", e.Result?.Text, e.Result?.Confidence);
        _engine.SpeechHypothesized += (_, e) =>
            _log.Verbose("Windows speech hypothesis: {Text} {Conf:F2} ({Grammar})", e.Result.Text, e.Result.Confidence, e.Result.Grammar?.Name);
        _engine.AudioStateChanged += (_, e) => _log.Verbose("Windows speech audio state: {State}", e.AudioState);
        _engine.RecognizeCompleted += (_, e) => _log.Verbose("Windows speech recognize completed: {Error} cancelled={Cancelled} eos={Eos}", e.Error?.Message, e.Cancelled, e.InputStreamEnded);
        _log.Information("Windows speech recogniser: {Name} ({Culture})", info.Name, info.Culture.Name);
    }

    public void Configure(IReadOnlyList<string> phrases, Sensitivity sensitivity)
    {
        var clean = phrases.Select(PhraseTokenizer.Normalize).Where(p => p.Length > 0).Select(p => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(p.ToLowerInvariant())).ToArray();
        if (clean.Length == 0) throw new ArgumentException("No usable phrase.");

        var wake = new Grammar(new GrammarBuilder(new Choices(clean))) { Name = WakeGrammar, Weight = 1.0f };
        var garbageBuilder = new GrammarBuilder();
        garbageBuilder.AppendWildcard();
        var garbage = new Grammar(garbageBuilder) { Name = "garbage", Weight = 0.5f };

        _engine.RequestRecognizerUpdate();
        _engine.UnloadAllGrammars();
        _engine.LoadGrammar(wake);
        _engine.LoadGrammar(garbage);
        _minConfidence = _confidence(sensitivity);
        if (!_started)
        {
            _engine.RecognizeAsync(RecognizeMode.Multiple);
            _started = true;
        }
        _log.Information("Windows speech listening for {Phrases} (min confidence {Conf})", clean, _minConfidence);
    }

    public void Process(float[] frame) => _pipe.Write(frame);

    private void OnRecognized(object? sender, SpeechRecognizedEventArgs e)
    {
        _log.Verbose("Windows speech recognized: {Text} {Conf:F2} ({Grammar})", e.Result.Text, e.Result.Confidence, e.Result.Grammar?.Name);
        if (e.Result.Grammar?.Name != WakeGrammar) return;
        _log.Debug("Windows speech heard {Text} at {Conf:F2}", e.Result.Text, e.Result.Confidence);
        if (e.Result.Confidence < _minConfidence) return;
        Detected?.Invoke(new WakeDetection(e.Result.Text, e.Result.Confidence, Name));
    }

    public void Dispose()
    {
        _pipe.Complete();
        try { _engine.RecognizeAsyncCancel(); } catch { }
        _engine.Dispose();
        _pipe.Dispose();
    }

    /// <summary>A blocking read stream the recogniser pulls 16-bit PCM from; frames are pushed in as floats.</summary>
    private sealed class PcmPipeStream : Stream
    {
        private readonly object _gate = new();
        private readonly Queue<byte[]> _chunks = new();
        private byte[]? _current;
        private int _offset;
        private long _queuedBytes;
        private long _position;
        private bool _completed;

        public void Write(float[] frame)
        {
            var bytes = new byte[frame.Length * 2];
            for (int i = 0; i < frame.Length; i++)
            {
                short s = (short)Math.Clamp(frame[i] * 32767f, short.MinValue, short.MaxValue);
                bytes[2 * i] = (byte)s;
                bytes[2 * i + 1] = (byte)(s >> 8);
            }
            lock (_gate)
            {
                // Don't let a stalled recogniser hoard audio: keep at most ~5 s queued.
                while (_queuedBytes > 16000 * 2 * 5 && _chunks.Count > 0) _queuedBytes -= _chunks.Dequeue().Length;
                _chunks.Enqueue(bytes);
                _queuedBytes += bytes.Length;
                Monitor.PulseAll(_gate);
            }
        }

        public void Complete()
        {
            lock (_gate) { _completed = true; Monitor.PulseAll(_gate); }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            // SAPI treats a short read as end-of-stream, so block until the whole request is filled.
            lock (_gate)
            {
                int done = 0;
                while (done < count)
                {
                    if (_current is null || _offset >= _current.Length)
                    {
                        if (_chunks.Count > 0)
                        {
                            _current = _chunks.Dequeue();
                            _queuedBytes -= _current.Length;
                            _offset = 0;
                        }
                        else if (_completed) break;
                        else { Monitor.Wait(_gate); continue; }
                    }
                    int n = Math.Min(count - done, _current.Length - _offset);
                    Buffer.BlockCopy(_current, _offset, buffer, offset + done, n);
                    _offset += n;
                    done += n;
                }
                _position += done;
                return done;
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => -1; // System.Speech reads this at setup; -1 = endless live stream
        // SAPI seeks/sets position to ask "where are we"; a live stream can only answer, not move.
        public override long Position { get => _position; set { } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => _position;
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
