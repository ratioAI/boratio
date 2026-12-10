using System.Buffers.Binary;

namespace Boratio.Core;

public readonly record struct ChunkAction(ActionType Type, int Color, float Width, byte[] Points);

/// <summary>
/// Binary format of a frozen chunk, read directly by the browser:
/// one version byte, then per action
///   type (1 byte), colour (1 byte), width (float32 LE), point count (uint16 LE), points (4 bytes each).
/// A picture is stored the same way: its 24 bytes of data count as six points.
/// Chunks can be merged by concatenating their records.
/// </summary>
public static class ChunkCodec
{
    public const byte Version = 1;
    private const int RecordHeader = 8;

    public static byte[] Encode(IEnumerable<ChunkAction> actions)
    {
        using var stream = new MemoryStream();
        stream.WriteByte(Version);
        Span<byte> header = stackalloc byte[RecordHeader];
        foreach (var a in actions)
        {
            var count = PointCodec.Count(a.Points);
            if (count > ushort.MaxValue) throw new ArgumentException("Too many points for one action.");
            header[0] = (byte)a.Type;
            header[1] = (byte)a.Color;
            BinaryPrimitives.WriteSingleLittleEndian(header[2..], a.Width);
            BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)count);
            stream.Write(header);
            stream.Write(a.Points, 0, count * PointCodec.BytesPerPoint);
        }
        return stream.ToArray();
    }

    public static List<ChunkAction> Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < 1 || data[0] != Version) throw new FormatException("Unknown chunk version.");
        var result = new List<ChunkAction>();
        var pos = 1;
        while (pos < data.Length)
        {
            if (pos + RecordHeader > data.Length) throw new FormatException("Truncated chunk.");
            var type = (ActionType)data[pos];
            var color = data[pos + 1];
            var width = BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 2)..]);
            var bytes = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 6)..]) * PointCodec.BytesPerPoint;
            pos += RecordHeader;
            if (pos + bytes > data.Length) throw new FormatException("Truncated chunk.");
            result.Add(new ChunkAction(type, color, width, data.Slice(pos, bytes).ToArray()));
            pos += bytes;
        }
        return result;
    }

    /// <summary>Joins chunks (oldest first) into one without decoding them.</summary>
    public static byte[] Merge(IEnumerable<byte[]> chunks)
    {
        using var stream = new MemoryStream();
        stream.WriteByte(Version);
        foreach (var chunk in chunks)
        {
            if (chunk.Length < 1 || chunk[0] != Version) throw new FormatException("Unknown chunk version.");
            stream.Write(chunk, 1, chunk.Length - 1);
        }
        return stream.ToArray();
    }
}
