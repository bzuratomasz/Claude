using System.Text;

namespace FLExtractor.Flp;

/// <summary>
/// Low-level writer for the FL Studio project (.flp) event stream.
/// <para>
/// File layout: "FLhd" chunk (format, channel count, PPQ) followed by an "FLdt" chunk
/// holding a flat list of events. The event id range decides the payload size:
/// 0-63 = 1 byte, 64-127 = 2 bytes, 128-191 = 4 bytes, 192-255 = variable length
/// (prefixed with a 7-bit varint size). Text events are UTF-16LE for FL 11.5+.
/// </para>
/// Reference: the community-documented format (PyFLP, FL Studio SDK notes).
/// </summary>
public sealed class FlpEventWriter
{
    public const int Word = 64;
    public const int DWord = 128;
    public const int Text = 192;
    public const int Data = 208;

    private readonly MemoryStream _events = new();

    public void WriteByte(int id, byte value)
    {
        Guard(id, 0, Word);
        _events.WriteByte((byte)id);
        _events.WriteByte(value);
    }

    public void WriteWord(int id, ushort value)
    {
        Guard(id, Word, DWord);
        _events.WriteByte((byte)id);
        Span<byte> b = stackalloc byte[2];
        BitConverter.TryWriteBytes(b, value);
        _events.Write(b);
    }

    public void WriteDWord(int id, uint value)
    {
        Guard(id, DWord, Text);
        _events.WriteByte((byte)id);
        Span<byte> b = stackalloc byte[4];
        BitConverter.TryWriteBytes(b, value);
        _events.Write(b);
    }

    /// <summary>UTF-16LE, null terminated (FL 11.5+ string encoding).</summary>
    public void WriteText(int id, string value) =>
        WriteData(id, Encoding.Unicode.GetBytes(value + "\0"));

    /// <summary>ASCII, null terminated (used only for the FL version event).</summary>
    public void WriteAscii(int id, string value) =>
        WriteData(id, Encoding.ASCII.GetBytes(value + "\0"));

    public void WriteData(int id, ReadOnlySpan<byte> payload)
    {
        Guard(id, Text, 256);
        _events.WriteByte((byte)id);
        WriteVarInt(_events, payload.Length);
        _events.Write(payload);
    }

    /// <summary>Produces the full .flp file: header chunk + data chunk.</summary>
    public byte[] ToFile(int channelCount, int ppq)
    {
        using var file = new MemoryStream();
        using var w = new BinaryWriter(file);
        w.Write("FLhd"u8);
        w.Write(6);                       // header length
        w.Write((short)0);                // format: 0 = project
        w.Write((short)channelCount);
        w.Write((short)ppq);
        w.Write("FLdt"u8);
        w.Write((int)_events.Length);
        w.Write(_events.ToArray());
        w.Flush();
        return file.ToArray();
    }

    internal static void WriteVarInt(Stream s, int value)
    {
        var v = (uint)value;
        while (v >= 0x80)
        {
            s.WriteByte((byte)(v | 0x80));
            v >>= 7;
        }
        s.WriteByte((byte)v);
    }

    private static void Guard(int id, int min, int maxExclusive)
    {
        if (id < min || id >= maxExclusive)
            throw new ArgumentOutOfRangeException(nameof(id), id, $"Event id must be in [{min},{maxExclusive}).");
    }
}
