namespace Boratio.Core;

public enum BoardFormat
{
    Portrait = 0,
    Landscape = 1,
}

/// <summary>
/// Boards have a fixed size in integer board units. The resolution is chosen so that at the
/// maximum zoom (10x) one unit is roughly one device pixel on a phone, and every coordinate
/// fits into an unsigned 16-bit integer.
/// </summary>
public static class BoardGeometry
{
    public const int ShortSide = 12000;
    public const int LongSide = 16000;

    public static (int Width, int Height) Size(BoardFormat format) => format switch
    {
        BoardFormat.Portrait => (ShortSide, LongSide),
        BoardFormat.Landscape => (LongSide, ShortSide),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
}
