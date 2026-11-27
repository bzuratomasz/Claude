using System.Text;
using FLExtractor.Flp;

namespace FLExtractor.Tests;

public class FlpSerializerTests
{
    private static FlpProject Sample()
    {
        var p = new FlpProject { Title = "Test Song", Artist = "Tester", Tempo = 128.5 };
        p.Channels.Add(new FlpAudioChannel("Vocals", @"C:\x\vocals.wav", 0xFF0000, 1));
        p.Channels.Add(new FlpAudioChannel("Drums", @"C:\x\drums.wav", 0x00FF00, 2));
        p.Playlist.Add(new FlpPlaylistItem(0, 0, 0, 1000));
        p.Playlist.Add(new FlpPlaylistItem(1, 1, 0, 1000));
        return p;
    }

    internal static List<(int Id, byte[] Value)> ReadEvents(byte[] file, out int channels, out int ppq)
    {
        Assert.Equal("FLhd", Encoding.ASCII.GetString(file, 0, 4));
        Assert.Equal(6, BitConverter.ToInt32(file, 4));
        channels = BitConverter.ToInt16(file, 10);
        ppq = BitConverter.ToInt16(file, 12);
        Assert.Equal("FLdt", Encoding.ASCII.GetString(file, 14, 4));
        Assert.Equal(file.Length - 22, BitConverter.ToInt32(file, 18));

        var list = new List<(int, byte[])>();
        var pos = 22;
        while (pos < file.Length)
        {
            int id = file[pos++];
            int size;
            if (id < 64) size = 1;
            else if (id < 128) size = 2;
            else if (id < 192) size = 4;
            else
            {
                size = 0;
                var shift = 0;
                byte b;
                do { b = file[pos++]; size |= (b & 0x7F) << shift; shift += 7; } while ((b & 0x80) != 0);
            }
            list.Add((id, file.AsSpan(pos, size).ToArray()));
            pos += size;
        }
        Assert.Equal(file.Length, pos);
        return list;
    }

    [Fact]
    public void Header_and_events_are_well_formed()
    {
        var events = ReadEvents(FlpSerializer.Serialize(Sample()), out var channels, out var ppq);

        Assert.Equal(2, channels);
        Assert.Equal(96, ppq);
        Assert.Equal(199, events[0].Id);                          // FL version first
        Assert.Equal(FlpSerializer.FlVersion + "\0", Encoding.ASCII.GetString(events[0].Value));
        Assert.Equal(128500u, BitConverter.ToUInt32(events.Single(e => e.Id == 156).Value));
    }

    [Fact]
    public void Channels_are_audio_clips_with_sample_paths()
    {
        var events = ReadEvents(FlpSerializer.Serialize(Sample()), out _, out _);

        Assert.Equal(2, events.Count(e => e.Id == 64));
        Assert.All(events.Where(e => e.Id == 21), e => Assert.Equal(4, e.Value[0]));
        var paths = events.Where(e => e.Id == 196).Select(e => Encoding.Unicode.GetString(e.Value).TrimEnd('\0')).ToList();
        Assert.Equal([@"C:\x\vocals.wav", @"C:\x\drums.wav"], paths);
        var names = events.Where(e => e.Id == 203).Select(e => Encoding.Unicode.GetString(e.Value).TrimEnd('\0'));
        Assert.Equal(["Vocals", "Drums"], names);
    }

    [Fact]
    public void Playlist_items_are_32_bytes_on_reversed_tracks()
    {
        var events = ReadEvents(FlpSerializer.Serialize(Sample()), out _, out _);
        var pl = events.Single(e => e.Id == 233).Value;

        Assert.Equal(64, pl.Length);
        Assert.Equal(20480, BitConverter.ToUInt16(pl, 4));
        Assert.Equal(0, BitConverter.ToUInt16(pl, 6));             // channel 0
        Assert.Equal(1000u, BitConverter.ToUInt32(pl, 8));
        Assert.Equal(499, BitConverter.ToUInt16(pl, 12));          // track 1
        Assert.Equal(498, BitConverter.ToUInt16(pl, 32 + 12));     // track 2
    }

    [Fact]
    public void Color_is_converted_to_bgr()
    {
        Assert.Equal(0x0000FFu, FlpSerializer.ToFlColor(0xFF0000));
        Assert.Equal(0x563412u, FlpSerializer.ToFlColor(0x123456));
    }

    [Fact]
    public void Varint_encodes_long_payloads()
    {
        using var ms = new MemoryStream();
        FlpEventWriter.WriteVarInt(ms, 300);
        Assert.Equal(new byte[] { 0xAC, 0x02 }, ms.ToArray());
    }

    [Fact]
    public void Seconds_to_ticks_uses_tempo_and_ppq()
    {
        var p = new FlpProject { Tempo = 120 };
        Assert.Equal(192, p.SecondsToTicks(1));                     // 2 beats * 96
    }
}
