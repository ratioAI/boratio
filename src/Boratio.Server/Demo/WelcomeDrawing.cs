using Boratio.Core;

namespace Boratio.Server.Demo;

/// <summary>What a new demo board shows, so that nobody starts on an empty page: a smiling face.</summary>
public static class WelcomeDrawing
{
    public const int Color = 7;       // the blue of the pen palette
    public const float Width = 120f;  // board units, a medium pen on a phone

    // The face as offsets from its centre, in board units. The points are uneven on purpose,
    // so that the face looks drawn by hand rather than computed.
    private static readonly (int X, int Y)[][] Sketch =
    [
        [ // outline, ending a little inside its start
            (-284, -1712), (-528, -1634), (-845, -1468), (-1114, -1239), (-1292, -1037), (-1478, -693), (-1604, -381),
            (-1636, -117), (-1677, 193), (-1617, 583), (-1459, 965), (-1298, 1218), (-1029, 1493), (-727, 1680),
            (-463, 1780), (-149, 1818), (175, 1802), (489, 1717), (737, 1637), (1030, 1448), (1315, 1165),
            (1509, 876), (1635, 613), (1713, 274), (1733, -71), (1612, -534), (1521, -747), (1335, -1017),
            (1028, -1315), (827, -1429), (481, -1571), (287, -1623), (-92, -1617), (-373, -1554), (-574, -1479),
        ],
        [ // mouth
            (-988, 338), (-805, 597), (-611, 783), (-416, 906), (-216, 969), (7, 996), (179, 938),
            (372, 797), (591, 644), (760, 463), (960, 219),
        ],
        [ // left eye
            (-640, -790), (-606, -590), (-628, -365),
        ],
        [ // right eye
            (548, -735), (590, -540), (575, -385),
        ],
    ];

    public static IReadOnlyList<BoardPoint[]> Strokes(BoardFormat format)
    {
        var (width, height) = BoardGeometry.Size(format);
        var centerX = width / 2;
        var centerY = height * 2 / 5; // a little above the middle of the board
        return Sketch.Select(stroke => stroke.Select(OnBoard).ToArray()).ToArray();

        BoardPoint OnBoard((int X, int Y) offset) => new((ushort)(centerX + offset.X), (ushort)(centerY + offset.Y));
    }
}
