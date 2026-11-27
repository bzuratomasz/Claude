using System.Globalization;
using System.Text;
using FLExtractor.Analysis;
using FLExtractor.Audio;
using FLExtractor.Flp;
using FLExtractor.Rebuild;
using FLExtractor.Separation;

namespace FLExtractor;

public sealed record ExportResult(string ProjectDir, string FlpPath, double Bpm, KeyResult? Key, IReadOnlyList<string> Stems);

/// <summary>
/// The pipeline: find song -> convert to WAV -> detect tempo/key -> separate stems -> write .flp.
/// </summary>
public sealed partial class ProjectExporter(ExtractorOptions options, TextWriter log)
{
    private const int AnalysisSampleRate = 22050;

    private static readonly Dictionary<string, uint> StemColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vocals"] = 0xE5484D,
        ["drums"] = 0xF5A524,
        ["bass"] = 0x3E9BFF,
        ["other"] = 0x46C46E,
        ["guitar"] = 0xB46EF0,
        ["piano"] = 0x2EC4B6,
    };

    public ExportResult? Run()
    {
        // 1. Locate the song
        var dirs = options.LibraryDirs.Count > 0 ? options.LibraryDirs : SongLocator.DefaultLibraryDirs().ToList();
        log.WriteLine($"Searching for \"{options.Query}\" in: {string.Join(", ", dirs)}");
        var matches = SongLocator.Search(options.Query, dirs);
        if (matches.Count == 0)
        {
            log.WriteLine("No matching audio file found. Put the song (mp3/wav/flac/m4a) in your Music folder, " +
                          "pass --library <folder>, or give the full file path.");
            return null;
        }
        var song = Choose(matches);
        log.WriteLine($"Using: {song.Path}");

        // 2. Project folder + full-mix WAV
        var displayName = song.Artist.Length > 0 ? $"{song.Artist} - {song.Title}" : song.Title;
        var safeName = MakeSafe(displayName.Length > 0 ? displayName : Path.GetFileNameWithoutExtension(song.Path));
        var projectDir = Path.Combine(Path.GetFullPath(options.OutputDir), safeName);
        var stemsDir = Path.Combine(projectDir, "Stems");
        Directory.CreateDirectory(projectDir);

        var mixWav = Path.Combine(projectDir, "Original", safeName + ".wav");
        log.WriteLine("Converting to 44.1 kHz WAV...");
        var duration = AudioDecoder.ConvertToWav(song.Path, mixWav);
        log.WriteLine($"Duration: {TimeSpan.FromSeconds(duration):m\\:ss}");

        // 3. Analysis
        log.WriteLine("Analysing tempo and key...");
        var mono = AudioDecoder.LoadMono(mixWav, AnalysisSampleRate);
        var bpm = options.Bpm ?? SnapTempo(TempoDetector.Detect(mono, AnalysisSampleRate));
        KeyResult? key = null;
        try { key = KeyDetector.Detect(mono, AnalysisSampleRate); }
        catch (Exception ex) { log.WriteLine($"Key detection failed: {ex.Message}"); }
        log.WriteLine($"Tempo: {bpm.ToString("0.##", CultureInfo.InvariantCulture)} BPM{(options.Bpm.HasValue ? " (override)" : "")}" +
                      (key is null ? "" : $", key: {key.Name} ({key.Camelot})"));

        // 4. Stems
        var stems = GetStems(mixWav, stemsDir);

        // 5. FL Studio project
        FlpProject project;
        string notes;
        if (options.Rebuild)
        {
            var rebuilt = Rebuild(projectDir, bpm, mixWav, stems);
            project = BuildRebuiltProject(song, displayName, bpm, key, mixWav, rebuilt);
            notes = BuildRebuildNotes(song, displayName, bpm, key, duration, rebuilt);
        }
        else
        {
            project = BuildProject(song, displayName, bpm, key, duration, mixWav, stems);
            notes = BuildNotes(song, displayName, bpm, key, duration, stems);
        }
        var flpPath = Path.Combine(projectDir, safeName + ".flp");
        File.WriteAllBytes(flpPath, FlpSerializer.Serialize(project));
        File.WriteAllText(Path.Combine(projectDir, "README-REMIX.txt"), notes, Encoding.UTF8);

        return new ExportResult(projectDir, flpPath, bpm, key, stems);
    }

    private SongMatch Choose(IReadOnlyList<SongMatch> matches)
    {
        if (matches.Count == 1 || options.PickFirst || Console.IsInputRedirected)
            return matches[0];

        log.WriteLine("Several matches:");
        for (var i = 0; i < matches.Count; i++)
            log.WriteLine($"  [{i + 1}] {matches[i].Artist} - {matches[i].Title}   ({matches[i].Path})");
        log.Write("Choose [1]: ");
        var answer = Console.ReadLine();
        return int.TryParse(answer, out var n) && n >= 1 && n <= matches.Count ? matches[n - 1] : matches[0];
    }

    private IReadOnlyList<string> GetStems(string mixWav, string stemsDir)
    {
        if (options.StemsDir is not null)
        {
            Directory.CreateDirectory(stemsDir);
            var copied = new List<string>();
            foreach (var src in Directory.EnumerateFiles(options.StemsDir)
                         .Where(f => AudioDecoder.SupportedExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                         .Order(StringComparer.OrdinalIgnoreCase))
            {
                var dst = Path.Combine(stemsDir, Path.GetFileNameWithoutExtension(src) + ".wav");
                AudioDecoder.ConvertToWav(src, dst);
                copied.Add(dst);
            }
            log.WriteLine($"Imported {copied.Count} stems from {options.StemsDir}");
            return copied;
        }

        if (options.NoSeparate)
        {
            log.WriteLine("Stem separation skipped (--no-separate).");
            return [];
        }

        var demucs = new DemucsSeparator(options.Python, options.Model);
        if (!demucs.IsAvailable(out var message))
        {
            log.WriteLine($"Demucs not available - project will contain the full mix only. {message}");
            return [];
        }

        log.WriteLine($"Separating stems with Demucs ({options.Model}); this can take a few minutes...");
        return demucs.Separate(mixWav, stemsDir);
    }

    private static FlpProject BuildProject(SongMatch song, string displayName, double bpm, KeyResult? key,
        double duration, string mixWav, IReadOnlyList<string> stems)
    {
        var project = new FlpProject
        {
            Title = displayName,
            Artist = song.Artist,
            Tempo = bpm,
            Comments = $"Generated by FLExtractor from {Path.GetFileName(song.Path)}\r\n" +
                       $"Tempo: {bpm.ToString("0.##", CultureInfo.InvariantCulture)} BPM" +
                       (key is null ? "" : $"\r\nKey: {key.Name} ({key.Camelot})"),
        };

        for (var i = 0; i < stems.Count; i++)
        {
            var name = Path.GetFileNameWithoutExtension(stems[i]);
            var color = StemColors.GetValueOrDefault(name, 0x8899AAu);
            project.Channels.Add(new FlpAudioChannel(Capitalize(name), stems[i], color, MixerInsert: i + 1));
            project.Playlist.Add(new FlpPlaylistItem(i, Track: i, PositionTicks: 0,
                LengthTicks: project.SecondsToTicks(AudioDecoder.GetDurationSeconds(stems[i]))));
        }

        // Full mix: always in the Channel Rack for A/B reference; on the playlist only if there are no stems.
        var mixIndex = project.Channels.Count;
        project.Channels.Add(new FlpAudioChannel("Full Mix (reference)", mixWav, 0x7F7F7F, MixerInsert: mixIndex + 1));
        if (stems.Count == 0)
            project.Playlist.Add(new FlpPlaylistItem(mixIndex, Track: 0, PositionTicks: 0, LengthTicks: project.SecondsToTicks(duration)));

        return project;
    }

    private static string BuildNotes(SongMatch song, string displayName, double bpm, KeyResult? key, double duration, IReadOnlyList<string> stems)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"FLExtractor project: {displayName}");
        sb.AppendLine($"Source file : {song.Path}");
        sb.AppendLine($"Duration    : {TimeSpan.FromSeconds(duration):m\\:ss}");
        sb.AppendLine($"Tempo       : {bpm.ToString("0.##", CultureInfo.InvariantCulture)} BPM (detected; check against the metronome)");
        if (key is not null) sb.AppendLine($"Key         : {key.Name}  (Camelot {key.Camelot}, confidence {key.Confidence:0.00})");
        sb.AppendLine();
        sb.AppendLine("Stems (each on its own playlist track and mixer insert):");
        if (stems.Count == 0) sb.AppendLine("  (none - full mix only)");
        for (var i = 0; i < stems.Count; i++)
            sb.AppendLine($"  Track {i + 1} / Insert {i + 1}: {Path.GetFileName(stems[i])}");
        sb.AppendLine();
        sb.AppendLine("""
            What this is NOT:
              The original producer's VST plugins, presets, MIDI and raw samples are not recoverable
              from a finished audio file. Stems are AI-separated audio, so expect some bleed/artifacts.

            Remix tips:
              - Audio clips are not time-stretched. To change tempo, set the clip's Time stretching
                mode to "Resample"/"Stretch" in Channel settings and match the project tempo.
              - To get MIDI for your own synths, open the Bass/Other stem in Newtone or Edison and use
                "Convert to score" / send to Piano roll.
              - The "Full Mix (reference)" channel is in the Channel Rack for A/B comparison.
            """);
        return sb.ToString();
    }

    /// <summary>Produced music is almost always at a whole BPM; snap when the estimate is that close.</summary>
    internal static double SnapTempo(double bpm) =>
        Math.Abs(bpm - Math.Round(bpm)) <= 0.15 ? Math.Round(bpm) : bpm;

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    internal static string MakeSafe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return cleaned.Length == 0 ? "Song" : cleaned.Length > 100 ? cleaned[..100] : cleaned;
    }
}
