namespace FLExtractor.Analysis;

/// <summary>
/// Decides which drums really play on grid steps where more than one band has an onset.
/// <para>
/// Band peaks alone cannot tell a kick's click from a snare, or a snare's sizzle from a hi-hat.
/// So each drum gets a spectral fingerprint learned from the song itself: the onset spectrum of
/// its cleanest hits (kick: the kick hits with the least mid/high content; hi-hat: hats with no kick
/// or snare peak; snare: what remains of snare steps once the kick fingerprint is taken out, so a
/// snare's own sizzle belongs to the snare). On every coincident step the onset spectrum is split
/// into non-negative amounts of the fingerprints, and a drum counts when its amount is a fair share
/// of a typical hit of that drum.
/// </para>
/// </summary>
internal static class CoincidenceResolver
{
    private const int FftSize = 2048;
    private const int SpecBands = 24;
    private const double MinHz = 30, MaxHz = 16000;
    private const double KickTemplateMaxHz = 5000;   // a kick's own content above this is treated as noise
    private const double CleanestShare = 0.3;        // fraction of hits used to learn a fingerprint
    private const double PresenceRatio = 0.3;        // amount vs a typical hit needed to count
    private const int MinTemplateHits = 3;
    private const double SnareShare = 0.5;           // snare fingerprint averages more hits, so it carries the usual sizzle
    private const double SizzleOutlier = 4.0;         // hat-to-snare amount vs the usual one for a hat on a snare step

    public sealed record Step(int Index, int Frame, IReadOnlyDictionary<DrumClass, double> Peaks);

    /// <summary>Returns the classes accepted on each step.</summary>
    public static Dictionary<int, HashSet<DrumClass>> Resolve(float[] mono, int sampleRate, int hop,
        IReadOnlyList<Step> steps, double fallbackStrength)
    {
        var result = new Dictionary<int, HashSet<DrumClass>>();
        if (steps.Count == 0) return result;

        var edges = BandEdges(sampleRate);
        var spectra = steps.ToDictionary(s => s.Index, s => OnsetSpectrum(mono, s.Frame, hop, sampleRate, edges));

        // Per-band scale so quiet high bands weigh as much as loud low ones.
        var scale = new double[SpecBands];
        for (var b = 0; b < SpecBands; b++)
        {
            var vals = spectra.Values.Select(x => x[b]).Where(v => v > 0).Order().ToList();
            scale[b] = vals.Count > 0 ? Math.Max(vals[vals.Count / 2], 1e-12) : 1;
        }
        var y = spectra.ToDictionary(kv => kv.Key, kv => kv.Value.Select((v, b) => v / scale[b]).ToArray());

        var lowBands = BandsBelow(edges, sampleRate, 150);
        var highBands = BandsAbove(edges, sampleRate, 6000);
        var bodyBands = Enumerable.Range(0, SpecBands).Where(b =>
            edges[b] * (double)sampleRate / FftSize >= 120 && edges[b + 1] * (double)sampleRate / FftSize <= 1000 * 1.01).ToArray();
        double Share(double[] v, int[] bands) => bands.Sum(b => v[b]) / Math.Max(v.Sum(), 1e-12);

        // Kick fingerprint: kick hits with the least content outside the lows.
        var templates = new Dictionary<DrumClass, double[]>();
        var kickSteps = steps.Where(s => s.Peaks.ContainsKey(DrumClass.Kick)).ToList();
        var kickClean = Cleanest(kickSteps, s => Share(y[s.Index], lowBands));
        if (kickClean.Count >= MinTemplateHits)
        {
            var t = Mean(kickClean.Select(s => y[s.Index]));
            for (var b = 0; b < SpecBands; b++)
                if (edges[b] * (double)sampleRate / FftSize > KickTemplateMaxHz) t[b] = 0;
            templates[DrumClass.Kick] = Normalize(t);
        }

        // Hi-hat fingerprint: hat steps without a kick, the most top-heavy ones (a bright hat can
        // also peak in the snare band, so a snare peak does not rule a step out).
        var hatSolo = steps.Where(s => s.Peaks.ContainsKey(DrumClass.HiHat) && !s.Peaks.ContainsKey(DrumClass.Kick)).ToList();
        var hatClean = Cleanest(hatSolo, s => Share(y[s.Index], highBands));
        if (hatClean.Count >= MinTemplateHits) templates[DrumClass.HiHat] = Normalize(Mean(hatClean.Select(s => y[s.Index])));

        // Snare fingerprint: snare steps minus the kick, keeping the snare's whole spectrum. The
        // cleanest are those with the most body (120 Hz - 1 kHz) left, which a hat does not have.
        var snareSteps = steps.Where(s => s.Peaks.ContainsKey(DrumClass.Snare)).ToList();
        var residuals = snareSteps.Select(s => (Step: s, R: Residual(y[s.Index], templates.GetValueOrDefault(DrumClass.Kick)))).ToList();
        var snareClean = residuals
            .OrderByDescending(r => bodyBands.Sum(b => r.R[b]) / Math.Max(y[r.Step.Index].Sum(), 1e-12))
            .Take(Math.Max(MinTemplateHits, (int)(residuals.Count * SnareShare))).ToList();
        // Only a real snare leaves a residual worth learning from.
        if (snareClean.Count >= MinTemplateHits && snareClean.Average(r => r.R.Sum() / Math.Max(y[r.Step.Index].Sum(), 1e-12)) > 0.25)
            templates[DrumClass.Snare] = Normalize(Mean(snareClean.Select(r => r.R)));

        var classes = templates.Keys.Order().ToArray();
        var typical = new Dictionary<DrumClass, double>();
        foreach (var c in classes)
        {
            var source = c switch
            {
                DrumClass.Kick => kickClean.Select(s => y[s.Index]),
                DrumClass.HiHat => hatClean.Select(s => y[s.Index]),
                _ => snareClean.Select(r => r.R),
            };
            var acts = source.Select(v => Dot(v, templates[c])).Order().ToList();
            typical[c] = Math.Max(acts[acts.Count / 2], 1e-12);
        }

        // Amounts of each fingerprint on every coincident step.
        var amountsByStep = new Dictionary<int, Dictionary<DrumClass, double>>();
        foreach (var s in steps.Where(s => s.Peaks.Count > 1))
        {
            var candidates = classes.Where(c => s.Peaks.ContainsKey(c) || c == DrumClass.Kick).ToArray();
            var amounts = Nnls(y[s.Index], candidates.Select(c => templates[c]).ToArray());
            amountsByStep[s.Index] = candidates.Select((c, i) => (c, a: amounts[i])).ToDictionary(t => t.c, t => t.a);
        }
        bool Present(Dictionary<DrumClass, double> a, DrumClass c) =>
            a.TryGetValue(c, out var v) && v >= PresenceRatio * typical[c];

        // A snare's sizzle varies from hit to hit in the hi-hat band. On snare steps a hat counts
        // only when the hat-to-snare amount stands out from what this song's snares usually carry.
        var sizzle = amountsByStep.Values.Where(a => Present(a, DrumClass.Snare) && a.ContainsKey(DrumClass.HiHat))
            .Select(a => a[DrumClass.HiHat] / a[DrumClass.Snare]).Order().ToList();
        var usualSizzle = sizzle.Count >= MinTemplateHits ? sizzle[sizzle.Count / 2] : 0;

        foreach (var s in steps)
        {
            var accepted = new HashSet<DrumClass>();
            if (s.Peaks.Count == 1)
            {
                accepted.Add(s.Peaks.Keys.First());
                result[s.Index] = accepted;
                continue;
            }
            if (s.Peaks.ContainsKey(DrumClass.Kick)) accepted.Add(DrumClass.Kick);   // the low band does not lie

            var a = amountsByStep[s.Index];
            foreach (var c in a.Keys)
            {
                if (!Present(a, c)) continue;
                if (c == DrumClass.HiHat && Present(a, DrumClass.Snare)
                    && a[c] / a[DrumClass.Snare] < usualSizzle * SizzleOutlier) continue;
                accepted.Add(c);
            }

            // Drums without a fingerprint: fall back to a plain strength rule.
            foreach (var (c, strength) in s.Peaks)
                if (!templates.ContainsKey(c) && (strength >= fallbackStrength || !s.Peaks.Keys.Any(o => o < c)))
                    accepted.Add(c);
            accepted.IntersectWith(s.Peaks.Keys);
            result[s.Index] = accepted;
        }
        return result;
    }

    private static List<Step> Cleanest(List<Step> steps, Func<Step, double> purity) =>
        steps.OrderByDescending(purity).Take(Math.Max(MinTemplateHits, (int)Math.Ceiling(steps.Count * CleanestShare)))
            .Take(steps.Count).ToList();

    private static double[] Residual(double[] v, double[]? template)
    {
        if (template is null) return (double[])v.Clone();
        // Largest amount of the template that fits under v in the bands where the template dominates.
        var a = double.MaxValue;
        for (var b = 0; b < v.Length; b++)
            if (template[b] > 0.2) a = Math.Min(a, v[b] / template[b]);
        if (a == double.MaxValue) a = 0;
        return v.Select((x, b) => Math.Max(0, x - a * template[b])).ToArray();
    }

    /// <summary>Non-negative least squares for up to a handful of templates: tries every subset.</summary>
    internal static double[] Nnls(double[] y, double[][] templates)
    {
        var n = templates.Length;
        var best = new double[n];
        var bestErr = Dot(y, y);
        for (var mask = 1; mask < 1 << n; mask++)
        {
            var idx = Enumerable.Range(0, n).Where(i => (mask & (1 << i)) != 0).ToArray();
            var k = idx.Length;
            var a = new double[k, k];
            var rhs = new double[k];
            for (var i = 0; i < k; i++)
            {
                rhs[i] = Dot(templates[idx[i]], y);
                for (var j = 0; j < k; j++) a[i, j] = Dot(templates[idx[i]], templates[idx[j]]);
            }
            var x = Solve(a, rhs);
            if (x is null || x.Any(v => v < 0)) continue;
            var fit = new double[y.Length];
            for (var i = 0; i < k; i++)
                for (var b = 0; b < y.Length; b++) fit[b] += x[i] * templates[idx[i]][b];
            double err = 0;
            for (var b = 0; b < y.Length; b++) err += (y[b] - fit[b]) * (y[b] - fit[b]);
            if (err < bestErr)
            {
                bestErr = err;
                best = new double[n];
                for (var i = 0; i < k; i++) best[idx[i]] = x[i];
            }
        }
        return best;
    }

    private static double[]? Solve(double[,] a, double[] b)
    {
        var n = b.Length;
        var m = (double[,])a.Clone();
        var x = (double[])b.Clone();
        for (var c = 0; c < n; c++)
        {
            var p = c;
            for (var r = c + 1; r < n; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[p, c])) p = r;
            if (Math.Abs(m[p, c]) < 1e-12) return null;
            if (p != c)
            {
                for (var k = 0; k < n; k++) (m[c, k], m[p, k]) = (m[p, k], m[c, k]);
                (x[c], x[p]) = (x[p], x[c]);
            }
            for (var r = 0; r < n; r++)
            {
                if (r == c) continue;
                var f = m[r, c] / m[c, c];
                for (var k = 0; k < n; k++) m[r, k] -= f * m[c, k];
                x[r] -= f * x[c];
            }
        }
        for (var i = 0; i < n; i++) x[i] /= m[i, i];
        return x;
    }

    private static double Dot(double[] a, double[] b)
    {
        double s = 0;
        for (var i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    private static double[] Mean(IEnumerable<double[]> vs)
    {
        var list = vs.ToList();
        var m = new double[SpecBands];
        foreach (var v in list)
        {
            var norm = Math.Sqrt(Dot(v, v));
            if (norm <= 0) continue;
            for (var b = 0; b < SpecBands; b++) m[b] += v[b] / norm;
        }
        return m;
    }

    private static double[] Normalize(double[] v)
    {
        var norm = Math.Sqrt(Dot(v, v));
        return norm > 0 ? v.Select(x => x / norm).ToArray() : v;
    }

    private static int[] BandEdges(int sampleRate)
    {
        var bins = FftSize / 2 + 1;
        var e = new int[SpecBands + 1];
        for (var b = 0; b <= SpecBands; b++)
            e[b] = Math.Clamp((int)Math.Round(MinHz * Math.Pow(MaxHz / MinHz, (double)b / SpecBands) * FftSize / sampleRate), 1, bins - 1);
        return e;
    }

    private static int[] BandsBelow(int[] edges, int sr, double hz) =>
        Enumerable.Range(0, SpecBands).Where(b => edges[b + 1] * (double)sr / FftSize <= hz * 1.01).DefaultIfEmpty(0).ToArray();

    private static int[] BandsAbove(int[] edges, int sr, double hz) =>
        Enumerable.Range(0, SpecBands).Where(b => edges[b] * (double)sr / FftSize >= hz * 0.99).DefaultIfEmpty(SpecBands - 1).ToArray();

    /// <summary>Rise in band power at an onset: the peak just after it minus the level just before.</summary>
    private static double[] OnsetSpectrum(float[] mono, int frame, int hop, int sampleRate, int[] edges)
    {
        var near = Math.Max(1, (int)Math.Round(0.02 * sampleRate / hop));
        var before = BandPower(mono, (frame - FftSize / hop) * hop, edges);   // a whole window earlier: no overlap
        var after = new double[SpecBands];
        for (var f = frame; f <= frame + near; f++)
        {
            var p = BandPower(mono, f * hop, edges);
            for (var b = 0; b < SpecBands; b++) after[b] = Math.Max(after[b], p[b]);
        }
        return after.Select((a, b) => Math.Max(0, a - before[b])).ToArray();
    }

    [ThreadStatic] private static float[]? _window, _re, _im, _mag;

    private static double[] BandPower(float[] mono, int start, int[] edges)
    {
        _window ??= Fft.HannWindow(FftSize);
        _re ??= new float[FftSize];
        _im ??= new float[FftSize];
        _mag ??= new float[FftSize / 2 + 1];
        Fft.MagnitudeFrame(mono, start, _window, _re, _im, _mag);
        var p = new double[SpecBands];
        for (var b = 0; b < SpecBands; b++)
        {
            var hi = Math.Max(edges[b], edges[b + 1] - 1);
            for (var k = edges[b]; k <= hi; k++) p[b] += (double)_mag[k] * _mag[k];
        }
        return p;
    }
}
