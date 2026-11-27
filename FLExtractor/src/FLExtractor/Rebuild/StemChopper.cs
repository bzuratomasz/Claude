using FLExtractor.Analysis;
using FLExtractor.Audio;

namespace FLExtractor.Rebuild;

/// <summary>Unique samples cut from one stem (with their length in bars) and where each one plays (0-based FL bar).</summary>
public sealed record ChoppedStem(string StemName, int ChopBars, IReadOnlyList<string> SamplePaths,
    IReadOnlyList<int> SampleBars, IReadOnlyList<(int Sample, int FlBar)> Placements);

/// <summary>
/// Cuts a stem into bar-aligned chunks (vocal phrases, synth riffs, bass lines, FX) and keeps one
/// sample per group of chunks that sound the same, so a loop repeated 16 times in the song becomes
/// one sample placed 16 times. Placing every sample back where it came from rebuilds the stem.
/// </summary>
public static class StemChopper
{
    private const int Sr = 44100;
    private const int FftSize = 4096;               // ~11 Hz bins: tells notes apart down to the bass range
    private const int Hop = 1024;
    private const int BandCount = 104;              // semitone bands from 40 Hz to 16 kHz
    private const double MinHz = 40, MaxHz = 16000;
    private const double SilenceDb = -45;            // chunk RMS below the loudest chunk's -> skipped
    private const double LevelToleranceDb = 3.0;     // same-sounding chunks must also be this close in level
    private const int EdgeFade = 32;                 // samples; avoids clicks without audible dips

    public static ChoppedStem Chop(string stemName, float[] stereo, SongGrid grid, int chopBars,
        double similarity, string samplesDir)
    {
        if (chopBars < 1) throw new ArgumentOutOfRangeException(nameof(chopBars));
        var frames = stereo.Length / 2;
        var duration = frames / (double)Sr;
        var totalBars = grid.FlBarCount(duration);

        // Chunks start on song bars: a pickup bar on its own, then every chopBars bars.
        var spans = new List<(int FlBar, int Bars)>();
        if (grid.HasPickup) spans.Add((0, 1));
        for (var b = grid.PickupBars; b < totalBars; b += chopBars) spans.Add((b, chopBars));

        var mono = new float[frames];
        for (var i = 0; i < frames; i++) mono[i] = 0.5f * (stereo[2 * i] + stereo[2 * i + 1]);
        var spec = LogBandSpectrogram(mono);

        // Cut each chunk (silence-padded where it starts before the song or ends after it).
        var chunks = new List<(int FlBar, int Bars, float[] Audio, double Rms, float[] Features)>();
        foreach (var (flBar, bars) in spans)
        {
            var chunkFrames = (int)Math.Round(bars * grid.BarSeconds * Sr);
            var srcStart = (int)Math.Round((flBar * grid.BarSeconds - grid.ShiftSeconds) * Sr);
            var audio = new float[chunkFrames * 2];
            double sum = 0;
            for (var i = 0; i < chunkFrames; i++)
            {
                var s = srcStart + i;
                if (s < 0 || s >= frames) continue;
                audio[2 * i] = stereo[2 * s];
                audio[2 * i + 1] = stereo[2 * s + 1];
                sum += 0.5 * (audio[2 * i] * audio[2 * i] + audio[2 * i + 1] * audio[2 * i + 1]);
            }
            var rms = Math.Sqrt(sum / chunkFrames);
            chunks.Add((flBar, bars, audio, rms, Features(spec, srcStart, chunkFrames, bars * 16)));
        }

        var loudest = chunks.Count == 0 ? 0 : chunks.Max(c => c.Rms);
        var floor = Math.Max(loudest * Math.Pow(10, SilenceDb / 20), 1e-4);

        var groups = new List<(float[] Features, double Rms, float[] Audio, int Bars)>();
        var placements = new List<(int, int)>();
        foreach (var ch in chunks)
        {
            if (ch.Rms < floor) continue;
            var match = -1;
            var bestCorr = similarity;
            for (var g = 0; g < groups.Count; g++)
            {
                if (groups[g].Bars != ch.Bars) continue;
                if (Math.Abs(20 * Math.Log10(ch.Rms / groups[g].Rms)) > LevelToleranceDb) continue;
                var r = Correlation(ch.Features, groups[g].Features);
                if (r >= bestCorr) { bestCorr = r; match = g; }
            }
            if (match < 0)
            {
                groups.Add((ch.Features, ch.Rms, ch.Audio, ch.Bars));
                match = groups.Count - 1;
            }
            placements.Add((match, ch.FlBar));
        }

        var dir = Path.Combine(samplesDir, stemName);
        var paths = new List<string>();
        for (var g = 0; g < groups.Count; g++)
        {
            var audio = groups[g].Audio;
            var n = audio.Length / 2;
            for (var i = 0; i < EdgeFade && i < n; i++)
            {
                var gain = (float)i / EdgeFade;
                audio[2 * i] *= gain; audio[2 * i + 1] *= gain;
                audio[2 * (n - 1 - i)] *= gain; audio[2 * (n - 1 - i) + 1] *= gain;
            }
            var path = Path.Combine(dir, $"{stemName} {g + 1:00}.wav");
            AudioDecoder.WriteStereo44k(path, audio);
            paths.Add(path);
        }
        return new ChoppedStem(stemName, chopBars, paths, groups.Select(g => g.Bars).ToList(), placements);
    }

    /// <summary>Log energy in log-spaced bands, one row per hop.</summary>
    internal static float[][] LogBandSpectrogram(float[] mono)
    {
        var frames = mono.Length < FftSize ? 1 : 1 + (mono.Length - FftSize) / Hop;
        var bins = FftSize / 2 + 1;
        var edges = new int[BandCount + 1];
        for (var b = 0; b <= BandCount; b++)
        {
            var hz = MinHz * Math.Pow(MaxHz / MinHz, (double)b / BandCount);
            edges[b] = Math.Clamp((int)Math.Round(hz * FftSize / Sr), 1, bins - 1);
        }

        var window = Fft.HannWindow(FftSize);
        var re = new float[FftSize];
        var im = new float[FftSize];
        var mag = new float[bins];
        var result = new float[frames][];
        for (var f = 0; f < frames; f++)
        {
            Fft.MagnitudeFrame(mono, f * Hop, window, re, im, mag);
            var row = new float[BandCount];
            for (var b = 0; b < BandCount; b++)
            {
                double e = 0;
                var hi = Math.Max(edges[b], edges[b + 1] - 1);
                for (var k = edges[b]; k <= hi; k++) e += (double)mag[k] * mag[k];
                row[b] = (float)Math.Log10(e + 1e-6);
            }
            result[f] = row;
        }
        return result;
    }

    /// <summary>Band energies averaged into time slices (16ths) covering the chunk.</summary>
    internal static float[] Features(float[][] spec, int srcStart, int chunkFrames, int slices)
    {
        var feat = new float[slices * BandCount];
        var silent = (float)Math.Log10(1e-6);
        for (var s = 0; s < slices; s++)
        {
            var a = (srcStart + (long)chunkFrames * s / slices) / (double)Hop;
            var b = (srcStart + (long)chunkFrames * (s + 1) / slices) / (double)Hop;
            var fa = (int)Math.Floor(a);
            var fb = Math.Max(fa + 1, (int)Math.Ceiling(b));
            for (var band = 0; band < BandCount; band++)
            {
                double sum = 0;
                var n = 0;
                for (var f = fa; f < fb; f++)
                {
                    sum += f >= 0 && f < spec.Length ? spec[f][band] : silent;
                    n++;
                }
                feat[s * BandCount + band] = (float)(sum / n);
            }
            // Keep the spectral shape (which notes, which timbre), drop the slice's loudness:
            // the level is compared separately, and same-rhythm riffs must not match on rhythm alone.
            double mean = 0;
            for (var band = 0; band < BandCount; band++) mean += feat[s * BandCount + band];
            mean /= BandCount;
            for (var band = 0; band < BandCount; band++) feat[s * BandCount + band] -= (float)mean;
        }
        return feat;
    }

    internal static double Correlation(float[] a, float[] b)
    {
        double ma = 0, mb = 0;
        for (var i = 0; i < a.Length; i++) { ma += a[i]; mb += b[i]; }
        ma /= a.Length; mb /= b.Length;
        double num = 0, da = 0, db = 0;
        for (var i = 0; i < a.Length; i++)
        {
            var x = a[i] - ma; var y = b[i] - mb;
            num += x * y; da += x * x; db += y * y;
        }
        return da <= 0 || db <= 0 ? 0 : num / Math.Sqrt(da * db);
    }
}
