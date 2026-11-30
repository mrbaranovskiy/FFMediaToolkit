namespace WavToOpus;

using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

/// <summary>
/// Converts planar float audio between sample rates and channel counts using FFmpeg's libswresample.
/// FFMediaToolkit does not resample on its own, and Opus only accepts 48 kHz input
/// (libopus also allows 8/12/16/24 kHz, but not 44.1 kHz, which most WAV files use).
/// </summary>
internal sealed unsafe class Resampler : IDisposable
{
    private readonly int inChannels;
    private readonly int outChannels;
    private SwrContext* context;

    public Resampler(int inChannels, int inSampleRate, int outChannels, int outSampleRate)
    {
        this.inChannels = inChannels;
        this.outChannels = outChannels;

        AVChannelLayout inLayout, outLayout;
        ffmpeg.av_channel_layout_default(&inLayout, inChannels);
        ffmpeg.av_channel_layout_default(&outLayout, outChannels);

        SwrContext* ctx = null;
        Check(ffmpeg.swr_alloc_set_opts2(
            &ctx,
            &outLayout, AVSampleFormat.AV_SAMPLE_FMT_FLTP, outSampleRate,
            &inLayout, AVSampleFormat.AV_SAMPLE_FMT_FLTP, inSampleRate,
            0, null), "swr_alloc_set_opts2");
        context = ctx;
        Check(ffmpeg.swr_init(context), "swr_init");
    }

    /// <summary>Converts a block of samples. The returned arrays are valid for <c>count</c> samples.</summary>
    public (float[][] Samples, int Count) Convert(float[][] input, int numSamples) => Run(input, numSamples);

    /// <summary>Returns the samples still buffered inside the resampler at the end of the stream.</summary>
    public (float[][] Samples, int Count) Flush() => Run(null, 0);

    public void Dispose()
    {
        fixed (SwrContext** ptr = &context)
        {
            ffmpeg.swr_free(ptr);
        }
    }

    private (float[][] Samples, int Count) Run(float[][]? input, int numSamples)
    {
        var capacity = Math.Max(ffmpeg.swr_get_out_samples(context, numSamples), 0);
        var output = new float[outChannels][];
        for (var ch = 0; ch < outChannels; ch++)
            output[ch] = new float[capacity];

        if (capacity == 0)
            return (output, 0);

        var handles = new List<GCHandle>(inChannels + outChannels);
        try
        {
            var outPtrs = stackalloc byte*[outChannels];
            for (var ch = 0; ch < outChannels; ch++)
                outPtrs[ch] = Pin(output[ch], handles);

            byte** inPtrs = null;
            if (input != null)
            {
                var ptrs = stackalloc byte*[inChannels];
                for (var ch = 0; ch < inChannels; ch++)
                    ptrs[ch] = Pin(input[ch], handles);
                inPtrs = ptrs;
            }

            // A null input drains the samples delayed inside the resampler.
            var converted = ffmpeg.swr_convert(context, outPtrs, capacity, inPtrs, numSamples);
            Check(converted, "swr_convert");
            return (output, converted);
        }
        finally
        {
            foreach (var handle in handles)
                handle.Free();
        }
    }

    private static byte* Pin(float[] array, List<GCHandle> handles)
    {
        var handle = GCHandle.Alloc(array, GCHandleType.Pinned);
        handles.Add(handle);
        return (byte*)handle.AddrOfPinnedObject();
    }

    private static void Check(int result, string function)
    {
        if (result < 0)
            throw new InvalidOperationException($"{function} failed with error code {result}.");
    }
}
