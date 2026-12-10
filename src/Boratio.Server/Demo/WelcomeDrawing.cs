using System.Numerics;
using Boratio.Core;

namespace Boratio.Server.Demo;

/// <summary>What a new demo board shows, so that nobody starts on an empty page: a smiling face.</summary>
public static class WelcomeDrawing
{
    public const int Color = 7;       // the blue of the pen palette
    public const float Width = 120f;  // board units, a medium pen on a phone

    private const float FaceRadius = 1800f;
    private const int DegreesPerPoint = 6;

    public static IReadOnlyList<BoardPoint[]> Strokes(BoardFormat format)
    {
        var (width, height) = BoardGeometry.Size(format);
        var center = new Vector2(width / 2f, height * 0.4f);
        return
        [
            Arc(center, FaceRadius, 0, 360),
            Arc(center, FaceRadius * 0.6f, 20, 160), // the mouth: y grows downwards
            Line(center + new Vector2(-600, -700), center + new Vector2(-600, -300)),
            Line(center + new Vector2(600, -700), center + new Vector2(600, -300)),
        ];
    }

    private static BoardPoint[] Arc(Vector2 center, float radius, int fromDegrees, int toDegrees)
    {
        var points = new List<BoardPoint>();
        for (var degrees = fromDegrees; degrees <= toDegrees; degrees += DegreesPerPoint)
        {
            var (sin, cos) = MathF.SinCos(degrees * MathF.PI / 180f);
            points.Add(Point(center + new Vector2(cos, sin) * radius));
        }
        return [.. points];
    }

    private static BoardPoint[] Line(Vector2 from, Vector2 to) => [Point(from), Point(to)];

    private static BoardPoint Point(Vector2 p) => new((ushort)MathF.Round(p.X), (ushort)MathF.Round(p.Y));
}
