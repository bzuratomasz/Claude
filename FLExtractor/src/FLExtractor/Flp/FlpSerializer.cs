namespace FLExtractor.Flp;

/// <summary>
/// Serializes an <see cref="FlpProject"/> into a minimal .flp file:
/// project metadata + tempo, one audio-clip channel per stem (each routed to its own
/// mixer insert) and one arrangement with every stem placed on its own playlist track.
/// </summary>
public static class FlpSerializer
{
    // FL Studio version we claim to be. 11.5+ means text events are UTF-16LE.
    public const string FlVersion = "20.8.4.2576";
    private const uint FlBuild = 2576;

    // Project events
    private const int EvTimeSigNum = 17;
    private const int EvTimeSigBeat = 18;
    private const int EvTempo = FlpEventWriter.DWord + 28;        // bpm * 1000
    private const int EvFlBuild = FlpEventWriter.DWord + 31;
    private const int EvTitle = FlpEventWriter.Text + 2;
    private const int EvComments = FlpEventWriter.Text + 3;
    private const int EvFlVersion = FlpEventWriter.Text + 7;      // ASCII
    private const int EvGenre = FlpEventWriter.Text + 14;
    private const int EvArtists = FlpEventWriter.Text + 15;

    // Channel events
    private const int EvChIsEnabled = 0;
    private const int EvChType = 21;
    private const int EvChRoutedTo = 22;
    private const int EvChNew = FlpEventWriter.Word;
    private const int EvChColor = FlpEventWriter.DWord;
    private const int EvChSamplePath = FlpEventWriter.Text + 4;
    private const int EvPluginInternalName = FlpEventWriter.Text + 9;
    private const int EvPluginName = FlpEventWriter.Text + 11;
    private const int EvChGroupNum = FlpEventWriter.DWord + 17;   // display group index
    private const int EvDisplayGroupName = FlpEventWriter.Text + 39;
    private const byte ChannelTypeAudioClip = 4;                  // CT_AudioClip

    // Arrangement events
    private const int EvArrNew = FlpEventWriter.Word + 35;
    private const int EvArrCurrent = FlpEventWriter.Word + 36;
    private const int EvArrName = FlpEventWriter.Text + 49;
    private const int EvArrPlaylist = FlpEventWriter.Data + 25;

    private const ushort PatternBase = 20480;
    private const int MaxTracks = 500;

    public static byte[] Serialize(FlpProject project)
    {
        if (project.Channels.Count > 127)
            throw new InvalidOperationException("Too many channels for mixer routing (max 127).");

        var w = new FlpEventWriter();

        w.WriteAscii(EvFlVersion, FlVersion);
        w.WriteDWord(EvFlBuild, FlBuild);
        if (project.Title.Length > 0) w.WriteText(EvTitle, project.Title);
        if (project.Artist.Length > 0) w.WriteText(EvArtists, project.Artist);
        if (project.Genre.Length > 0) w.WriteText(EvGenre, project.Genre);
        if (project.Comments.Length > 0) w.WriteText(EvComments, project.Comments);
        w.WriteDWord(EvTempo, (uint)Math.Round(project.Tempo * 1000));
        w.WriteByte(EvTimeSigNum, 4);
        w.WriteByte(EvTimeSigBeat, 4);
        w.WriteText(EvDisplayGroupName, "Unsorted");        // FL always writes the default channel group

        for (var i = 0; i < project.Channels.Count; i++)
        {
            var ch = project.Channels[i];
            w.WriteWord(EvChNew, (ushort)i);
            w.WriteByte(EvChType, ChannelTypeAudioClip);
            w.WriteText(EvPluginInternalName, "");          // empty internal name = audio clip/sampler
            w.WriteText(EvPluginName, ch.Name);
            w.WriteDWord(EvChColor, ToFlColor(ch.ColorRgb));
            w.WriteText(EvChSamplePath, ch.SamplePath);
            w.WriteByte(EvChIsEnabled, 1);
            w.WriteByte(EvChRoutedTo, (byte)ch.MixerInsert);
            w.WriteDWord(EvChGroupNum, 0);
        }

        w.WriteWord(EvArrNew, 0);
        w.WriteText(EvArrName, "Arrangement");
        if (project.Playlist.Count > 0)
            w.WriteData(EvArrPlaylist, BuildPlaylist(project));
        w.WriteWord(EvArrCurrent, 0);

        return w.ToFile(project.Channels.Count, project.Ppq);
    }

    /// <summary>Playlist items, 32 bytes each (pre-FL21 layout, still read by FL 21+).</summary>
    internal static byte[] BuildPlaylist(FlpProject project)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        foreach (var item in project.Playlist.OrderBy(p => p.PositionTicks).ThenBy(p => p.Track))
        {
            if (item.ChannelIndex < 0 || item.ChannelIndex >= project.Channels.Count)
                throw new InvalidOperationException($"Playlist item refers to missing channel {item.ChannelIndex}.");
            if (item.Track < 0 || item.Track >= MaxTracks)
                throw new InvalidOperationException($"Track {item.Track} out of range.");

            bw.Write((uint)item.PositionTicks);              // position
            bw.Write(PatternBase);                           // pattern base (always 20480)
            bw.Write((ushort)item.ChannelIndex);             // item index <= base => channel (audio clip)
            bw.Write((uint)item.LengthTicks);                // length
            bw.Write((ushort)(MaxTracks - 1 - item.Track));  // track, stored reversed
            bw.Write((ushort)0);                             // group
            bw.Write(new byte[] { 120, 0 });                 // unknown, always (120, 0)
            bw.Write((ushort)64);                            // item flags
            bw.Write(new byte[] { 64, 100, 128, 128 });      // unknown, always (64, 100, 128, 128)
            bw.Write(0f);                                    // start offset: clip start
            bw.Write((float)item.LengthTicks);               // end offset: clip end (clamped by FL)
        }
        bw.Flush();
        return ms.ToArray();
    }

    /// <summary>FL stores colours as 0x00BBGGRR.</summary>
    internal static uint ToFlColor(uint rgb) =>
        ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);
}
