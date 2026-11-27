using System.Globalization;
using System.Text;
using FLExtractor.Audio;

namespace FLExtractor;

/// <summary>A candidate audio file for a song query.</summary>
public sealed record SongMatch(string Path, string Title, string Artist, double Score);

/// <summary>Finds a song in the user's local music library by fuzzy name matching.</summary>
public static class SongLocator
{
    private const double MinScore = 0.3;

    /// <summary>
    /// Returns the best matches for <paramref name="query"/>, best first. If the query is an existing
    /// file path it is returned alone with score 1.
    /// </summary>
    public static IReadOnlyList<SongMatch> Search(string query, IEnumerable<string> libraryDirs, int max = 5)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(libraryDirs);

        var trimmed = query.Trim().Trim('"');
        if (trimmed.Length > 0 && File.Exists(trimmed))
        {
            var full = System.IO.Path.GetFullPath(trimmed);
            var (title, artist) = ReadTags(full);
            return [new SongMatch(full, title, artist, 1.0)];
        }

        var queryTokens = Tokenize(trimmed);
        if (queryTokens.Count == 0 || max <= 0) return [];

        var matches = new List<SongMatch>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in EnumerateAudioFiles(libraryDirs))
        {
            if (!seen.Add(file)) continue;

            var fileName = System.IO.Path.GetFileNameWithoutExtension(file);
            double nameScore = Score(queryTokens, Tokenize(fileName));
            var (title, artist) = ReadTags(file);
            double tagScore = Score(queryTokens, Tokenize(artist + " " + title));
            double score = Math.Max(nameScore, tagScore);
            if (score > MinScore)
                matches.Add(new SongMatch(file, title, artist, score));
        }

        return matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .ToList();
    }

    /// <summary>Existing %USERPROFILE%\Music and %USERPROFILE%\Downloads directories.</summary>
    public static IEnumerable<string> DefaultLibraryDirs()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new List<string>
        {
            System.IO.Path.Combine(profile, "Music"),
            System.IO.Path.Combine(profile, "Downloads"),
        };
        // MyMusic may be redirected (e.g. OneDrive); include it when it differs.
        var myMusic = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (!string.IsNullOrEmpty(myMusic)) candidates.Insert(1, myMusic);

        return candidates
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IEnumerable<string> EnumerateAudioFiles(IEnumerable<string> dirs)
    {
        var extensions = new HashSet<string>(AudioDecoder.SupportedExtensions, StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System,
        };

        foreach (var dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;

            IEnumerator<string> e;
            try { e = Directory.EnumerateFiles(dir, "*", options).GetEnumerator(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            using (e)
            {
                while (true)
                {
                    string current;
                    try
                    {
                        if (!e.MoveNext()) break;
                        current = e.Current;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        break;
                    }
                    if (extensions.Contains(System.IO.Path.GetExtension(current)))
                        yield return current;
                }
            }
        }
    }

    private static (string Title, string Artist) ReadTags(string path)
    {
        string? title = null, artist = null;
        try
        {
            using var file = TagLib.File.Create(path);
            title = file.Tag.Title;
            artist = file.Tag.FirstPerformer ?? file.Tag.FirstAlbumArtist;
        }
        catch
        {
            // Unreadable or untagged file: fall back to the file name.
        }

        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist))
        {
            var (nameArtist, nameTitle) = ParseFileName(System.IO.Path.GetFileNameWithoutExtension(path));
            if (string.IsNullOrWhiteSpace(title)) title = nameTitle;
            if (string.IsNullOrWhiteSpace(artist)) artist = nameArtist;
        }

        return (title.Trim(), (artist ?? string.Empty).Trim());
    }

    /// <summary>Parses "Artist - Title", skipping a leading track number ("01 - Artist - Title").</summary>
    private static (string Artist, string Title) ParseFileName(string name)
    {
        var idx = name.IndexOf(" - ", StringComparison.Ordinal);
        if (idx <= 0) return (string.Empty, name.Trim());

        var artist = name[..idx].Trim();
        var title = name[(idx + 3)..].Trim();
        if (artist.All(char.IsDigit))
        {
            var inner = ParseFileName(title);
            return inner.Artist.Length > 0 ? inner : (string.Empty, title);
        }
        return (artist, title);
    }

    /// <summary>
    /// Token overlap score in [0,1]: weighted mostly by how much of the query is covered,
    /// partly by how much of the candidate is covered. Prefix matches (3+ chars) count partially.
    /// </summary>
    private static double Score(IReadOnlyList<string> query, IReadOnlyList<string> candidate)
    {
        if (query.Count == 0 || candidate.Count == 0) return 0;

        var remaining = new List<string>(candidate);
        double matched = 0;
        foreach (var q in query)
        {
            int exact = remaining.IndexOf(q);
            if (exact >= 0)
            {
                matched += 1;
                remaining.RemoveAt(exact);
                continue;
            }
            int partial = remaining.FindIndex(c =>
                Math.Min(c.Length, q.Length) >= 3 &&
                (c.StartsWith(q, StringComparison.Ordinal) || q.StartsWith(c, StringComparison.Ordinal)));
            if (partial >= 0)
            {
                matched += 0.6;
                remaining.RemoveAt(partial);
            }
        }

        double queryCoverage = matched / query.Count;
        double candidateCoverage = matched / candidate.Count;
        return 0.75 * queryCoverage + 0.25 * candidateCoverage;
    }

    private static readonly HashSet<string> NoiseTokens = new(StringComparer.Ordinal)
    {
        "official", "video", "audio", "lyrics", "hd", "hq", "remastered", "feat", "ft", "the", "a",
    };

    private static List<string> Tokenize(string text)
    {
        var tokens = Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var filtered = tokens.Where(t => !NoiseTokens.Contains(t)).ToList();
        return filtered.Count > 0 ? filtered : tokens;
    }

    /// <summary>Lowercases, strips diacritics and replaces punctuation with spaces.</summary>
    private static string Normalize(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            switch (ch)
            {
                case 'ł': sb.Append('l'); break;   // ł
                case 'ø': sb.Append('o'); break;   // ø
                case 'ß': sb.Append("ss"); break;  // ß
                case '\'':
                case '’': break;                   // "don't" -> "dont"
                default: sb.Append(char.IsLetterOrDigit(ch) ? ch : ' '); break;
            }
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
