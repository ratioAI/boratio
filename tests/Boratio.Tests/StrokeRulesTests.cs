using Boratio.Core;

namespace Boratio.Tests;

public class StrokeRulesTests
{
    private const ActionType Pen = ActionType.Stroke;

    private static byte[] Points(params (int X, int Y)[] points)
        => PointCodec.Encode(points.Select(p => new BoardPoint((ushort)p.X, (ushort)p.Y)).ToArray());

    [Fact]
    public void Codec_round_trips_points()
    {
        BoardPoint[] points = [new(0, 0), new(12000, 16000), new(513, 65535)];

        var decoded = PointCodec.Decode(PointCodec.Encode(points));

        Assert.Equal(points, decoded);
    }

    [Fact]
    public void Codec_is_little_endian_like_a_browser_Uint16Array()
    {
        var bytes = PointCodec.Encode([new BoardPoint(0x0102, 0x0304)]);

        Assert.Equal(new byte[] { 0x02, 0x01, 0x04, 0x03 }, bytes);
    }

    [Fact]
    public void Codec_rejects_truncated_data()
    {
        Assert.Throws<FormatException>(() => PointCodec.Decode(new byte[6]));
    }

    [Fact]
    public void Portrait_and_landscape_swap_sides()
    {
        Assert.Equal((12000, 16000), BoardGeometry.Size(BoardFormat.Portrait));
        Assert.Equal((16000, 12000), BoardGeometry.Size(BoardFormat.Landscape));
    }

    [Fact]
    public void Valid_stroke_and_sponge_trail_are_accepted()
    {
        Assert.Null(StrokeRules.Validate(BoardFormat.Portrait, Pen, 3, 40f, Points((10, 10), (12000, 16000))));
        Assert.Null(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Erase, 0, 2500f, Points((10, 10))));
    }

    [Fact]
    public void Clear_takes_no_points()
    {
        Assert.Null(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Clear, 0, 0f, []));
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Clear, 0, 0f, Points((1, 1))));
    }

    [Fact]
    public void Unknown_action_types_are_rejected()
    {
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, (ActionType)0, 0, 40f, Points((1, 1))));
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, (ActionType)77, 0, 40f, Points((1, 1))));
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Image, 0, 40f, Points((1, 1))));
        Assert.NotNull(StrokeRules.ValidateProgress(BoardFormat.Portrait, ActionType.Clear, 0, 40f, Points((1, 1))));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10)]
    public void Color_outside_palette_is_rejected(int color)
    {
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, Pen, color, 40f, Points((1, 1))));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-5f)]
    [InlineData(16001f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void Width_outside_limits_is_rejected(float width)
    {
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, Pen, 0, width, Points((1, 1))));
    }

    [Fact]
    public void The_largest_sponge_is_accepted_on_a_phone_held_sideways()
    {
        // 70 px on screen while a whole portrait board fits into about 210 px of height.
        var width = 70f / (210f / BoardGeometry.LongSide);

        Assert.Null(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Erase, 0, width, Points((1, 1))));
    }

    [Fact]
    public void Empty_and_malformed_point_data_is_rejected()
    {
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, Pen, 0, 40f, []));
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, Pen, 0, 40f, new byte[5]));
    }

    [Fact]
    public void Points_outside_the_board_are_rejected_per_format()
    {
        var points = Points((15000, 100));

        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, Pen, 0, 40f, points));
        Assert.Null(StrokeRules.Validate(BoardFormat.Landscape, Pen, 0, 40f, points));
    }

    [Fact]
    public void Too_many_points_are_rejected()
    {
        var full = new byte[StrokeRules.MaxPointsPerStroke * PointCodec.BytesPerPoint];
        var tooMany = new byte[(StrokeRules.MaxPointsPerStroke + 1) * PointCodec.BytesPerPoint];

        Assert.Null(StrokeRules.Validate(BoardFormat.Portrait, Pen, 0, 40f, full));
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, Pen, 0, 40f, tooMany));
        Assert.NotNull(StrokeRules.ValidateProgress(BoardFormat.Portrait, Pen, 0, 40f, full));
    }
}
