namespace FLExtractor.Flp;

public enum FlpChannelKind
{
    /// <summary>Audio clip channel: placed directly on the playlist.</summary>
    AudioClip,
    /// <summary>Sampler channel: played by notes in patterns.</summary>
    Sampler,
}

/// <summary>A Channel Rack channel that plays one sample file.</summary>
public sealed record FlpAudioChannel(string Name, string SamplePath, uint ColorRgb, int MixerInsert,
    FlpChannelKind Kind = FlpChannelKind.AudioClip);

/// <summary>A note in a pattern. <see cref="Key"/> 60 = C5, FL's default root note.</summary>
public sealed record FlpNote(int Channel, int PositionTicks, int LengthTicks, byte Velocity, byte Key = 60);

/// <summary>A pattern (Channel Rack sequence / piano roll notes).</summary>
public sealed class FlpPattern
{
    public required string Name { get; init; }
    public uint ColorRgb { get; init; } = 0x5F7581;
    public List<FlpNote> Notes { get; } = [];
}

/// <summary>
/// A clip placed on the playlist. Positions and lengths are in ticks (PPQ based).
/// With <see cref="PatternIndex"/> &gt;= 0 the clip is that pattern (0-based index into
/// <see cref="FlpProject.Patterns"/>); otherwise it is the audio clip channel <see cref="ChannelIndex"/>.
/// </summary>
public sealed record FlpPlaylistItem(int ChannelIndex, int Track, int PositionTicks, int LengthTicks, int PatternIndex = -1)
{
    public bool IsPattern => PatternIndex >= 0;

    public static FlpPlaylistItem ForPattern(int patternIndex, int track, int positionTicks, int lengthTicks) =>
        new(-1, track, positionTicks, lengthTicks, patternIndex);
}

/// <summary>In-memory description of the project we want FL Studio to open.</summary>
public sealed class FlpProject
{
    public const int DefaultPpq = 96;

    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Genre { get; init; } = "";
    public string Comments { get; init; } = "";
    public double Tempo { get; init; } = 120;
    public int Ppq { get; init; } = DefaultPpq;
    public List<FlpAudioChannel> Channels { get; } = [];
    public List<FlpPattern> Patterns { get; } = [];
    public List<FlpPlaylistItem> Playlist { get; } = [];

    /// <summary>Ticks in one 4/4 bar.</summary>
    public int BarTicks => Ppq * 4;

    /// <summary>Converts a duration in seconds to ticks at this project's tempo and PPQ.</summary>
    public int SecondsToTicks(double seconds) =>
        (int)Math.Ceiling(seconds * Tempo / 60.0 * Ppq);

    /// <summary>Nearest tick for a point in time (for positions, where rounding up would drift).</summary>
    public int SecondsToTicksRounded(double seconds) =>
        (int)Math.Round(seconds * Tempo / 60.0 * Ppq);
}
