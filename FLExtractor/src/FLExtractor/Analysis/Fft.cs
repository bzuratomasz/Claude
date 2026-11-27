namespace FLExtractor.Analysis;

/// <summary>Minimal in-place radix-2 complex FFT and window helpers.</summary>
public static class Fft
{
    /// <summary>
    /// In-place forward FFT. <paramref name="re"/> and <paramref name="im"/> must have the same
    /// power-of-two length.
    /// </summary>
    public static void Forward(float[] re, float[] im)
    {
        ArgumentNullException.ThrowIfNull(re);
        ArgumentNullException.ThrowIfNull(im);
        int n = re.Length;
        if (im.Length != n) throw new ArgumentException("re and im must have the same length.");
        if (n == 0 || (n & (n - 1)) != 0) throw new ArgumentException("Length must be a power of two.");
        if (n == 1) return;

        // Bit-reversal permutation.
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        // Butterflies.
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2.0 * Math.PI / len;
            double wRe = Math.Cos(ang), wIm = Math.Sin(ang);
            int half = len >> 1;
            for (int i = 0; i < n; i += len)
            {
                double curRe = 1.0, curIm = 0.0;
                for (int k = 0; k < half; k++)
                {
                    int a = i + k, b = a + half;
                    double tRe = re[b] * curRe - im[b] * curIm;
                    double tIm = re[b] * curIm + im[b] * curRe;
                    re[b] = (float)(re[a] - tRe);
                    im[b] = (float)(im[a] - tIm);
                    re[a] = (float)(re[a] + tRe);
                    im[a] = (float)(im[a] + tIm);
                    double nRe = curRe * wRe - curIm * wIm;
                    curIm = curRe * wIm + curIm * wRe;
                    curRe = nRe;
                }
            }
        }
    }

    /// <summary>Periodic Hann window of the given length.</summary>
    public static float[] HannWindow(int length)
    {
        if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));
        var w = new float[length];
        for (int i = 0; i < length; i++)
            w[i] = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / length));
        return w;
    }

    /// <summary>
    /// Copies a windowed frame starting at <paramref name="start"/> (zero-padded outside the signal),
    /// runs the FFT and writes magnitudes of bins 0..N/2 into <paramref name="magnitudes"/>.
    /// </summary>
    public static void MagnitudeFrame(float[] signal, int start, float[] window, float[] re, float[] im, float[] magnitudes)
    {
        int n = window.Length;
        for (int i = 0; i < n; i++)
        {
            int idx = start + i;
            re[i] = idx >= 0 && idx < signal.Length ? signal[idx] * window[i] : 0f;
            im[i] = 0f;
        }
        Forward(re, im);
        int bins = n / 2 + 1;
        for (int k = 0; k < bins && k < magnitudes.Length; k++)
            magnitudes[k] = MathF.Sqrt(re[k] * re[k] + im[k] * im[k]);
    }
}
