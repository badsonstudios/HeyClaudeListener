using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Serilog;

namespace HeyClaudeListener.Audio;

public sealed record MicInfo(string Id, string Name);

/// <summary>
/// Captures the microphone with WASAPI in shared mode (never exclusive, so Duet can use it too),
/// converts to 16 kHz mono float, and hands out 80 ms frames on a worker thread.
/// Audio stays in memory; nothing is written to disk here.
/// </summary>
public sealed class AudioCapture : IDisposable
{
    public const int SampleRate = 16000;
    public const int FrameSamples = SampleRate * 80 / 1000; // 1280

    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Channel<float[]> _frames = Channel.CreateBounded<float[]>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly FrameSlicer _slicer = new(FrameSamples);
    private readonly SampleRing _ring = new(SampleRate * 3);
    private readonly System.Threading.Timer _watchdog;
    private readonly Task _worker;
    private readonly CancellationTokenSource _cts = new();

    private string? _wantedId;
    private string? _activeId;
    #pragma warning disable CS0618
    private WasapiCapture? _capture;
#pragma warning restore CS0618
    private BufferedWaveProvider? _buffer;
    private ISampleProvider? _pipeline;
    private float[] _readBuf = new float[SampleRate];
    private DateTime _lastLevelLog = DateTime.MinValue;
    private double _peakDb = -100;
    private bool _failed;
    private bool _running;

    /// <summary>Called on the worker thread with each 80 ms, 16 kHz mono frame.</summary>
    public event Action<float[]>? FrameReady;

    /// <summary>true when capture is running, false when the mic is gone or failed.</summary>
    public event Action<bool>? AvailabilityChanged;

    public string? ActiveDeviceName { get; private set; }

    /// <summary>When true, keep the last 3 s in memory so <see cref="SnapshotLastSeconds"/> can return it.</summary>
    public bool KeepRing { get; set; }

    public AudioCapture(ILogger log)
    {
        _log = log;
        _worker = Task.Run(WorkerAsync);
        _watchdog = new System.Threading.Timer(_ => Watchdog(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public static IReadOnlyList<MicInfo> ListMicrophones()
    {
        using var en = new MMDeviceEnumerator();
        return en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                 .Select(d => { using (d) return new MicInfo(d.ID, d.FriendlyName); })
                 .ToList();
    }

    /// <summary>Start (or switch to) a device. null = Windows default communications mic, followed when it changes.</summary>
    public void Start(string? deviceId)
    {
        lock (_gate)
        {
            _wantedId = deviceId;
            _running = true;
            Restart();
        }
        _watchdog.Change(5000, 5000);
    }

    public void Stop()
    {
        _watchdog.Change(Timeout.Infinite, Timeout.Infinite);
        lock (_gate)
        {
            _running = false;
            Teardown();
        }
    }

    public float[] SnapshotLastSeconds()
    {
        lock (_ring) return _ring.Snapshot();
    }

    // Caller holds _gate.
    private void Restart()
    {
        Teardown();
        MMDevice? device = null;
        try
        {
            using var en = new MMDeviceEnumerator();
            device = _wantedId is null
                ? en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                : en.GetDevice(_wantedId);
            if (device.State != DeviceState.Active) throw new InvalidOperationException($"device state {device.State}");

            // NAudio 3 marks WasapiCapture obsolete in favour of WasapiRecorder; it still works and is well known.
#pragma warning disable CS0618
            var cap = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 100)
            {
                ShareMode = AudioClientShareMode.Shared,
            };
#pragma warning restore CS0618
            var fmt = cap.WaveFormat;
            _buffer = new BufferedWaveProvider(fmt, TimeSpan.FromSeconds(2)) { DiscardOnBufferOverflow = true, ReadFully = false };
            ISampleProvider sp = _buffer.ToSampleProvider();
            if (fmt.Channels > 1) sp = new DownmixToMono(sp);
            if (fmt.SampleRate != SampleRate) sp = new WdlResamplingSampleProvider(sp, SampleRate);
            _pipeline = sp;

            cap.DataAvailable += OnData;
            cap.RecordingStopped += OnStopped;
            _capture = cap;
            _activeId = device.ID;
            ActiveDeviceName = device.FriendlyName;
            cap.StartRecording();

            _log.Information("Capturing from {Mic} ({Rate} Hz, {Ch} ch, {Bits}-bit {Enc}), shared mode",
                device.FriendlyName, fmt.SampleRate, fmt.Channels, fmt.BitsPerSample, fmt.Encoding);
            SetFailed(false);
        }
        catch (Exception ex)
        {
            Teardown();
            if (!_failed) _log.Warning("Microphone unavailable: {Error}. Retrying every 5 s.", ex.Message);
            SetFailed(true);
        }
        finally
        {
            device?.Dispose();
        }
    }

    // Caller holds _gate.
    private void Teardown()
    {
        if (_capture is { } c)
        {
            c.DataAvailable -= OnData;
            c.RecordingStopped -= OnStopped;
            try { c.StopRecording(); } catch { }
            c.Dispose();
        }
        _capture = null;
        _buffer = null;
        _pipeline = null;
        _activeId = null;
        _slicer.Reset();
    }

    private void SetFailed(bool failed)
    {
        bool changed = _failed != failed;
        _failed = failed;
        if (changed || !failed) AvailabilityChanged?.Invoke(!failed);
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        var buffer = _buffer;
        var pipeline = _pipeline;
        if (buffer is null || pipeline is null || e.BytesRecorded == 0) return;
        buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);

        int n;
        while ((n = pipeline.Read(_readBuf)) > 0)
        {
            var span = _readBuf.AsSpan(0, n);
            if (KeepRing) lock (_ring) _ring.Push(span);
            _slicer.Push(span, f => _frames.Writer.TryWrite(f));
        }
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is null) return;
        _log.Warning("Capture stopped with error: {Error}", e.Exception.Message);
        lock (_gate)
        {
            if (sender != _capture) return;
            Teardown();
            SetFailed(true);
        }
    }

    /// <summary>Every 5 s: retry a failed mic, and follow the Windows default when no device is pinned.</summary>
    private void Watchdog()
    {
        lock (_gate)
        {
            if (!_running) return;
            if (_capture is null) { Restart(); return; }
            if (_wantedId is null)
            {
                try
                {
                    using var en = new MMDeviceEnumerator();
                    using var def = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                    if (def.ID != _activeId)
                    {
                        _log.Information("Default microphone changed to {Mic}", def.FriendlyName);
                        Restart();
                    }
                }
                catch (Exception ex)
                {
                    _log.Debug("Default device check failed: {Error}", ex.Message);
                }
            }
        }
    }

    private async Task WorkerAsync()
    {
        try
        {
            await foreach (var frame in _frames.Reader.ReadAllAsync(_cts.Token))
            {
                LogLevel(frame);
                try { FrameReady?.Invoke(frame); }
                catch (Exception ex) { _log.Error(ex, "Frame handler failed"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void LogLevel(float[] frame)
    {
        _peakDb = Math.Max(_peakDb, AudioMath.RmsDb(frame));
        var now = DateTime.UtcNow;
        if (now - _lastLevelLog < TimeSpan.FromSeconds(30)) return;
        _log.Debug("Mic level: peak {Peak:F1} dBFS over the last 30 s", _peakDb);
        _lastLevelLog = now;
        _peakDb = -100;
    }

    public void Dispose()
    {
        Stop();
        _watchdog.Dispose();
        _cts.Cancel();
        _frames.Writer.TryComplete();
        try { _worker.Wait(1000); } catch { }
    }

    /// <summary>Averages all channels into one.</summary>
    private sealed class DownmixToMono(ISampleProvider source) : ISampleProvider
    {
        private float[] _src = [];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);

        public int Read(Span<float> buffer)
        {
            int ch = source.WaveFormat.Channels;
            int need = buffer.Length * ch;
            if (_src.Length < need) _src = new float[need];
            int got = source.Read(_src.AsSpan(0, need));
            int frames = got / ch;
            for (int i = 0; i < frames; i++)
            {
                float sum = 0;
                for (int c = 0; c < ch; c++) sum += _src[i * ch + c];
                buffer[i] = sum / ch;
            }
            return frames;
        }
    }
}
