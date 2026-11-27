namespace FLExtractor.Rebuild;

/// <summary>
/// Maps the song's bars onto FL Studio bars. Song bar 0 starts at <see cref="FirstDownbeatSeconds"/>.
/// When there is audible audio before the first downbeat (a pickup), everything is shifted so the
/// pickup sits at the end of FL bar 1 and song bar 0 starts at FL bar 2. Otherwise song bar 0 is
/// FL bar 1 and any silence before the downbeat is dropped.
/// </summary>
public sealed record SongGrid(double Bpm, double FirstDownbeatSeconds, bool AudibleLeadIn = true)
{
    /// <summary>Below this the downbeat counts as "at the start" and no pickup bar is added.</summary>
    private const double PickupEpsilon = 0.005;

    public double BarSeconds => 240.0 / Bpm;
    public bool HasPickup => AudibleLeadIn && FirstDownbeatSeconds > PickupEpsilon;
    public int PickupBars => HasPickup ? 1 : 0;

    /// <summary>
    /// Offset from source time to FL time: FL time = source time + shift. Positive with a pickup
    /// (silence added in front), negative when a silent lead-in is dropped.
    /// </summary>
    public double ShiftSeconds => HasPickup ? BarSeconds - FirstDownbeatSeconds : -FirstDownbeatSeconds;

    /// <summary>0-based FL bar for a song bar (song bar -1 is the pickup).</summary>
    public int ToFlBar(int songBar) => songBar + PickupBars;

    /// <summary>Number of FL bars needed to hold audio of the given length.</summary>
    public int FlBarCount(double durationSeconds) =>
        Math.Max(0, (int)Math.Ceiling((durationSeconds + ShiftSeconds) / BarSeconds - 1e-9));
}
