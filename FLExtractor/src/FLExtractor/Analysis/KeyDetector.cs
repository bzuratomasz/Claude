namespace FLExtractor.Analysis;

/// <summary>Detected musical key.</summary>
/// <param name="Name">e.g. "A minor", "C# major" (sharps only).</param>
/// <param name="Camelot">Camelot wheel code, e.g. "8A" / "8B".</param>
/// <param name="Confidence">Pearson correlation of the best key profile (roughly 0..1).</param>
public sealed record KeyResult(string Name, string Camelot, double Confidence);

/// <summary>Krumhansl-Kessler key estimation from a whole-song chromagram.</summary>
public static class KeyDetector
{
    private const int FftSize = 4096;
    private const int Hop = 2048;
    private const double MinFreq = 55.0;
    private const double MaxFreq = 2000.0;

    private static readonly string[] PitchNames =
        { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

    // Krumhansl-Kessler probe-tone profiles, index 0 = tonic.
    private static readonly double[] MajorProfile =
        { 6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88 };
    private static readonly double[] MinorProfile =
        { 6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17 };

    public static KeyResult Detect(float[] mono, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(mono);
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));

        double[] chroma = Chromagram(mono, sampleRate);
        double total = chroma.Sum();
        if (total <= 0 || double.IsNaN(total))
            return new KeyResult("C major", Camelot(0, minor: false), 0.0);

        int bestTonic = 0;
        bool bestMinor = false;
        double bestR = double.NegativeInfinity;
        var rotated = new double[12];
        for (int tonic = 0; tonic < 12; tonic++)
        {
            for (int i = 0; i < 12; i++) rotated[i] = chroma[(tonic + i) % 12];
            double rMaj = Pearson(rotated, MajorProfile);
            double rMin = Pearson(rotated, MinorProfile);
            if (rMaj > bestR) { bestR = rMaj; bestTonic = tonic; bestMinor = false; }
            if (rMin > bestR) { bestR = rMin; bestTonic = tonic; bestMinor = true; }
        }

        string name = $"{PitchNames[bestTonic]} {(bestMinor ? "minor" : "major")}";
        double confidence = double.IsNaN(bestR) ? 0.0 : Math.Round(bestR, 4);
        return new KeyResult(name, Camelot(bestTonic, bestMinor), confidence);
    }

    /// <summary>Camelot code for a tonic pitch class (C = 0) and mode.</summary>
    public static string Camelot(int tonic, bool minor)
    {
        // Major keys: C = 8B, each fifth up adds one. Minor keys share the number of their relative major.
        int majorPc = minor ? (tonic + 3) % 12 : ((tonic % 12) + 12) % 12;
        int number = ((7 * majorPc) % 12 + 7) % 12 + 1;
        return $"{number}{(minor ? "A" : "B")}";
    }

    private static double[] Chromagram(float[] mono, int sampleRate)
    {
        var chroma = new double[12];
        if (mono.Length == 0) return chroma;

        int bins = FftSize / 2 + 1;
        double binHz = (double)sampleRate / FftSize;
        int kMin = Math.Max(1, (int)Math.Ceiling(MinFreq / binHz));
        int kMax = Math.Min(bins - 1, (int)Math.Floor(Math.Min(MaxFreq, sampleRate / 2.0) / binHz));
        if (kMin > kMax) return chroma;

        // Precompute pitch class per bin.
        var pcOfBin = new int[bins];
        for (int k = kMin; k <= kMax; k++)
        {
            double midi = 69.0 + 12.0 * Math.Log2(k * binHz / 440.0);
            int m = (int)Math.Round(midi);
            pcOfBin[k] = ((m % 12) + 12) % 12;
        }

        var window = Fft.HannWindow(FftSize);
        var re = new float[FftSize];
        var im = new float[FftSize];
        var mag = new float[bins];
        int frames = mono.Length <= FftSize ? 1 : 1 + (mono.Length - FftSize + Hop - 1) / Hop;
        var frameChroma = new double[12];

        for (int f = 0; f < frames; f++)
        {
            Fft.MagnitudeFrame(mono, f * Hop, window, re, im, mag);
            Array.Clear(frameChroma);
            for (int k = kMin; k <= kMax; k++)
                frameChroma[pcOfBin[k]] += (double)mag[k] * mag[k];

            // Per-frame normalisation so loud passages don't dominate the whole-song profile.
            double max = frameChroma.Max();
            if (max <= 1e-12) continue;
            for (int i = 0; i < 12; i++) chroma[i] += Math.Sqrt(frameChroma[i] / max);
        }
        return chroma;
    }

    private static double Pearson(double[] x, double[] y)
    {
        int n = x.Length;
        double mx = 0, my = 0;
        for (int i = 0; i < n; i++) { mx += x[i]; my += y[i]; }
        mx /= n; my /= n;
        double sxy = 0, sxx = 0, syy = 0;
        for (int i = 0; i < n; i++)
        {
            double dx = x[i] - mx, dy = y[i] - my;
            sxy += dx * dy; sxx += dx * dx; syy += dy * dy;
        }
        double d = Math.Sqrt(sxx * syy);
        return d <= 0 ? 0 : sxy / d;
    }
}
