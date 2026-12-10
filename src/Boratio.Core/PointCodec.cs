using System.Buffers.Binary;

namespace Boratio.Core;

public readonly record struct BoardPoint(ushort X, ushort Y);

/// <summary>
/// Points travel and are stored as a flat byte array: x0, y0, x1, y1, ... each an unsigned
/// 16-bit little-endian integer in board units. This matches a Uint16Array in the browser.
/// </summary>
public static class PointCodec
{
    public const int BytesPerPoint = 4;

    public static byte[] Encode(ReadOnlySpan<BoardPoint> points)
    {
        var bytes = new byte[points.Length * BytesPerPoint];
        for (var i = 0; i < points.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 4, 2), points[i].X);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 4 + 2, 2), points[i].Y);
        }
        return bytes;
    }

    public static BoardPoint[] Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length % BytesPerPoint != 0)
            throw new FormatException("Point data length must be a multiple of 4 bytes.");

        var points = new BoardPoint[bytes.Length / BytesPerPoint];
        for (var i = 0; i < points.Length; i++)
        {
            points[i] = new BoardPoint(
                BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(i * 4, 2)),
                BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(i * 4 + 2, 2)));
        }
        return points;
    }

    public static int Count(ReadOnlySpan<byte> bytes) => bytes.Length / BytesPerPoint;
}
