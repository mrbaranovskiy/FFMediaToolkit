namespace WavToOpus;

/// <summary>
/// Collects planar samples and hands them out in blocks of exactly <c>frameSize</c> samples.
/// Decoders return frames of arbitrary length, but the Opus encoder needs a fixed frame size.
/// </summary>
internal sealed class FrameFifo
{
    private readonly float[][] pending;
    private readonly int frameSize;
    private int count;

    public FrameFifo(int channels, int frameSize)
    {
        this.frameSize = frameSize;
        pending = new float[channels][];
        for (var ch = 0; ch < channels; ch++)
            pending[ch] = new float[frameSize];
    }

    /// <summary>
    /// Appends <paramref name="numSamples"/> samples and calls <paramref name="onFrame"/> for every completed frame.
    /// The frame array is reused, so the callback must copy the data (AudioOutputStream.AddFrame does).
    /// </summary>
    public void Write(float[][] samples, int numSamples, Action<float[][]> onFrame)
    {
        var offset = 0;
        while (offset < numSamples)
        {
            var n = Math.Min(frameSize - count, numSamples - offset);
            for (var ch = 0; ch < pending.Length; ch++)
                Array.Copy(samples[ch], offset, pending[ch], count, n);

            count += n;
            offset += n;

            if (count == frameSize)
            {
                onFrame(pending);
                count = 0;
            }
        }
    }

    /// <summary>Emits the remaining samples (if any) as one last frame, padded with silence.</summary>
    public void FlushPadded(Action<float[][]> onFrame)
    {
        if (count == 0)
            return;

        foreach (var channel in pending)
            Array.Clear(channel, count, frameSize - count);

        onFrame(pending);
        count = 0;
    }
}
