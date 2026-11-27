using FLExtractor.Analysis;
using FLExtractor.Flp;
using FLExtractor.Rebuild;

namespace FLExtractor.Tests;

public class RebuildTests
{
    private const int Sr = 44100;

    // Basic bar: four-on-the-floor kick, snare on 2 and 4, off-beat hats.
    private static readonly int[] Kicks = [0, 4, 8, 12];
    private static readonly int[] Snares = [4, 12];
    private static readonly int[] Hats = [2, 6, 10, 14];

    /// <summary>Synthetic drum track (mono). Every 4th bar has an extra kick on step 14.</summary>
    internal static float[] DrumTrack(double bpm, int bars, double leadIn, int[]? hats = null)
    {
        hats ??= Hats;
        var step = 60.0 / bpm / 4;
        var total = (int)((leadIn + bars * 16 * step + 1) * Sr);
        var x = new float[total];
        var rng = new Random(1);
        for (var b = 0; b < bars; b++)
        {
            var kicks = b % 4 == 3 ? Kicks.Append(14) : Kicks;
            foreach (var s in kicks) Add(x, Kick(), leadIn + (b * 16 + s) * step);
            foreach (var s in Snares) Add(x, Snare(rng), leadIn + (b * 16 + s) * step);
            foreach (var s in hats) Add(x, Hat(rng), leadIn + (b * 16 + s) * step);
        }
        return x;
    }

    private static void Add(float[] x, float[] hit, double at)
    {
        var start = (int)(at * Sr);
        for (var i = 0; i < hit.Length && start + i < x.Length; i++) x[start + i] += hit[i];
    }

    private static float[] Kick()
    {
        var n = (int)(0.35 * Sr);
        var y = new float[n];
        double phase = 0;
        for (var i = 0; i < n; i++)
        {
            var t = (double)i / Sr;
            var f = 45 + 80 * Math.Exp(-t * 30);
            phase += 2 * Math.PI * f / Sr;
            y[i] = (float)(0.8 * Math.Sin(phase) * Math.Exp(-t * 9));
        }
        return y;
    }

    private static float[] Snare(Random rng)
    {
        var n = (int)(0.2 * Sr);
        var y = new float[n];
        float prev = 0;
        for (var i = 0; i < n; i++)
        {
            var t = (double)i / Sr;
            var noise = (float)(rng.NextDouble() * 2 - 1);
            var bp = noise - prev;            // crude high-pass so the noise sits above the kick
            prev = noise;
            y[i] = (float)((0.35 * Math.Sin(2 * Math.PI * 190 * t) + 0.25 * bp) * Math.Exp(-t * 22));
        }
        return y;
    }

    private static float[] Hat(Random rng)
    {
        var n = (int)(0.05 * Sr);
        var y = new float[n];
        float p1 = 0, p2 = 0;
        for (var i = 0; i < n; i++)
        {
            var t = (double)i / Sr;
            var noise = (float)(rng.NextDouble() * 2 - 1);
            var hp = noise - 2 * p1 + p2;     // second difference: strong high-pass
            p2 = p1; p1 = noise;
            y[i] = (float)(0.12 * hp * Math.Exp(-t * 80));
        }
        return y;
    }

    private static float[] Stereo(float[] mono)
    {
        var s = new float[mono.Length * 2];
        for (var i = 0; i < mono.Length; i++) s[2 * i] = s[2 * i + 1] = mono[i];
        return s;
    }

    [Fact]
    public void Transcriber_finds_downbeat_and_pattern()
    {
        const double bpm = 128, leadIn = 0.3;
        var tr = DrumTranscriber.Transcribe(DrumTrack(bpm, bars: 16, leadIn), Sr, bpm);

        Assert.InRange(tr.FirstDownbeatSeconds, leadIn - 0.02, leadIn + 0.02);
        var got = tr.Hits.Select(h => (h.Class, h.Step)).ToHashSet();
        var expected = new HashSet<(DrumClass, int)>();
        for (var b = 0; b < 16; b++)
        {
            foreach (var s in b % 4 == 3 ? Kicks.Append(14) : Kicks) expected.Add((DrumClass.Kick, b * 16 + s));
            foreach (var s in Snares) expected.Add((DrumClass.Snare, b * 16 + s));
            foreach (var s in Hats) expected.Add((DrumClass.HiHat, b * 16 + s));
        }
        var missing = expected.Except(got).ToList();
        var extra = got.Except(expected).ToList();
        Assert.True(missing.Count <= expected.Count / 20, $"missing {missing.Count}: {string.Join(", ", missing.Take(10))}");
        Assert.True(extra.Count <= expected.Count / 20, $"extra {extra.Count}: {string.Join(", ", extra.Take(10))}");
    }

    [Fact]
    public void Transcriber_keeps_hats_that_land_on_kicks()
    {
        const double bpm = 126, leadIn = 0.1;
        int[] eighths = [0, 2, 4, 6, 8, 10, 12, 14];
        var tr = DrumTranscriber.Transcribe(DrumTrack(bpm, bars: 12, leadIn, eighths), Sr, bpm);

        var hats = tr.Hits.Where(h => h.Class == DrumClass.HiHat).Select(h => h.Step).ToHashSet();
        // Hats on snare steps are not expected: there a hat and the snare's own sizzle cannot be told apart.
        var expected = Enumerable.Range(0, 12).SelectMany(b => eighths.Except(Snares).Select(s => b * 16 + s)).ToHashSet();
        var missing = expected.Except(hats).Count();
        Assert.True(missing <= 3, $"{missing} of {expected.Count} hats missing: " +
            string.Join(",", expected.Except(hats).Take(12)));
        var snares = tr.Hits.Where(h => h.Class == DrumClass.Snare).Select(h => h.Step % 16).ToHashSet();
        Assert.Equal([4, 12], snares.Order());
    }

    [Fact]
    public void Drum_kit_has_three_one_shots_and_bar_patterns()
    {
        const double bpm = 124, leadIn = 0.25;
        var mono = DrumTrack(bpm, bars: 8, leadIn);
        var tr = DrumTranscriber.Transcribe(mono, Sr, bpm);
        var grid = new SongGrid(bpm, tr.FirstDownbeatSeconds);
        var dir = Path.Combine(Path.GetTempPath(), "flx-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var kit = DrumKitBuilder.Build(Stereo(mono), tr, grid, dir);

            Assert.Equal(3, kit.OneShots.Count);
            Assert.All(kit.OneShots, o => Assert.True(File.Exists(o.Path)));
            string Describe(DrumBarPattern p) => string.Join(" | ", p.Steps.Select(kv =>
                kv.Key + ":" + string.Join(",", Enumerable.Range(0, 16).Where(i => kv.Value[i] > 0))));
            // Plain bar + bar with the extra kick; a stray hat on a snare step (snare sizzle) may add one or two.
            var info = string.Join(" // ", kit.Patterns.Select(Describe)) + " // placements " + string.Join(",", kit.Placements);
            Assert.True(kit.Patterns.Count is >= 2 and <= 4, info);
            Assert.Equal(8, kit.Placements.Count);
            Assert.True(grid.HasPickup);
            Assert.Equal(Enumerable.Range(1, 8), kit.Placements.Select(p => p.Bar));   // song bar 0 -> FL bar 2
            // Kick and snare lanes are exact in every bar: the extra kick only in bars 4 and 8.
            for (var b = 0; b < 8; b++)
            {
                var pat = kit.Patterns[kit.Placements[b].Pattern];
                int[] expectedKicks = b % 4 == 3 ? [.. Kicks, 14] : Kicks;
                Assert.Equal(expectedKicks, Enumerable.Range(0, 16).Where(i => pat.Steps[DrumClass.Kick][i] > 0));
                Assert.Equal(Snares, Enumerable.Range(0, 16).Where(i => pat.Steps[DrumClass.Snare][i] > 0));
                Assert.Superset(Hats.ToHashSet(), Enumerable.Range(0, 16).Where(i => pat.Steps[DrumClass.HiHat][i] > 0).ToHashSet());
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Chopper_shares_one_sample_per_repeated_riff()
    {
        const double bpm = 120;   // 2 s per bar
        var grid = new SongGrid(bpm, 0);
        double[] riffA = [220, 277.18, 329.63, 440];
        double[] riffB = [196, 246.94, 293.66, 392];
        // A A A A B B (2-bar riffs), then 2 bars of silence.
        var riffs = new[] { riffA, riffA, riffA, riffA, riffB, riffB };
        var bar = 2.0;
        var mono = new float[(int)((riffs.Length * 2 + 2) * bar * Sr)];
        for (var r = 0; r < riffs.Length; r++)
            for (var note = 0; note < 8; note++)
            {
                var f = riffs[r][note % 4];
                var start = (int)((r * 2 * bar + note * bar / 4) * Sr);
                for (var i = 0; i < bar / 4 * Sr; i++)
                {
                    var t = (double)i / Sr;
                    mono[start + i] += (float)(0.3 * Math.Sin(2 * Math.PI * f * t) * Math.Exp(-t * 3));
                }
            }

        var dir = Path.Combine(Path.GetTempPath(), "flx-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var c = StemChopper.Chop("Other", Stereo(mono), grid, chopBars: 2, similarity: 0.92, dir);
            Assert.Equal(2, c.SamplePaths.Count);
            Assert.Equal([(0, 0), (0, 2), (0, 4), (0, 6), (1, 8), (1, 10)], c.Placements);

            var never = StemChopper.Chop("Other2", Stereo(mono), grid, chopBars: 2, similarity: 1.0, dir);
            Assert.Equal(6, never.SamplePaths.Count);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Chopper_cuts_on_song_bars_after_a_pickup()
    {
        // 120 BPM (2 s bars), downbeat at 0.5 s with an audible pickup, then riff A x2 (2-bar riffs).
        var grid = new SongGrid(120, 0.5);
        var mono = new float[(int)((0.5 + 8) * Sr)];
        for (var i = 0; i < (int)(0.5 * Sr); i++) mono[i] = (float)(0.2 * Math.Sin(2 * Math.PI * 330 * i / Sr));
        for (var r = 0; r < 2; r++)
            for (var note = 0; note < 8; note++)
            {
                var start = (int)((0.5 + r * 4 + note * 0.5) * Sr);
                var f = new[] { 220.0, 261.63, 329.63, 392.0 }[note % 4] * (note < 4 ? 1 : 1.5);
                for (var i = 0; i < 0.5 * Sr; i++)
                    mono[start + i] += (float)(0.3 * Math.Sin(2 * Math.PI * f * i / Sr) * Math.Exp(-3.0 * i / Sr));
            }
        var dir = Path.Combine(Path.GetTempPath(), "flx-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var c = StemChopper.Chop("Other", Stereo(mono), grid, chopBars: 2, similarity: 0.92, dir);
            Assert.Equal([1, 2], c.SampleBars);                    // pickup bar alone, then one 2-bar riff
            Assert.Equal([(0, 0), (1, 1), (1, 3)], c.Placements);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Song_grid_shifts_pickup_into_first_bar()
    {
        var g = new SongGrid(120, 0.5);          // 2 s bars, downbeat at 0.5 s
        Assert.True(g.HasPickup);
        Assert.Equal(1.5, g.ShiftSeconds, 6);
        Assert.Equal(1, g.ToFlBar(0));
        Assert.Equal(0, g.ToFlBar(-1));
        Assert.Equal(3, g.FlBarCount(4.0));      // 1.5 + 4 = 5.5 s -> 3 bars

        var none = new SongGrid(120, 0.001);
        Assert.False(none.HasPickup);
        Assert.Equal(0, none.ToFlBar(0));

        var silentLeadIn = new SongGrid(120, 0.5, AudibleLeadIn: false);   // silence is dropped, not padded
        Assert.False(silentLeadIn.HasPickup);
        Assert.Equal(-0.5, silentLeadIn.ShiftSeconds, 6);
        Assert.Equal(2, silentLeadIn.FlBarCount(4.0));
    }

    [Fact]
    public void Serializer_writes_sampler_channels_patterns_and_pattern_clips()
    {
        var p = new FlpProject { Tempo = 128 };
        p.Channels.Add(new FlpAudioChannel("Kick", @"C:\k.wav", 0xFF0000, 1, FlpChannelKind.Sampler));
        p.Channels.Add(new FlpAudioChannel("Vox 01", @"C:\v.wav", 0x00FF00, 2));
        var pat = new FlpPattern { Name = "Drums 1" };
        pat.Notes.Add(new FlpNote(0, 0, 24, 100));
        pat.Notes.Add(new FlpNote(0, 96, 24, 90));
        p.Patterns.Add(pat);
        p.Playlist.Add(FlpPlaylistItem.ForPattern(0, 0, 384, 384));
        p.Playlist.Add(new FlpPlaylistItem(1, 1, 0, 768));

        var file = FlpSerializer.Serialize(p);
        var events = FlpSerializerTests.ReadEvents(file, out _, out _);

        Assert.Equal([0, 4], events.Where(e => e.Id == 21).Select(e => (int)e.Value[0]));     // sampler, audio clip
        var notes = events.Single(e => e.Id == 224).Value;
        Assert.Equal(48, notes.Length);
        Assert.Equal(96u, BitConverter.ToUInt32(notes, 24));
        Assert.Equal(60, BitConverter.ToUInt16(notes, 12));       // key C5
        Assert.Equal(90, notes[24 + 21]);                         // velocity
        Assert.Equal(2, events.Count(e => e.Id == 65));           // pattern 1 announced twice (notes, name)

        var pl = events.Single(e => e.Id == 233).Value;
        Assert.Equal(1, BitConverter.ToUInt16(pl, 6));            // audio clip (channel 1) at tick 0 first
        Assert.Equal(20481, BitConverter.ToUInt16(pl, 32 + 6));   // pattern 1
        Assert.Equal(499, BitConverter.ToUInt16(pl, 32 + 12));    // track 1
    }

    [Fact]
    public void Serializer_rejects_sampler_on_playlist()
    {
        var p = new FlpProject();
        p.Channels.Add(new FlpAudioChannel("Kick", @"C:\k.wav", 0, 1, FlpChannelKind.Sampler));
        p.Playlist.Add(new FlpPlaylistItem(0, 0, 0, 96));
        Assert.Throws<InvalidOperationException>(() => FlpSerializer.Serialize(p));
    }
}
