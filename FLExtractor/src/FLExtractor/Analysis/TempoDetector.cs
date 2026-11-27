namespace FLExtractor.Analysis;

/// <summary>Estimates global tempo (BPM) from a mono signal using spectral-flux autocorrelation.</summary>
public static class TempoDetector
{
    private const int FftSize = 1024;
    private const int Hop = 256;
    private const double MinBpm = 60.0;
    private const double MaxBpm = 200.0;
    private const double PriorCenterBpm = 120.0;
    private const double PriorSigmaOctaves = 1.0;
    private const double DefaultBpm = 120.0;

    public static double Detect(float[] mono, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(mono);
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));

        // Need at least ~4 seconds of audio and some energy.
        if (mono.Length < sampleRate * 4 || mono.Length < FftSize * 4) return DefaultBpm;
        double energy = 0;
        for (int i = 0; i < mono.Length; i++) energy += (double)mono[i] * mono[i];
        if (Math.Sqrt(energy / mono.Length) < 1e-5) return DefaultBpm;

        double frameRate = (double)sampleRate / Hop;
        float[] env = OnsetEnvelope(mono, frameRate);
        int n = env.Length;

        int minLag = Math.Max(2, (int)Math.Floor(60.0 * frameRate / MaxBpm));
        int maxLag = (int)Math.Ceiling(60.0 * frameRate / MinBpm);
        if (maxLag + 2 >= n / 2) return DefaultBpm;

        // Unbiased autocorrelation up to 4x the slowest lag (extra range is used for refinement).
        int acfMax = Math.Min(maxLag * 4 + 8, n / 2);
        var acf = new double[acfMax + 1];
        for (int lag = 0; lag <= acfMax; lag++)
        {
            double s = 0;
            for (int i = 0; i + lag < n; i++) s += (double)env[i] * env[i + lag];
            acf[lag] = s / (n - lag);
        }
        if (acf[0] <= 0) return DefaultBpm;

        // Weight candidate lags by a log-Gaussian tempo prior to suppress octave errors.
        var weighted = new double[maxLag + 2];
        int best = -1;
        double bestVal = double.NegativeInfinity;
        for (int lag = minLag - 1; lag <= maxLag + 1 && lag <= acfMax; lag++)
        {
            double bpm = 60.0 * frameRate / lag;
            double oct = Math.Log2(bpm / PriorCenterBpm) / PriorSigmaOctaves;
            weighted[lag] = acf[lag] * Math.Exp(-0.5 * oct * oct);
            if (lag >= minLag && lag <= maxLag && weighted[lag] > bestVal)
            {
                bestVal = weighted[lag];
                best = lag;
            }
        }
        if (best < 0 || bestVal <= 0) return DefaultBpm;

        double lag0 = best + ParabolicOffset(weighted[best - 1], weighted[best], weighted[best + 1]);

        // Refine using the ACF peak at an integer multiple of the beat lag (k-fold finer resolution).
        double refined = lag0;
        for (int k = 4; k >= 2; k--)
        {
            double target = lag0 * k;
            int lo = Math.Max(2, (int)Math.Floor(target - k));
            int hi = Math.Min(acfMax - 1, (int)Math.Ceiling(target + k));
            if (lo >= hi) continue;
            int pk = lo;
            for (int l = lo; l <= hi; l++) if (acf[l] > acf[pk]) pk = l;
            if (pk == lo || pk == hi) continue;          // not a local maximum within the window
            if (acf[pk] < 0.25 * acf[best]) continue;    // weak multiple; don't trust it
            double p = pk + ParabolicOffset(acf[pk - 1], acf[pk], acf[pk + 1]);
            refined = p / k;
            break;
        }

        double result = 60.0 * frameRate / refined;
        if (double.IsNaN(result) || double.IsInfinity(result)) return DefaultBpm;
        return Math.Round(result, 2);
    }

    private static double ParabolicOffset(double a, double b, double c)
    {
        double denom = a - 2 * b + c;
        if (Math.Abs(denom) < 1e-12) return 0;
        double d = 0.5 * (a - c) / denom;
        return Math.Clamp(d, -0.5, 0.5);
    }

    /// <summary>Half-wave rectified log-magnitude spectral flux, local-mean subtracted.</summary>
    private static float[] OnsetEnvelope(float[] mono, double frameRate)
    {
        int frames = 1 + (mono.Length - FftSize) / Hop;
        int bins = FftSize / 2 + 1;
        var window = Fft.HannWindow(FftSize);
        var re = new float[FftSize];
        var im = new float[FftSize];
        var mag = new float[bins];
        var prev = new float[bins];
        var cur = new float[bins];
        var flux = new float[frames];

        for (int f = 0; f < frames; f++)
        {
            Fft.MagnitudeFrame(mono, f * Hop, window, re, im, mag);
            double sum = 0;
            for (int k = 1; k < bins; k++)
            {
                cur[k] = MathF.Log(1f + 100f * mag[k]);
                if (f > 0)
                {
                    float d = cur[k] - prev[k];
                    if (d > 0) sum += d;
                }
            }
            flux[f] = (float)sum;
            (prev, cur) = (cur, prev);
        }

        // Subtract the local mean (~0.5 s window) and rectify again.
        int half = Math.Max(1, (int)Math.Round(0.25 * frameRate));
        var prefix = new double[frames + 1];
        for (int i = 0; i < frames; i++) prefix[i + 1] = prefix[i] + flux[i];
        var env = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            int a = Math.Max(0, i - half), b = Math.Min(frames, i + half + 1);
            double mean = (prefix[b] - prefix[a]) / (b - a);
            double v = flux[i] - mean;
            env[i] = v > 0 ? (float)v : 0f;
        }
        return env;
    }
}
