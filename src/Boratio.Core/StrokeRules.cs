namespace Boratio.Core;

public enum ActionType
{
    /// <summary>A pen stroke.</summary>
    Stroke = 1,

    /// <summary>A sponge trail: wipes whatever lies below it (drawn earlier in the list).</summary>
    Erase = 2,

    /// <summary>A picture at a fixed place (see <see cref="ImageRules"/>).</summary>
    Image = 3,

    /// <summary>Wipes the whole board.</summary>
    Clear = 4,
}

/// <summary>Limits and validation for actions sent by clients. Never trust the client.</summary>
public static class StrokeRules
{
    public const int PaletteSize = 10;
    public const int MaxPointsPerStroke = 5000;
    public const int MaxPointsPerProgressBatch = 1000;

    /// <summary>Stroke width in board units (the sponge is the widest tool).</summary>
    public const float MinWidth = 0.5f;
    public const float MaxWidth = 16000f;

    /// <summary>Checks a finished action. </summary>
    /// <returns>null if valid, otherwise a short reason.</returns>
    public static string? Validate(BoardFormat format, ActionType type, int color, float width, ReadOnlySpan<byte> points)
    {
        switch (type)
        {
            case ActionType.Clear:
                return points.Length == 0 ? null : "clear takes no points";
            case ActionType.Stroke:
            case ActionType.Erase:
                return ValidatePath(format, color, width, points, MaxPointsPerStroke);
            case ActionType.Image:
                return ImageRules.Validate(format, width, points);
            default:
                return "unsupported action";
        }
    }

    /// <summary>Checks a batch of points of a stroke or sponge trail that is still being drawn.</summary>
    public static string? ValidateProgress(BoardFormat format, ActionType type, int color, float width, ReadOnlySpan<byte> points)
        => type is ActionType.Stroke or ActionType.Erase
            ? ValidatePath(format, color, width, points, MaxPointsPerProgressBatch)
            : "unsupported action";

    private static string? ValidatePath(BoardFormat format, int color, float width, ReadOnlySpan<byte> points, int maxPoints)
    {
        if (color < 0 || color >= PaletteSize) return "color out of range";
        if (float.IsNaN(width) || width < MinWidth || width > MaxWidth) return "width out of range";
        if (points.Length % PointCodec.BytesPerPoint != 0) return "malformed point data";

        var count = PointCodec.Count(points);
        if (count == 0) return "no points";
        if (count > maxPoints) return "too many points";

        var (w, h) = BoardGeometry.Size(format);
        foreach (var p in PointCodec.Decode(points))
        {
            if (p.X > w || p.Y > h) return "point outside board";
        }
        return null;
    }
}
