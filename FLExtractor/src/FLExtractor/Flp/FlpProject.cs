namespace FLExtractor.Flp;

/// <summary>An audio clip channel in the Channel Rack (one per stem).</summary>
public sealed record FlpAudioChannel(string Name, string SamplePath, uint ColorRgb, int MixerInsert);

/// <summary>A clip placed on the playlist. Positions and lengths are in ticks (PPQ based).</summary>
public sealed record FlpPlaylistItem(int ChannelIndex, int Track, int PositionTicks, int LengthTicks);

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
    public List<FlpPlaylistItem> Playlist { get; } = [];

    /// <summary>Converts a duration in seconds to ticks at this project's tempo and PPQ.</summary>
    public int SecondsToTicks(double seconds) =>
        (int)Math.Ceiling(seconds * Tempo / 60.0 * Ppq);
}
