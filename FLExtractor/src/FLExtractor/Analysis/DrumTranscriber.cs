namespace FLExtractor.Analysis;

public enum DrumClass { Kick = 0, Snare = 1, HiHat = 2 }

/// <summary>One detected drum hit, snapped to the 16th-note grid.</summary>
/// <param name="Step">16th-note index counted from the first downbeat (negative = pickup before it).</param>
/// <param name="Strength">Onset strength relative to a typical hit of its class (about 1 = typical).</param>
/// <param name="OnsetSeconds">Unquantized onset time in the source audio.</param>
public sealed record DrumHit(DrumClass Class, int Step, double Strength, double OnsetSeconds);

/// <summary>
/// Drum hits of a song on a bar grid. Bar <c>k</c> starts at <see cref="FirstDownbeatSeconds"/> + k * bar length.
/// </summary>
public sealed record DrumTranscription(double Bpm, double FirstDownbeatSeconds, IReadOnlyList<DrumHit> Hits)
{
    public const int StepsPerBar = 16;
    public double StepSeconds => 60.0 / Bpm / 4.0;
    public double BarSeconds => StepSeconds * StepsPerBar;
}

/// <summary>
/// Finds kick, snare and hi-hat hits in a drum recording (ideally a separated drum stem).
/// <para>
/// Per frequency band (kick: lows, snare: low-mids + crack, hi-hat: highs) a log-energy flux is
/// peak-picked; peaks are snapped to a 16th grid whose phase comes from the strongest onsets and
/// whose downbeat is where kicks fall on beat 1 and snares on beats 2 and 4. A snare or hi-hat that
/// coincides with a louder hit in a lower band must be clearly stronger to count, since kicks and
/// snares leak into the higher bands.
/// </para>
/// </summary>
public static class DrumTranscriber
{
    private const int FftSize = 2048;
    private const int Hop = 256;

    // Band edges (Hz) per class.
    private static readonly (double Lo, double Hi)[] Bands =
    [
        (35, 120),      // kick: body
        (160, 4500),    // snare: body + crack (kick leaks here, hence the coincidence rule)
        (7000, 16000),  // hi-hat / cymbals
    ];

    // Minimum normalized peak to count as a hit, per class.
    private static readonly double[] Thresholds = [0.30, 0.35, 0.30];

    // Snare/hat on a kick or snare step, when the song gives no clean hits to learn that drum's
    // spectrum from: counts only when this strong (1 = typical hit).
    private const double FallbackStrength = 1.6;

    public static DrumTranscription Transcribe(float[] mono, int sampleRate, double bpm)
    {
        ArgumentNullException.ThrowIfNull(mono);
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (bpm is < 20 or > 999) throw new ArgumentOutOfRangeException(nameof(bpm));

        var frameRate = (double)sampleRate / Hop;
        var flux = BandFlux(mono, sampleRate);              // [band][frame], normalized (typical hit ~ 1)
        var frames = flux[0].Length;
        if (frames < 8) return new DrumTranscription(bpm, 0, []);

        var step = 60.0 / bpm / 4.0;
        // Frame f describes the window centred at f * Hop + FftSize / 2.
        var frameOffset = FftSize / 2.0 / sampleRate;
        double TimeOf(int frame) => frame / frameRate + frameOffset;

        var peaks = new List<(DrumClass Class, double Time, double Strength)>();
        var peakFrames = new List<int>();
        for (var b = 0; b < Bands.Length; b++)
            foreach (var f in PickPeaks(flux[b], Thresholds[b], frameRate))
            {
                peaks.Add(((DrumClass)b, TimeOf(f), flux[b][f]));
                peakFrames.Add(f);
            }
        if (peaks.Count == 0) return new DrumTranscription(bpm, 0, []);

        var downbeat = FindFirstDownbeat(peaks, step, mono.Length / (double)sampleRate);

        // Snap to the grid; keep the strongest peak per (class, step).
        var byStep = new Dictionary<(DrumClass, int), (double Strength, double Time, int Frame)>();
        for (var i = 0; i < peaks.Count; i++)
        {
            var p = peaks[i];
            var s = (int)Math.Round((p.Time - downbeat) / step);
            var key = (p.Class, s);
            if (!byStep.TryGetValue(key, out var cur) || p.Strength > cur.Strength)
                byStep[key] = (p.Strength, p.Time, peakFrames[i]);
        }

        // Kicks leak into the snare band and snares into the hi-hat band: on steps with several band
        // peaks, decide from the onset spectrum which drums really play.
        var steps = byStep.GroupBy(kv => kv.Key.Item2).Select(g =>
        {
            var lowest = g.OrderBy(kv => kv.Key.Item1).First();
            return new CoincidenceResolver.Step(g.Key, lowest.Value.Frame,
                g.ToDictionary(kv => kv.Key.Item1, kv => kv.Value.Strength));
        }).ToList();
        var decided = CoincidenceResolver.Resolve(mono, sampleRate, Hop, steps, FallbackStrength);
        var accepted = byStep.Where(kv => decided.TryGetValue(kv.Key.Item2, out var set) && set.Contains(kv.Key.Item1))
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        var hits = accepted.Select(kv => new DrumHit(kv.Key.Item1, kv.Key.Item2, kv.Value.Strength, kv.Value.Time)).ToList();
        hits.Sort((a, b) => a.Step != b.Step ? a.Step.CompareTo(b.Step) : a.Class.CompareTo(b.Class));
        return new DrumTranscription(bpm, downbeat, hits);
    }

    /// <summary>
    /// 16th-grid phase from all onsets, then the bar phase: kicks on beat 1, snares on 2 and 4,
    /// ties broken towards the bar that starts at the song's first kick.
    /// </summary>
    internal static double FindFirstDownbeat(IReadOnlyList<(DrumClass Class, double Time, double Strength)> peaks,
        double step, double durationSeconds)
    {
        // 1) Grid phase in [0, step): maximize Gaussian-weighted closeness of onsets to grid points.
        var sigma = step * 0.12;
        var bestPhase = 0.0;
        var bestScore = double.NegativeInfinity;
        const int phaseSteps = 96;
        for (var i = 0; i < phaseSteps; i++)
        {
            var phase = step * i / phaseSteps;
            double score = 0;
            foreach (var p in peaks)
            {
                var d = (p.Time - phase) / step;
                d -= Math.Round(d);
                d *= step;
                score += Math.Min(p.Strength, 2) * Math.Exp(-0.5 * d * d / (sigma * sigma));
            }
            if (score > bestScore) { bestScore = score; bestPhase = phase; }
        }

        // 2) Bar phase: which of the 16 grid offsets is beat 1.
        var barScores = new double[16];
        foreach (var p in peaks)
        {
            var s = (int)Math.Round((p.Time - bestPhase) / step);
            var pos = ((s % 16) + 16) % 16;
            var w = Math.Min(p.Strength, 2);
            for (var off = 0; off < 16; off++)
            {
                var inBar = ((pos - off) % 16 + 16) % 16;
                barScores[off] += p.Class switch
                {
                    DrumClass.Kick => inBar switch { 0 => 1.0, 8 => 0.5, 4 or 12 => 0.2, _ => -0.1 } * w,
                    DrumClass.Snare => inBar switch { 4 or 12 => 1.0, 0 or 8 => -0.6, _ => 0 } * w,
                    _ => inBar % 2 == 0 ? 0.05 * w : 0,
                };
            }
        }
        var maxScore = barScores.Max();
        var candidates = Enumerable.Range(0, 16).Where(o => barScores[o] >= maxScore - Math.Abs(maxScore) * 0.05).ToList();

        var firstKick = peaks.Where(p => p.Class == DrumClass.Kick).Select(p => p.Time).DefaultIfEmpty(double.NaN).Min();
        var chosen = candidates[0];
        if (!double.IsNaN(firstKick) && candidates.Count > 1)
        {
            var kickStep = (int)Math.Round((firstKick - bestPhase) / step);
            chosen = candidates.OrderBy(o => ((kickStep - o) % 16 + 16) % 16).First();
        }
        else if (candidates.Count > 1)
        {
            chosen = candidates.OrderByDescending(o => barScores[o]).First();
        }

        // Earliest downbeat >= 0 on that bar phase.
        var bar = step * 16;
        var t = bestPhase + chosen * step;
        t -= Math.Floor(t / bar) * bar;
        if (t >= bar - 1e-9) t -= bar;
        return t < durationSeconds ? t : 0;
    }

    /// <summary>Per-band rectified log-energy flux, normalized so a typical strong hit is about 1.</summary>
    internal static float[][] BandFlux(float[] mono, int sampleRate)
    {
        var frames = mono.Length < FftSize ? 0 : 1 + (mono.Length - FftSize) / Hop;
        var bins = FftSize / 2 + 1;
        var energy = new float[Bands.Length][];
        for (var b = 0; b < Bands.Length; b++) energy[b] = new float[frames];

        var lo = new int[Bands.Length];
        var hi = new int[Bands.Length];
        for (var b = 0; b < Bands.Length; b++)
        {
            lo[b] = Math.Max(1, (int)Math.Round(Bands[b].Lo * FftSize / sampleRate));
            hi[b] = Math.Min(bins - 1, Math.Max(lo[b], (int)Math.Round(Bands[b].Hi * FftSize / sampleRate)));
        }

        var window = Fft.HannWindow(FftSize);
        var re = new float[FftSize];
        var im = new float[FftSize];
        var mag = new float[bins];
        for (var f = 0; f < frames; f++)
        {
            Fft.MagnitudeFrame(mono, f * Hop, window, re, im, mag);
            for (var b = 0; b < Bands.Length; b++)
            {
                double e = 0;
                for (var k = lo[b]; k <= hi[b]; k++) e += (double)mag[k] * mag[k];
                energy[b][f] = (float)e;
            }
        }

        var result = new float[Bands.Length][];
        for (var b = 0; b < Bands.Length; b++)
        {
            var e = energy[b];
            double mean = 0;
            foreach (var v in e) mean += v;
            mean = frames > 0 ? mean / frames : 0;
            var floor = Math.Max(mean * 1e-3, 1e-12);       // ~30 dB below the band's average level

            var log = new float[frames];
            for (var f = 0; f < frames; f++) log[f] = (float)Math.Log(1 + e[f] / floor);

            var flux = new float[frames];
            for (var f = 2; f < frames; f++)
            {
                var d = log[f] - Math.Max(log[f - 1] * 0.5f + log[f - 2] * 0.5f, 0);
                flux[f] = d > 0 ? d : 0;
            }

            // Normalize by the 98th percentile of the local maxima (a "typical strong hit").
            var maxima = new List<float>();
            for (var f = 1; f + 1 < frames; f++)
                if (flux[f] > 0 && flux[f] >= flux[f - 1] && flux[f] > flux[f + 1]) maxima.Add(flux[f]);
            var reference = 0f;
            if (maxima.Count > 0)
            {
                maxima.Sort();
                reference = maxima[(int)Math.Min(maxima.Count - 1, Math.Floor(maxima.Count * 0.98))];
            }
            // A band with almost no energy anywhere has nothing to detect.
            if (reference < 0.5f) reference = float.PositiveInfinity;
            for (var f = 0; f < frames; f++) flux[f] /= reference;
            result[b] = flux;
        }
        return result;
    }

    /// <summary>Local maxima (±25 ms) above the threshold and above the local average (±150 ms).</summary>
    internal static List<int> PickPeaks(float[] flux, double threshold, double frameRate)
    {
        var n = flux.Length;
        var near = Math.Max(1, (int)Math.Round(0.025 * frameRate));
        var wide = Math.Max(near + 1, (int)Math.Round(0.150 * frameRate));
        var prefix = new double[n + 1];
        for (var i = 0; i < n; i++) prefix[i + 1] = prefix[i] + flux[i];

        var peaks = new List<int>();
        var last = -near - 1;
        for (var f = 0; f < n; f++)
        {
            var v = flux[f];
            if (v < threshold) continue;
            var a = Math.Max(0, f - near);
            var b = Math.Min(n - 1, f + near);
            var isMax = true;
            for (var j = a; j <= b && isMax; j++)
                if (flux[j] > v || (flux[j] == v && j < f)) isMax = false;
            if (!isMax) continue;

            var wa = Math.Max(0, f - wide);
            var wb = Math.Min(n, f + wide + 1);
            var localMean = (prefix[wb] - prefix[wa]) / (wb - wa);
            if (v < localMean * 1.5 + 0.05) continue;
            if (f - last <= near) continue;
            peaks.Add(f);
            last = f;
        }
        return peaks;
    }
}
