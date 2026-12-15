namespace HeyClaudeListener.Audio;

/// <summary>Turns arbitrary-length runs of samples into fixed-size frames (80 ms at 16 kHz = 1280 samples).</summary>
public sealed class FrameSlicer(int frameSize)
{
    private float[] _pending = new float[frameSize];
    private int _count;

    public int FrameSize { get; } = frameSize;

    /// <summary>Appends samples; calls <paramref name="onFrame"/> with each completed frame (a fresh array each time).</summary>
    public void Push(ReadOnlySpan<float> samples, Action<float[]> onFrame)
    {
        while (samples.Length > 0)
        {
            int take = Math.Min(FrameSize - _count, samples.Length);
            samples[..take].CopyTo(_pending.AsSpan(_count));
            _count += take;
            samples = samples[take..];
            if (_count == FrameSize)
            {
                var frame = _pending;
                _pending = new float[FrameSize];
                _count = 0;
                onFrame(frame);
            }
        }
    }

    public void Reset() => _count = 0;
}

/// <summary>Keeps the last N samples (for the opt-in debug snapshot). Memory only.</summary>
public sealed class SampleRing(int capacity)
{
    private readonly float[] _buf = new float[capacity];
    private int _pos;
    private bool _full;

    public void Push(ReadOnlySpan<float> samples)
    {
        foreach (var s in samples)
        {
            _buf[_pos++] = s;
            if (_pos == _buf.Length) { _pos = 0; _full = true; }
        }
    }

    public float[] Snapshot()
    {
        if (!_full) return _buf[.._pos];
        var r = new float[_buf.Length];
        Array.Copy(_buf, _pos, r, 0, _buf.Length - _pos);
        Array.Copy(_buf, 0, r, _buf.Length - _pos, _pos);
        return r;
    }

    public void Clear() { _pos = 0; _full = false; }
}

public static class AudioMath
{
    /// <summary>RMS level in dBFS (−100 for silence).</summary>
    public static double RmsDb(ReadOnlySpan<float> s)
    {
        if (s.Length == 0) return -100;
        double sum = 0;
        foreach (var x in s) sum += x * x;
        double rms = Math.Sqrt(sum / s.Length);
        return rms <= 1e-5 ? -100 : 20 * Math.Log10(rms);
    }
}
