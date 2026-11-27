using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FLExtractor.Audio;

/// <summary>
/// Decodes audio files via NAudio. <see cref="AudioFileReader"/> handles wav/mp3/aiff directly
/// and falls back to Media Foundation for flac, m4a, aac and wma.
/// </summary>
public static class AudioDecoder
{
    /// <summary>Extensions Windows/NAudio can decode out of the box.</summary>
    public static readonly string[] SupportedExtensions =
        [".mp3", ".wav", ".aiff", ".aif", ".flac", ".m4a", ".aac", ".wma"];

    /// <summary>Decodes the file, downmixes to mono and resamples to <paramref name="sampleRate"/>.</summary>
    public static float[] LoadMono(string path, int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        using var reader = new AudioFileReader(path);
        ISampleProvider mono = ToMono(reader);
        if (mono.WaveFormat.SampleRate != sampleRate)
            mono = new WdlResamplingSampleProvider(mono, sampleRate);

        var estimate = (int)Math.Min(int.MaxValue - 1024L,
            (long)(reader.TotalTime.TotalSeconds * sampleRate) + 1024);
        var result = new List<float>(Math.Max(estimate, 1024));
        var buffer = new float[sampleRate];
        int read;
        while ((read = mono.Read(buffer, 0, buffer.Length)) > 0)
            result.AddRange(new ArraySegment<float>(buffer, 0, read));
        return result.ToArray();
    }

    /// <summary>
    /// Writes a 44.1 kHz stereo 16-bit WAV (mono sources duplicated to both channels)
    /// and returns its duration in seconds.
    /// </summary>
    public static double ConvertToWav(string inputPath, string outputWavPath)
    {
        const int targetRate = 44100;
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputWavPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using (var reader = new AudioFileReader(inputPath))
        {
            ISampleProvider provider = reader;
            if (provider.WaveFormat.Channels != 2)
                provider = new MonoToStereoSampleProvider(ToMono(provider));
            if (provider.WaveFormat.SampleRate != targetRate)
                provider = new WdlResamplingSampleProvider(provider, targetRate);
            WaveFileWriter.CreateWaveFile16(outputWavPath, provider);
        }

        using var written = new WaveFileReader(outputWavPath);
        return written.TotalTime.TotalSeconds;
    }

    /// <summary>Decodes to 44.1 kHz stereo; returns interleaved samples (L, R, L, R...).</summary>
    public static float[] LoadStereo44k(string path)
    {
        const int targetRate = 44100;
        using var reader = new AudioFileReader(path);
        ISampleProvider provider = reader;
        if (provider.WaveFormat.Channels != 2)
            provider = new MonoToStereoSampleProvider(ToMono(provider));
        if (provider.WaveFormat.SampleRate != targetRate)
            provider = new WdlResamplingSampleProvider(provider, targetRate);

        var result = new List<float>((int)Math.Min(int.MaxValue / 2, (long)(reader.TotalTime.TotalSeconds * targetRate * 2) + 4096));
        var buffer = new float[targetRate * 2];
        int read;
        while ((read = provider.Read(buffer, 0, buffer.Length)) > 0)
            result.AddRange(new ArraySegment<float>(buffer, 0, read));
        return result.ToArray();
    }

    /// <summary>Writes interleaved 44.1 kHz stereo samples as a 16-bit WAV.</summary>
    public static void WriteStereo44k(string path, ReadOnlySpan<float> interleaved)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var writer = new WaveFileWriter(path, new WaveFormat(44100, 16, 2));
        foreach (var s in interleaved) writer.WriteSample(Math.Clamp(s, -1f, 1f));
    }

    /// <summary>Duration of the audio file in seconds.</summary>
    public static double GetDurationSeconds(string path)
    {
        using var reader = new AudioFileReader(path);
        return reader.TotalTime.TotalSeconds;
    }

    private static ISampleProvider ToMono(ISampleProvider source)
    {
        return source.WaveFormat.Channels switch
        {
            1 => source,
            2 => new StereoToMonoSampleProvider(source) { LeftVolume = 0.5f, RightVolume = 0.5f },
            _ => new DownmixToMonoSampleProvider(source),
        };
    }

    /// <summary>Averages all channels of an interleaved multichannel source into mono.</summary>
    private sealed class DownmixToMonoSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _channels;
        private float[] _buffer = [];

        public DownmixToMonoSampleProvider(ISampleProvider source)
        {
            _source = source;
            _channels = source.WaveFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int needed = count * _channels;
            if (_buffer.Length < needed) _buffer = new float[needed];
            int read = _source.Read(_buffer, 0, needed);
            int frames = read / _channels;
            for (int f = 0; f < frames; f++)
            {
                float sum = 0;
                int baseIdx = f * _channels;
                for (int c = 0; c < _channels; c++) sum += _buffer[baseIdx + c];
                buffer[offset + f] = sum / _channels;
            }
            return frames;
        }
    }
}
