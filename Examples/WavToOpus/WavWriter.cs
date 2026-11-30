namespace WavToOpus;

using System.Buffers.Binary;
using System.Text;

/// <summary>
/// Writes 16-bit PCM audio to a WAV file.
/// <para>
/// PCM is just the raw samples: each sample is the amplitude of the wave at one moment,
/// stored here as a signed 16-bit integer (-32768..32767). For multi-channel audio the
/// samples are interleaved: L R L R ... The WAV file is a 44-byte header describing the
/// format (sample rate, channels, bit depth) followed by those samples.
/// </para>
/// </summary>
internal sealed class WavWriter : IDisposable
{
    private const int HeaderSize = 44;
    private const short BitsPerSample = 16;
    private const short BytesPerSample = BitsPerSample / 8;

    private readonly FileStream stream;
    private readonly int channels;
    private byte[] buffer = Array.Empty<byte>();
    private long dataSize;

    public WavWriter(string path, int sampleRate, int channels)
    {
        this.channels = channels;
        stream = new FileStream(path, FileMode.Create, FileAccess.Write);

        // The sizes aren't known yet; they are filled in by Dispose().
        WriteHeader(sampleRate, dataSize: 0);
    }

    /// <summary>Converts planar float samples (range -1.0..1.0) to interleaved 16-bit PCM and appends them.</summary>
    public void Write(float[][] samples, int numSamples)
    {
        var size = numSamples * channels * BytesPerSample;
        if (buffer.Length < size)
            buffer = new byte[size];

        var offset = 0;
        for (var i = 0; i < numSamples; i++)
        {
            for (var ch = 0; ch < channels; ch++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(offset), ToInt16(samples[ch][i]));
                offset += BytesPerSample;
            }
        }

        if (dataSize + size > uint.MaxValue - (HeaderSize - 8))
            throw new InvalidOperationException("The WAV format is limited to 4 GB.");

        stream.Write(buffer, 0, size);
        dataSize += size;
    }

    public void Dispose()
    {
        // Patch the RIFF chunk size (offset 4) and the data chunk size (offset 40).
        Span<byte> value = stackalloc byte[4];

        BinaryPrimitives.WriteUInt32LittleEndian(value, (uint)(HeaderSize - 8 + dataSize));
        stream.Position = 4;
        stream.Write(value);

        BinaryPrimitives.WriteUInt32LittleEndian(value, (uint)dataSize);
        stream.Position = 40;
        stream.Write(value);

        stream.Dispose();
    }

    /// <summary>
    /// Float to 16-bit integer: scale -1.0..1.0 to -32767..32767, rounding to the nearest step.
    /// Values outside the range (possible after resampling or decoding) are clipped instead of wrapping around.
    /// </summary>
    private static short ToInt16(float sample)
    {
        var clamped = Math.Clamp(sample, -1f, 1f);
        return (short)MathF.Round(clamped * short.MaxValue);
    }

    private void WriteHeader(int sampleRate, long dataSize)
    {
        // Plain PCM header (format tag 1). Files with more than 2 channels should strictly use
        // WAVE_FORMAT_EXTENSIBLE to describe speaker positions, but most players accept this too.
        var blockAlign = (short)(channels * BytesPerSample);   // bytes per sample frame (all channels)
        var byteRate = sampleRate * blockAlign;                 // bytes per second

        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write((uint)(HeaderSize - 8 + dataSize));
        writer.Write("WAVE"u8);

        writer.Write("fmt "u8);
        writer.Write(16);               // fmt chunk size
        writer.Write((short)1);         // format: 1 = PCM
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write(blockAlign);
        writer.Write(BitsPerSample);

        writer.Write("data"u8);
        writer.Write((uint)dataSize);
    }
}
