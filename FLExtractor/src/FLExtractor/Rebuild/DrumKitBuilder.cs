using FLExtractor.Analysis;
using FLExtractor.Audio;

namespace FLExtractor.Rebuild;

/// <summary>A one-shot sample cut from the song.</summary>
public sealed record OneShot(DrumClass Class, string Path, double SourceSeconds);

/// <summary>One bar of drum hits: per class, the 16 steps' velocities (0 = no hit).</summary>
public sealed class DrumBarPattern
{
    public required string Name { get; init; }
    public Dictionary<DrumClass, byte[]> Steps { get; } = [];
    public int HitCount => Steps.Values.Sum(v => v.Count(x => x > 0));
}

public sealed record DrumKit(IReadOnlyList<OneShot> OneShots, IReadOnlyList<DrumBarPattern> Patterns,
    IReadOnlyList<(int Pattern, int Bar)> Placements);

/// <summary>
/// Cuts a kick, snare and hi-hat one-shot out of the drum audio and turns the transcription into
/// one-bar patterns (identical bars share a pattern), placed bar by bar on the song grid.
/// </summary>
public static class DrumKitBuilder
{
    private const int Sr = 44100;

    // Longest slice per class (seconds); slices also stop before the next hit.
    private static readonly double[] MaxLength = [0.60, 0.45, 0.30];
    private static readonly double[] MinLength = [0.15, 0.10, 0.05];

    public static DrumKit Build(float[] stereo, DrumTranscription tr, SongGrid grid, string samplesDir)
    {
        var oneShots = new List<OneShot>();
        foreach (var cls in Enum.GetValues<DrumClass>())
        {
            var best = PickHit(tr, cls);
            if (best is null) continue;
            var slice = Slice(stereo, best.OnsetSeconds, SliceLength(tr, best));
            if (slice is null) continue;
            var path = System.IO.Path.Combine(samplesDir, Label(cls) + ".wav");
            AudioDecoder.WriteStereo44k(path, slice);
            oneShots.Add(new OneShot(cls, path, best.OnsetSeconds));
        }

        var (patterns, placements) = BuildPatterns(tr, grid, oneShots.Select(o => o.Class).ToHashSet());
        return new DrumKit(oneShots, patterns, placements);
    }

    public static string Label(DrumClass cls) => cls switch
    {
        DrumClass.Kick => "Kick",
        DrumClass.Snare => "Snare",
        _ => "HiHat",
    };

    /// <summary>
    /// The strongest typical hit (not an outlier) with nothing else on its step and no hit right after it.
    /// </summary>
    internal static DrumHit? PickHit(DrumTranscription tr, DrumClass cls)
    {
        var mine = tr.Hits.Where(h => h.Class == cls).ToList();
        if (mine.Count == 0) return null;
        var steps = tr.Hits.GroupBy(h => h.Step).ToDictionary(g => g.Key, g => g.Count());

        bool Isolated(DrumHit h) =>
            steps[h.Step] == 1 && !steps.ContainsKey(h.Step + 1);

        var pool = mine.Where(Isolated).ToList();
        if (pool.Count == 0) pool = mine.Where(h => steps[h.Step] == 1).ToList();
        if (pool.Count == 0) pool = mine;
        // Prefer hits near the typical strength: the loudest ones are often crashes or fills.
        return pool.OrderBy(h => Math.Abs(h.Strength - 1.0)).First();
    }

    private static double SliceLength(DrumTranscription tr, DrumHit hit)
    {
        var next = tr.Hits.Where(h => h.OnsetSeconds > hit.OnsetSeconds + 0.02)
            .Select(h => h.OnsetSeconds).DefaultIfEmpty(double.MaxValue).Min();
        var c = (int)hit.Class;
        return Math.Clamp(next - hit.OnsetSeconds - 0.01, MinLength[c], MaxLength[c]);
    }

    /// <summary>Cuts from the refined attack, fades in 1 ms / out 15 ms, normalizes to -1 dBFS.</summary>
    internal static float[]? Slice(float[] stereo, double onsetSeconds, double lengthSeconds)
    {
        var frames = stereo.Length / 2;
        var start = FindAttack(stereo, onsetSeconds);
        var len = (int)(lengthSeconds * Sr);
        if (start >= frames || len <= 0) return null;
        len = Math.Min(len, frames - start);

        var outBuf = new float[len * 2];
        Array.Copy(stereo, start * 2, outBuf, 0, len * 2);

        var fadeIn = Math.Min(len, Sr / 1000);
        var fadeOut = Math.Min(len, (int)(0.015 * Sr));
        for (var i = 0; i < len; i++)
        {
            var g = 1f;
            if (i < fadeIn) g *= (float)i / fadeIn;
            if (i >= len - fadeOut) g *= (float)(len - i) / fadeOut;
            outBuf[2 * i] *= g;
            outBuf[2 * i + 1] *= g;
        }

        var peak = 0f;
        foreach (var s in outBuf) peak = Math.Max(peak, Math.Abs(s));
        if (peak < 1e-4f) return null;
        var gain = 0.891f / peak;
        for (var i = 0; i < outBuf.Length; i++) outBuf[i] *= gain;
        return outBuf;
    }

    /// <summary>
    /// Spectral onsets are only frame-accurate: look ±40 ms around them for the amplitude peak and
    /// walk back to where the envelope was still under 10% of it.
    /// </summary>
    internal static int FindAttack(float[] stereo, double onsetSeconds)
    {
        var frames = stereo.Length / 2;
        var center = (int)(onsetSeconds * Sr);
        var a = Math.Clamp(center - (int)(0.040 * Sr), 0, frames - 1);
        var b = Math.Clamp(center + (int)(0.040 * Sr), 0, frames - 1);
        float Env(int i) => Math.Max(Math.Abs(stereo[2 * i]), Math.Abs(stereo[2 * i + 1]));

        var peakIdx = a;
        for (var i = a; i <= b; i++) if (Env(i) > Env(peakIdx)) peakIdx = i;
        var threshold = Env(peakIdx) * 0.1f;

        var j = peakIdx;
        var quietRun = 0;
        while (j > a && quietRun < 32)       // need ~0.7 ms of quiet in a row, not one zero-crossing
        {
            j--;
            quietRun = Env(j) < threshold ? quietRun + 1 : 0;
        }
        return Math.Max(0, j + quietRun - Sr / 2000);    // back off 0.5 ms before the rise
    }

    internal static (List<DrumBarPattern>, List<(int, int)>) BuildPatterns(DrumTranscription tr, SongGrid grid,
        IReadOnlySet<DrumClass> available)
    {
        // Strengths per bar per class per step.
        var bars = new SortedDictionary<int, Dictionary<DrumClass, double[]>>();
        foreach (var h in tr.Hits)
        {
            if (!available.Contains(h.Class)) continue;
            var bar = (int)Math.Floor(h.Step / 16.0);
            var flBar = grid.ToFlBar(bar);
            if (flBar < 0) continue;
            if (!bars.TryGetValue(flBar, out var perClass)) bars[flBar] = perClass = [];
            if (!perClass.TryGetValue(h.Class, out var steps)) perClass[h.Class] = steps = new double[16];
            var s = h.Step - bar * 16;
            steps[s] = Math.Max(steps[s], h.Strength);
        }

        var patterns = new List<DrumBarPattern>();
        var signatures = new List<HashSet<(DrumClass, int)>>();
        var velocities = new List<Dictionary<(DrumClass, int), List<double>>>();
        var placements = new List<(int, int)>();

        foreach (var (flBar, perClass) in bars)
        {
            var sig = perClass.SelectMany(kv => Enumerable.Range(0, 16).Where(i => kv.Value[i] > 0).Select(i => (kv.Key, i)))
                .ToHashSet();
            if (sig.Count == 0) continue;

            // Exact match only: a one-hit difference is often a real fill, and the rebuild should stay faithful.
            var match = signatures.FindIndex(s => s.SetEquals(sig));
            if (match < 0)
            {
                signatures.Add(sig);
                velocities.Add([]);
                match = signatures.Count - 1;
            }
            foreach (var (cls, i) in sig)
            {
                if (!velocities[match].TryGetValue((cls, i), out var list)) velocities[match][(cls, i)] = list = [];
                list.Add(perClass[cls][i]);
            }
            placements.Add((match, flBar));
        }

        for (var p = 0; p < signatures.Count; p++)
        {
            var pat = new DrumBarPattern { Name = $"Drums {p + 1}" };
            foreach (var (cls, i) in signatures[p])
            {
                if (!pat.Steps.TryGetValue(cls, out var steps)) pat.Steps[cls] = steps = new byte[16];
                var vals = velocities[p][(cls, i)].Order().ToList();
                steps[i] = ToVelocity(vals[vals.Count / 2]);
            }
            patterns.Add(pat);
        }
        return (patterns, placements);
    }

    /// <summary>Strength (1 = typical hit) to FL velocity (100 = default).</summary>
    internal static byte ToVelocity(double strength) =>
        (byte)Math.Clamp(Math.Round(100 * Math.Sqrt(Math.Max(strength, 0))), 25, 127);
}
