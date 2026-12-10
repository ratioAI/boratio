using System.Buffers.Binary;

namespace Boratio.Core;

/// <summary>Where a picture lies on the board: its centre and size in board units.</summary>
public readonly record struct ImagePlacement(Guid ImageId, int CenterX, int CenterY, int Width, int Height);

/// <summary>
/// A picture is an action like any other, so the sponge, undo and freezing treat it the same way.
/// Its data travels in the fields every action has: the rotation (radians) in "width", and in
/// "points" 24 bytes = centre x, centre y, width, height (unsigned 16-bit little-endian, like
/// points) followed by the 16 bytes of the picture's id in the order they are written as text.
/// Once stored, a placement never changes.
/// </summary>
public static class ImageRules
{
    public const int DataBytes = 24;

    /// <summary>Sides of a placed picture, in board units.</summary>
    public const int MinSide = 40;
    public const int MaxSide = 2 * BoardGeometry.LongSide;

    /// <summary>Rotation in radians; a little more than half a turn to both sides is accepted.</summary>
    public const float MaxRotation = 3.15f;

    /// <summary>Upper limit for an uploaded picture file.</summary>
    public const int MaxFileBytes = 4 * 1024 * 1024;

    public static byte[] Encode(ImagePlacement p)
    {
        var bytes = new byte[DataBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0), checked((ushort)p.CenterX));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), checked((ushort)p.CenterY));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), checked((ushort)p.Width));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), checked((ushort)p.Height));
        p.ImageId.TryWriteBytes(bytes.AsSpan(8), bigEndian: true, out _);
        return bytes;
    }

    public static bool TryDecode(ReadOnlySpan<byte> data, out ImagePlacement placement)
    {
        placement = default;
        if (data.Length != DataBytes) return false;
        placement = new ImagePlacement(
            new Guid(data.Slice(8, 16), bigEndian: true),
            BinaryPrimitives.ReadUInt16LittleEndian(data),
            BinaryPrimitives.ReadUInt16LittleEndian(data[2..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[4..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[6..]));
        return true;
    }

    /// <returns>null if valid, otherwise a short reason.</returns>
    public static string? Validate(BoardFormat format, float rotation, ReadOnlySpan<byte> data)
    {
        if (!TryDecode(data, out var p)) return "malformed image data";
        if (p.ImageId == Guid.Empty) return "no image";
        if (float.IsNaN(rotation) || rotation < -MaxRotation || rotation > MaxRotation) return "rotation out of range";
        if (p.Width < MinSide || p.Height < MinSide || p.Width > MaxSide || p.Height > MaxSide) return "image size out of range";

        var (w, h) = BoardGeometry.Size(format);
        if (p.CenterX > w || p.CenterY > h) return "image outside board";
        return null;
    }
}
