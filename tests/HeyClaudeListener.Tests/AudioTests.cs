using HeyClaudeListener.Audio;

namespace HeyClaudeListener.Tests;

public class AudioTests
{
    [Fact]
    public void Slicer_emits_exact_frames_across_uneven_pushes()
    {
        var slicer = new FrameSlicer(4);
        var frames = new List<float[]>();
        float[] input = Enumerable.Range(0, 11).Select(i => (float)i).ToArray();

        slicer.Push(input.AsSpan(0, 3), frames.Add);
        slicer.Push(input.AsSpan(3, 6), frames.Add);
        slicer.Push(input.AsSpan(9, 2), frames.Add);

        Assert.Equal(2, frames.Count);
        Assert.Equal([0f, 1, 2, 3], frames[0]);
        Assert.Equal([4f, 5, 6, 7], frames[1]);

        slicer.Push([11f], frames.Add);
        Assert.Equal([8f, 9, 10, 11], frames[2]);
    }

    [Fact]
    public void Slicer_frames_are_independent_arrays()
    {
        var slicer = new FrameSlicer(2);
        var frames = new List<float[]>();
        slicer.Push([1f, 2, 3, 4], frames.Add);
        Assert.NotSame(frames[0], frames[1]);
        Assert.Equal([1f, 2], frames[0]);
    }

    [Fact]
    public void Frame_size_is_80ms_at_16k()
    {
        Assert.Equal(1280, AudioCapture.FrameSamples);
    }

    [Fact]
    public void Ring_keeps_last_samples_in_order()
    {
        var ring = new SampleRing(4);
        ring.Push([1f, 2]);
        Assert.Equal([1f, 2], ring.Snapshot());
        ring.Push([3f, 4, 5, 6]);
        Assert.Equal([3f, 4, 5, 6], ring.Snapshot());
        ring.Push([7f]);
        Assert.Equal([4f, 5, 6, 7], ring.Snapshot());
    }

    [Fact]
    public void Rms_db()
    {
        Assert.Equal(-100, AudioMath.RmsDb(new float[10]));
        Assert.Equal(0, AudioMath.RmsDb([1f, -1f, 1f, -1f]), 3);
        Assert.Equal(-6.02, AudioMath.RmsDb([0.5f, -0.5f]), 2);
    }
}
