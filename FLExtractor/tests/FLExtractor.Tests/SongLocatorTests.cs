using FLExtractor;
using FLExtractor.Audio;
using NAudio.Wave;

namespace FLExtractor.Tests;

public sealed class SongLocatorTests : IDisposable
{
    private readonly string _dir;

    public SongLocatorTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "FLExtractorTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static void WriteSine(string path, int sampleRate, int channels, double seconds, double freq = 440)
    {
        var format = new WaveFormat(sampleRate, 16, channels);
        using var writer = new WaveFileWriter(path, format);
        int frames = (int)(sampleRate * seconds);
        for (int i = 0; i < frames; i++)
        {
            float s = (float)(0.5 * Math.Sin(2 * Math.PI * freq * i / sampleRate));
            for (int c = 0; c < channels; c++) writer.WriteSample(s);
        }
    }

    [Fact]
    public void Search_FindsBestMatchingFile()
    {
        var sub = Directory.CreateDirectory(Path.Combine(_dir, "Albums", "Discovery")).FullName;
        var target = Path.Combine(sub, "Daft Punk - One More Time.wav");
        WriteSine(target, 8000, 1, 0.05);
        WriteSine(Path.Combine(_dir, "Other Artist - Something.wav"), 8000, 1, 0.05);
        WriteSine(Path.Combine(_dir, "Daft Punk - Around the World.wav"), 8000, 1, 0.05);
        File.WriteAllText(Path.Combine(_dir, "Daft Punk - One More Time.txt"), "not audio");

        var results = SongLocator.Search("one more time daft punk",
            [_dir, Path.Combine(_dir, "does-not-exist")]);

        Assert.NotEmpty(results);
        Assert.Equal(target, results[0].Path, ignoreCase: true);
        Assert.Equal("Daft Punk", results[0].Artist);
        Assert.Equal("One More Time", results[0].Title);
        Assert.All(results, r => Assert.True(r.Score > 0.3));
        Assert.DoesNotContain(results, r => r.Path.EndsWith("Something.wav", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(results, r => r.Path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Search_IgnoresDiacriticsAndPunctuation()
    {
        var target = Path.Combine(_dir, "Beyoncé - Crazy in Love!.wav");
        WriteSine(target, 8000, 1, 0.05);

        var results = SongLocator.Search("beyonce crazy in love", [_dir]);

        Assert.Single(results);
        Assert.Equal(target, results[0].Path, ignoreCase: true);
    }

    [Fact]
    public void Search_ExistingFilePath_ReturnedDirectly()
    {
        var file = Path.Combine(_dir, "anything.wav");
        WriteSine(file, 8000, 1, 0.05);

        var results = SongLocator.Search(file, []);

        var match = Assert.Single(results);
        Assert.Equal(Path.GetFullPath(file), match.Path, ignoreCase: true);
        Assert.Equal(1.0, match.Score);
    }

    [Fact]
    public void Search_NoMatch_ReturnsEmpty()
    {
        WriteSine(Path.Combine(_dir, "Other Artist - Something.wav"), 8000, 1, 0.05);

        Assert.Empty(SongLocator.Search("one more time daft punk", [_dir]));
    }

    [Fact]
    public void AudioDecoder_ConvertToWav_And_LoadMono()
    {
        var source = Path.Combine(_dir, "sine.wav");
        WriteSine(source, 22050, 1, 1.0);

        var output = Path.Combine(_dir, "out", "converted.wav");
        double duration = AudioDecoder.ConvertToWav(source, output);

        Assert.True(File.Exists(output));
        Assert.InRange(duration, 0.98, 1.02);
        using (var reader = new WaveFileReader(output))
        {
            Assert.Equal(44100, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
            Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        }
        Assert.InRange(AudioDecoder.GetDurationSeconds(output), 0.98, 1.02);

        const int rate = 16000;
        float[] mono = AudioDecoder.LoadMono(output, rate);
        Assert.InRange(mono.Length, rate * 0.97, rate * 1.03);
        Assert.Contains(mono, s => Math.Abs(s) > 0.3f);
    }

    [Fact]
    public void AudioDecoder_LoadMono_DownmixesStereo()
    {
        var source = Path.Combine(_dir, "stereo.wav");
        WriteSine(source, 44100, 2, 0.5);

        float[] mono = AudioDecoder.LoadMono(source, 44100);

        Assert.InRange(mono.Length, 44100 * 0.5 - 50, 44100 * 0.5 + 50);
        Assert.InRange(mono.Max(), 0.45f, 0.55f);
    }
}
