namespace FLExtractor;

public sealed class ExtractorOptions
{
    public required string Query { get; init; }
    public List<string> LibraryDirs { get; } = [];
    public string OutputDir { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FLExtractor");
    public string Model { get; set; } = "htdemucs";
    public string Python { get; set; } = "python";
    public double? Bpm { get; set; }
    public string? StemsDir { get; set; }
    public bool NoSeparate { get; set; }
    public bool PickFirst { get; set; }

    public const string Usage = """
        FLExtractor - turn a song into an FL Studio project for remixing.

        Usage:
          FLExtractor "<song name or path to audio file>" [options]

        Options:
          --library <dir>     Folder to search for the song (repeatable).
                              Default: %USERPROFILE%\Music and %USERPROFILE%\Downloads
          --out <dir>         Output folder (default: Documents\FLExtractor)
          --model <name>      Demucs model: htdemucs (4 stems, default), htdemucs_ft
                              (better, slower), htdemucs_6s (+ guitar, piano)
          --python <exe>      Python executable with demucs installed (default: python)
          --bpm <value>       Override detected tempo
          --stems <dir>       Use already separated stem WAVs instead of running Demucs
          --no-separate       Skip stem separation (project with full mix only)
          --yes               Take the best match without asking
          -h, --help          Show this help
        """;

    /// <summary>Returns null (and prints usage) when args are invalid or help was requested.</summary>
    public static ExtractorOptions? Parse(string[] args)
    {
        string? query = null;
        var libs = new List<string>();
        string? outDir = null, model = null, python = null, stems = null;
        double? bpm = null;
        bool noSep = false, yes = false;

        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {a}");
            switch (a)
            {
                case "-h" or "--help" or "/?": return null;
                case "--library": libs.Add(Next()); break;
                case "--out": outDir = Next(); break;
                case "--model": model = Next(); break;
                case "--python": python = Next(); break;
                case "--stems": stems = Next(); break;
                case "--no-separate": noSep = true; break;
                case "--yes" or "-y": yes = true; break;
                case "--bpm":
                    var v = Next();
                    if (!double.TryParse(v, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var b) || b is < 20 or > 999)
                        throw new ArgumentException($"Invalid --bpm value '{v}'.");
                    bpm = b;
                    break;
                default:
                    if (a.StartsWith('-')) throw new ArgumentException($"Unknown option {a}");
                    query = query is null ? a : query + " " + a;   // allow unquoted song names
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(query)) return null;

        var o = new ExtractorOptions { Query = query, Bpm = bpm, StemsDir = stems, NoSeparate = noSep, PickFirst = yes };
        o.LibraryDirs.AddRange(libs);
        if (outDir is not null) o.OutputDir = outDir;
        if (model is not null) o.Model = model;
        if (python is not null) o.Python = python;
        return o;
    }
}
