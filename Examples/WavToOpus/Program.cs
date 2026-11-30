// Converts audio between WAV (PCM) and Opus, in either direction.
//
// Usage:
//   WavToOpus <input.wav> [output.opus] [--bitrate <kbps>] [--ffmpeg <dir>]   encode to Opus
//   WavToOpus <input.opus> [output.wav] [--ffmpeg <dir>]                      decode to 16-bit PCM WAV
//
// The output extension picks the direction: ".wav" decodes to PCM, anything else
// (.opus / .ogg / .webm / .mkv) encodes to Opus. The input can be any audio file FFmpeg can read.
using System.Diagnostics;
using FFMediaToolkit;
using FFMediaToolkit.Audio;
using FFMediaToolkit.Decoding;
using FFMediaToolkit.Encoding;
using WavToOpus;

// Opus always works at 48 kHz internally, and FFmpeg's Opus encoders only accept
// frames of a fixed size. 960 samples = 20 ms at 48 kHz (the Opus default).
const int OpusSampleRate = 48_000;
const int OpusFrameSize = 960;

if (!TryParseArgs(args, out var inputPath, out var outputPath, out var bitrateKbps, out var ffmpegDir))
{
    Console.Error.WriteLine("Usage: WavToOpus <input> [output] [--bitrate <kbps>] [--ffmpeg <dir>]");
    Console.Error.WriteLine("  output     .wav = decode to 16-bit PCM; .opus/.ogg/.webm/.mkv = encode to Opus.");
    Console.Error.WriteLine("             Default: <input>.opus for a .wav input, otherwise <input>.wav.");
    Console.Error.WriteLine("  --bitrate  Opus bitrate in kbit/s (6-510). Default: 96.");
    Console.Error.WriteLine("  --ffmpeg   Directory with FFmpeg 9.x shared DLLs. Default: <app dir>\\runtimes\\win-x64\\native");
    return 1;
}

if (ffmpegDir != null)
{
    FFmpegLoader.FFmpegPath = ffmpegDir;
}

try
{
    FFmpegLoader.LoadFFmpeg();
    Console.WriteLine($"FFmpeg {FFmpegLoader.FFmpegVersion} ({FFmpegLoader.FFmpegLicense})");

    var stopwatch = Stopwatch.StartNew();
    var duration = IsWav(outputPath)
        ? DecodeToPcmWav(inputPath, outputPath)
        : EncodeToOpus(inputPath, outputPath, bitrateKbps);
    stopwatch.Stop();

    Console.WriteLine($"Done: {duration:hh\\:mm\\:ss\\.fff} of audio converted in {stopwatch.Elapsed.TotalSeconds:F2} s");
    Console.WriteLine($"Output: {outputPath} ({new FileInfo(outputPath).Length / 1024.0:F1} KiB)");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 2;
}

static bool IsWav(string path) => Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase);

// Decodes any audio file to uncompressed PCM. The library's decoder returns planar 32-bit float
// samples; WavWriter converts them to the interleaved 16-bit integers a standard WAV file holds.
// Sample rate and channel count are kept as they are (decoded Opus is always 48 kHz).
static TimeSpan DecodeToPcmWav(string inputPath, string outputPath)
{
    using var input = MediaFile.Open(inputPath, new MediaOptions { StreamsToLoad = MediaMode.Audio });
    if (!input.HasAudio)
        throw new InvalidOperationException("The input file has no audio stream.");

    var info = input.Audio.Info;
    Console.WriteLine($"Input:  {info.CodecName}, {info.SampleRate} Hz, {info.NumChannels} ch, {input.Info.Duration:hh\\:mm\\:ss\\.fff}");
    Console.WriteLine($"Output: PCM 16-bit WAV, {info.SampleRate} Hz, {info.NumChannels} ch");

    long totalSamples = 0;
    using (var wav = new WavWriter(outputPath, info.SampleRate, info.NumChannels))
    {
        while (input.Audio.TryGetNextFrame(out var data))
        {
            var numSamples = data.NumSamples;
            var samples = data.GetSampleData();
            data.Dispose();

            wav.Write(samples, numSamples);
            totalSamples += numSamples;
        }
    }

    return TimeSpan.FromSeconds((double)totalSamples / info.SampleRate);
}

static TimeSpan EncodeToOpus(string inputPath, string outputPath, int bitrateKbps)
{
    using var input = MediaFile.Open(inputPath, new MediaOptions { StreamsToLoad = MediaMode.Audio });
    if (!input.HasAudio)
        throw new InvalidOperationException("The input file has no audio stream.");

    var inInfo = input.Audio.Info;

    // Plain Opus streams are mono or stereo; anything with more channels is downmixed to stereo.
    var outChannels = Math.Min(inInfo.NumChannels, 2);

    Console.WriteLine($"Input:  {inInfo.CodecName}, {inInfo.SampleRate} Hz, {inInfo.NumChannels} ch, {input.Info.Duration:hh\\:mm\\:ss\\.fff}");
    Console.WriteLine($"Output: opus, {OpusSampleRate} Hz, {outChannels} ch, {bitrateKbps} kbit/s");

    // FFmpeg's built-in Opus encoder takes planar float, which is exactly what
    // AudioOutputStream.AddFrame(float[][]) sends (that overload does not convert to SampleFormat,
    // so libopus, which wants interleaved s16/flt, can't be fed through it).
    var settings = new AudioEncoderSettings(OpusSampleRate, outChannels)
    {
        CodecName = "opus",
        SampleFormat = SampleFormat.SingleP,
        SamplesPerFrame = OpusFrameSize,
        Bitrate = bitrateKbps * 1000,
    };

    // The built-in encoder is flagged "experimental" by FFmpeg and refuses to open without this.
    settings.CodecOptions["strict"] = "experimental";

    // Resamples to 48 kHz (and downmixes if needed); the FIFO cuts the result into encoder-sized frames.
    using var resampler = new Resampler(inInfo.NumChannels, inInfo.SampleRate, outChannels, OpusSampleRate);
    var fifo = new FrameFifo(outChannels, OpusFrameSize);

    long totalSamples = 0;

    // Disposing the output flushes the encoder and writes the container trailer.
    using (var output = MediaBuilder.CreateContainer(outputPath).WithAudio(settings).Create())
    {
        var encoder = output.Audio;

        while (input.Audio.TryGetNextFrame(out var data))
        {
            var numSamples = data.NumSamples;
            var samples = data.GetSampleData(); // planar float, one array per channel
            data.Dispose();

            var (resampled, count) = resampler.Convert(samples, numSamples);
            fifo.Write(resampled, count, frame => encoder.AddFrame(frame));
            totalSamples += count;
        }

        // Drain the resampler, then pad the last partial frame with silence.
        var (tail, tailCount) = resampler.Flush();
        fifo.Write(tail, tailCount, frame => encoder.AddFrame(frame));
        fifo.FlushPadded(frame => encoder.AddFrame(frame));
        totalSamples += tailCount;
    }

    return TimeSpan.FromSeconds((double)totalSamples / OpusSampleRate);
}

static bool TryParseArgs(string[] args, out string inputPath, out string outputPath, out int bitrateKbps, out string? ffmpegDir)
{
    inputPath = outputPath = string.Empty;
    bitrateKbps = 96;
    ffmpegDir = null;

    var positional = new List<string>();
    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--bitrate" when i + 1 < args.Length && int.TryParse(args[i + 1], out var kbps) && kbps is >= 6 and <= 510:
                bitrateKbps = kbps;
                i++;
                break;
            case "--ffmpeg" when i + 1 < args.Length:
                ffmpegDir = Path.GetFullPath(args[++i]);
                break;
            case var a when a.StartsWith("--"):
                return false;
            default:
                positional.Add(args[i]);
                break;
        }
    }

    if (positional.Count is < 1 or > 2)
        return false;

    // MediaBuilder requires an absolute output path.
    inputPath = Path.GetFullPath(positional[0]);
    var defaultOutput = Path.ChangeExtension(inputPath, IsWav(inputPath) ? ".opus" : ".wav");
    outputPath = Path.GetFullPath(positional.Count == 2 ? positional[1] : defaultOutput);

    if (string.Equals(inputPath, outputPath, StringComparison.OrdinalIgnoreCase))
        return false;
    return true;
}
