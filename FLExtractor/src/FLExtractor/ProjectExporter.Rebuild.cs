using System.Globalization;
using System.Text;
using FLExtractor.Analysis;
using FLExtractor.Audio;
using FLExtractor.Flp;
using FLExtractor.Rebuild;

namespace FLExtractor;

/// <summary>Rebuild mode: the song re-assembled from samples cut out of it.</summary>
public sealed partial class ProjectExporter
{
    private static readonly uint[] DrumColors = [0xF5A524, 0xF27B35, 0xF5D76E];

    private sealed record RebuildResult(SongGrid Grid, DrumKit Kit, bool DrumsPlaced, string? DrumStem,
        IReadOnlyList<ChoppedStem> Chopped);

    /// <summary>Drum one-shots + patterns from the drum stem, unique bar-aligned samples from every other stem.</summary>
    private RebuildResult Rebuild(string projectDir, double bpm, string mixWav, IReadOnlyList<string> stems)
    {
        var samplesDir = Path.Combine(projectDir, "Samples");
        if (Directory.Exists(samplesDir)) Directory.Delete(samplesDir, recursive: true);   // our own output from a previous run

        var drumStem = stems.FirstOrDefault(s =>
            Path.GetFileNameWithoutExtension(s).Equals("drums", StringComparison.OrdinalIgnoreCase));
        var drumSource = drumStem ?? mixWav;
        log.WriteLine($"Finding kick/snare/hi-hat hits in {(drumStem is null ? "the full mix (no drum stem)" : "the drum stem")}...");
        var drumStereo = AudioDecoder.LoadStereo44k(drumSource);
        var drumMono = new float[drumStereo.Length / 2];
        for (var i = 0; i < drumMono.Length; i++) drumMono[i] = 0.5f * (drumStereo[2 * i] + drumStereo[2 * i + 1]);
        var tr = DrumTranscriber.Transcribe(drumMono, 44100, bpm);
        var downbeat = tr.Hits.Count >= 8 ? tr.FirstDownbeatSeconds : 0;
        var grid = new SongGrid(bpm, downbeat, AudibleBefore(mixWav, downbeat));
        log.WriteLine($"  {tr.Hits.Count(h => h.Class == DrumClass.Kick)} kicks, {tr.Hits.Count(h => h.Class == DrumClass.Snare)} snares, " +
                      $"{tr.Hits.Count(h => h.Class == DrumClass.HiHat)} hi-hats; first downbeat at " +
                      $"{grid.FirstDownbeatSeconds.ToString("0.000", CultureInfo.InvariantCulture)} s");

        var kit = DrumKitBuilder.Build(drumStereo, tr, grid, Path.Combine(samplesDir, "Drums"));
        log.WriteLine($"  one-shots: {string.Join(", ", kit.OneShots.Select(o => DrumKitBuilder.Label(o.Class)))}; " +
                      $"{kit.Patterns.Count} drum patterns over {kit.Placements.Count} bars");

        var sources = stems.Where(s => s != drumStem).ToList();
        if (stems.Count == 0)
        {
            log.WriteLine("  No stems: chopping the full mix instead; drum patterns stay off the playlist " +
                          "(they would double the drums). Run install-deps.ps1 for Demucs separation.");
            sources.Add(mixWav);
        }

        var chopped = new List<ChoppedStem>();
        foreach (var src in sources)
        {
            var name = src == mixWav ? "Full Mix" : Capitalize(Path.GetFileNameWithoutExtension(src));
            log.WriteLine($"Cutting {name} into {options.ChopBars}-bar samples...");
            var c = StemChopper.Chop(name, AudioDecoder.LoadStereo44k(src), grid, options.ChopBars, options.Similarity, samplesDir);
            log.WriteLine($"  {c.SamplePaths.Count} unique samples, {c.Placements.Count} placements");
            chopped.Add(c);
        }
        return new RebuildResult(grid, kit, DrumsPlaced: drumStem is not null, drumStem, chopped);
    }

    /// <summary>Whether the song has anything audible (above -40 dB of its average level) before <paramref name="seconds"/>.</summary>
    internal static bool AudibleBefore(string wav, double seconds)
    {
        const int sr = 22050;
        if (seconds <= 0) return false;
        var mono = AudioDecoder.LoadMono(wav, sr);
        var n = Math.Min(mono.Length, (int)(seconds * sr));
        if (n == 0) return false;
        double all = 0, lead = 0;
        for (var i = 0; i < mono.Length; i++) all += (double)mono[i] * mono[i];
        for (var i = 0; i < n; i++) lead += (double)mono[i] * mono[i];
        var allRms = Math.Sqrt(all / Math.Max(1, mono.Length));
        var leadRms = Math.Sqrt(lead / n);
        return leadRms > allRms * 0.01;
    }

    private static FlpProject BuildRebuiltProject(SongMatch song, string displayName, double bpm, KeyResult? key,
        string mixWav, RebuildResult r)
    {
        var project = new FlpProject
        {
            Title = displayName,
            Artist = song.Artist,
            Tempo = bpm,
            Comments = $"Rebuilt from samples by FLExtractor from {Path.GetFileName(song.Path)}\r\n" +
                       $"Tempo: {bpm.ToString("0.##", CultureInfo.InvariantCulture)} BPM" +
                       (key is null ? "" : $"\r\nKey: {key.Name} ({key.Camelot})"),
        };
        var insert = 1;
        var bar = project.BarTicks;
        var step = bar / 16;

        // Drum one-shots on Sampler channels, played by one-bar patterns on track 1.
        var drumChannel = new Dictionary<DrumClass, int>();
        foreach (var o in r.Kit.OneShots)
        {
            drumChannel[o.Class] = project.Channels.Count;
            project.Channels.Add(new FlpAudioChannel(DrumKitBuilder.Label(o.Class), o.Path, DrumColors[(int)o.Class],
                insert++, FlpChannelKind.Sampler));
        }
        foreach (var p in r.Kit.Patterns)
        {
            var pat = new FlpPattern { Name = p.Name, ColorRgb = StemColors["drums"] };
            foreach (var (cls, steps) in p.Steps)
                for (var i = 0; i < 16; i++)
                    if (steps[i] > 0)
                        pat.Notes.Add(new FlpNote(drumChannel[cls], i * step, step, steps[i]));
            project.Patterns.Add(pat);
        }
        if (r.DrumsPlaced)
            foreach (var (p, flBar) in r.Kit.Placements)
                project.Playlist.Add(FlpPlaylistItem.ForPattern(p, 0, flBar * bar, bar));

        // Every other stem: its unique samples as audio clips, all on the stem's track and mixer insert.
        var firstStemTrack = r.DrumsPlaced ? 1 : 0;
        for (var s = 0; s < r.Chopped.Count; s++)
        {
            var c = r.Chopped[s];
            var color = StemColors.GetValueOrDefault(c.StemName, 0x8899AAu);
            var stemInsert = insert++;
            var first = project.Channels.Count;
            foreach (var path in c.SamplePaths)
                project.Channels.Add(new FlpAudioChannel(Path.GetFileNameWithoutExtension(path), path, color, stemInsert));
            foreach (var (sample, flBar) in c.Placements)
                project.Playlist.Add(new FlpPlaylistItem(first + sample, Track: s + firstStemTrack, flBar * bar, c.SampleBars[sample] * bar));
        }

        // References for A/B, in the Channel Rack only.
        if (r.DrumStem is not null)
            project.Channels.Add(new FlpAudioChannel("Drums (original stem)", r.DrumStem, StemColors["drums"], insert++));
        project.Channels.Add(new FlpAudioChannel("Full Mix (reference)", mixWav, 0x7F7F7F, insert));
        return project;
    }

    private string BuildRebuildNotes(SongMatch song, string displayName, double bpm, KeyResult? key, double duration, RebuildResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"FLExtractor project (rebuilt from samples): {displayName}");
        sb.AppendLine($"Source file : {song.Path}");
        sb.AppendLine($"Duration    : {TimeSpan.FromSeconds(duration):m\\:ss}");
        sb.AppendLine($"Tempo       : {bpm.ToString("0.##", CultureInfo.InvariantCulture)} BPM (detected; check against the metronome)");
        if (key is not null) sb.AppendLine($"Key         : {key.Name}  (Camelot {key.Camelot}, confidence {key.Confidence:0.00})");
        if (r.Grid.HasPickup) sb.AppendLine("Bar 1 holds the intro pickup; the song's first downbeat is on bar 2.");
        sb.AppendLine();
        sb.AppendLine("Playlist / mixer layout:");
        var insert = 1;
        sb.AppendLine(r.DrumsPlaced
            ? $"  Track 1: drum patterns (Drums 1..{r.Kit.Patterns.Count}), one per bar"
            : "  (drum patterns are in the pattern list but not on the playlist: no drum stem)");
        foreach (var o in r.Kit.OneShots)
            sb.AppendLine($"           {DrumKitBuilder.Label(o.Class),-6} Sampler -> Insert {insert++}   Samples\\Drums\\{Path.GetFileName(o.Path)}");
        for (var s = 0; s < r.Chopped.Count; s++)
        {
            var c = r.Chopped[s];
            sb.AppendLine($"  Track {s + (r.DrumsPlaced ? 2 : 1)}: {c.StemName} - {c.SamplePaths.Count} samples of {c.ChopBars} bar(s) -> Insert {insert++}   Samples\\{c.StemName}\\");
        }
        sb.AppendLine();
        sb.AppendLine($"""
            How it works:
              - Kick, snare and hi-hat are single hits cut from the drum stem, on Sampler channels.
                The drum patterns replay the song's beat: open a pattern in the piano roll to edit it,
                or load your own kick into the Kick channel and the whole song uses it.
              - Vocals, bass, synths and FX (the "Other" stem) are cut into {options.ChopBars}-bar samples. Parts
                that repeat share one sample (similarity {options.Similarity.ToString("0.00", CultureInfo.InvariantCulture)}), so editing that sample - or its
                channel - changes every place it plays. Right click a clip > Make unique to change
                one occurrence only.
              - All samples of a stem go to that stem's mixer insert: put effects there.
              - Cymbals, toms and percussion are not in the one-shots. "Drums (original stem)" in the
                Channel Rack has the full drum audio; drag it into the playlist if you miss them.
              - "Full Mix (reference)" is in the Channel Rack for A/B comparison.

            Limits:
              Stems are AI-separated (bleed, artifacts); hit detection and sample matching are
              automatic and approximate. The producer's VSTs, presets and MIDI are not recoverable.
            """);
        return sb.ToString();
    }
}
