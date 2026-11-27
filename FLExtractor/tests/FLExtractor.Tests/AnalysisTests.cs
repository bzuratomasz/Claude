using FLExtractor.Analysis;

namespace FLExtractor.Tests;

public class AnalysisTests
{
    private const int Sr = 22050;

    [Theory]
    [InlineData(128.0)]
    [InlineData(95.0)]
    public void TempoDetector_DetectsKickTrackTempo(double bpm)
    {
        float[] signal = KickTrack(bpm, seconds: 25, withHats: true);
        double detected = TempoDetector.Detect(signal, Sr);
        Assert.InRange(detected, bpm - 1.0, bpm + 1.0);
    }

    [Fact]
    public void TempoDetector_ReturnsDefaultForSilence()
    {
        Assert.Equal(120.0, TempoDetector.Detect(new float[Sr * 10], Sr));
        Assert.Equal(120.0, TempoDetector.Detect(new float[100], Sr));
    }

    [Fact]
    public void KeyDetector_DetectsAMinor()
    {
        // A3, C4, E4 with an A2 bass, arpeggiated over a sustained pad.
        float[] signal = Chord(new[] { 220.0, 261.63, 329.63 }, bass: 110.0, seconds: 20);
        var key = KeyDetector.Detect(signal, Sr);
        Assert.Equal("A minor", key.Name);
        Assert.Equal("8A", key.Camelot);
        Assert.True(key.Confidence > 0.5, $"confidence {key.Confidence}");
    }

    [Fact]
    public void KeyDetector_DetectsCMajor()
    {
        // C4, E4, G4 with a C3 bass.
        float[] signal = Chord(new[] { 261.63, 329.63, 392.0 }, bass: 130.81, seconds: 20);
        var key = KeyDetector.Detect(signal, Sr);
        Assert.Equal("C major", key.Name);
        Assert.Equal("8B", key.Camelot);
        Assert.True(key.Confidence > 0.5, $"confidence {key.Confidence}");
    }

    [Theory]
    [InlineData(0, false, "8B")]
    [InlineData(7, false, "9B")]
    [InlineData(5, false, "7B")]
    [InlineData(9, true, "8A")]
    [InlineData(0, true, "5A")]
    [InlineData(4, true, "9A")]
    public void KeyDetector_CamelotCodes(int tonic, bool minor, string expected)
    {
        Assert.Equal(expected, KeyDetector.Camelot(tonic, minor));
    }

    [Fact]
    public void Fft_PureToneLandsInExpectedBin()
    {
        const int n = 1024;
        var re = new float[n];
        var im = new float[n];
        for (int i = 0; i < n; i++) re[i] = (float)Math.Sin(2 * Math.PI * 50 * i / n);
        Fft.Forward(re, im);
        int peak = 0;
        double peakMag = 0;
        for (int k = 0; k <= n / 2; k++)
        {
            double m = Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
            if (m > peakMag) { peakMag = m; peak = k; }
        }
        Assert.Equal(50, peak);
        Assert.InRange(peakMag, n / 2 - 1, n / 2 + 1);
    }

    private static float[] KickTrack(double bpm, int seconds, bool withHats)
    {
        var rng = new Random(1234);
        var x = new float[Sr * seconds];
        double beat = 60.0 / bpm;
        int kickLen = (int)(0.25 * Sr);
        int hatLen = (int)(0.05 * Sr);
        for (int b = 0; ; b++)
        {
            double t0 = 0.1 + b * beat;
            int start = (int)Math.Round(t0 * Sr);
            if (start >= x.Length) break;
            for (int i = 0; i < kickLen && start + i < x.Length; i++)
            {
                double t = (double)i / Sr;
                double freq = 50 + 100 * Math.Exp(-t / 0.03); // pitch sweep
                double body = Math.Sin(2 * Math.PI * freq * t) * Math.Exp(-t / 0.08);
                double click = (rng.NextDouble() * 2 - 1) * Math.Exp(-t / 0.004);
                x[start + i] += (float)(0.8 * body + 0.4 * click);
            }

            if (withHats)
            {
                int hs = (int)Math.Round((t0 + beat / 2) * Sr);
                for (int i = 0; i < hatLen && hs + i < x.Length; i++)
                {
                    double t = (double)i / Sr;
                    x[hs + i] += (float)(0.15 * (rng.NextDouble() * 2 - 1) * Math.Exp(-t / 0.015));
                }
            }
        }
        return x;
    }

    private static float[] Chord(double[] notes, double bass, int seconds)
    {
        var x = new float[Sr * seconds];
        double[] harmonicAmp = { 1.0, 0.5, 0.25, 0.15 };
        double noteDur = 0.25; // arpeggio step

        for (int i = 0; i < x.Length; i++)
        {
            double t = (double)i / Sr;
            double s = 0;

            // Sustained pad: all chord tones plus bass.
            foreach (double f in notes) s += 0.3 * Tone(f, t, harmonicAmp);
            s += 0.4 * Tone(bass, t, harmonicAmp);

            // Arpeggio one octave up, cycling through the chord tones.
            int step = (int)(t / noteDur);
            double local = t - step * noteDur;
            double arpFreq = notes[step % notes.Length] * 2;
            s += 0.3 * Math.Exp(-local / 0.15) * Tone(arpFreq, t, harmonicAmp);

            x[i] = (float)(0.2 * s);
        }
        return x;
    }

    private static double Tone(double f, double t, double[] harmonicAmp)
    {
        double s = 0;
        for (int h = 0; h < harmonicAmp.Length; h++)
            s += harmonicAmp[h] * Math.Sin(2 * Math.PI * f * (h + 1) * t);
        return s;
    }
}
