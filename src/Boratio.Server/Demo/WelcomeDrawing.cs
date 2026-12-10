using System.Numerics;
using Boratio.Core;

namespace Boratio.Server.Demo;

/// <summary>What a new demo board shows, so that nobody starts on an empty page: a smiling face.</summary>
public static class WelcomeDrawing
{
    public const int Color = 7;       // the blue of the pen palette
    public const float Width = 120f;  // board units, a medium pen on a phone

    // Sizes in board units; the eyes are measured from the centre of the face.
    private const float FaceRadius = 1800f;
    private const float MouthRadius = 1080f;
    private const float EyeOffset = 600f;
    private const float EyeTop = -700f;
    private const float EyeBottom = -300f;
    private const int DegreesPerPoint = 6;

    public static IReadOnlyList<BoardPoint[]> Strokes(BoardFormat format)
    {
        var (width, height) = BoardGeometry.Size(format);
        var center = new Vector2(width / 2f, height * 0.4f); // a little above the middle of the board
        return
        [
            Arc(center, FaceRadius, 0, 360),
            Arc(center, MouthRadius, 20, 160), // y grows downwards, so this is the lower part of a circle
            Eye(center, -EyeOffset),
            Eye(center, EyeOffset),
        ];
    }

    private static BoardPoint[] Eye(Vector2 center, float x)
        => [Point(center + new Vector2(x, EyeTop)), Point(center + new Vector2(x, EyeBottom))];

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

    private static BoardPoint Point(Vector2 p) => new((ushort)MathF.Round(p.X), (ushort)MathF.Round(p.Y));
}
