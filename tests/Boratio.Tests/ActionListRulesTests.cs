using Boratio.Core;

namespace Boratio.Tests;

public class ActionListRulesTests
{
    private static readonly Guid Anna = Guid.NewGuid();
    private static readonly Guid Ben = Guid.NewGuid();

    /// <summary>Builds a live list; numbers are 1, 2, 3, ...</summary>
    private static List<ActionInfo> List(params (Guid Author, ActionType Type, bool Undone)[] items)
        => items.Select((x, i) => new ActionInfo(i + 1, x.Author, x.Type, x.Undone)).ToList();

    private static (Guid, ActionType, bool) S(Guid author, bool undone = false) => (author, ActionType.Stroke, undone);

    private static List<ActionInfo> Strokes(Guid author, int count)
        => Enumerable.Range(1, count).Select(i => new ActionInfo(i, author, ActionType.Stroke, false)).ToList();

    // ---------------------------------------------------------------- undo / redo

    [Fact]
    public void Undo_takes_back_the_own_latest_action_not_somebody_elses()
    {
        var live = List(S(Anna), S(Ben), S(Anna), S(Ben));

        Assert.Equal(3, ActionListRules.UndoTarget(live, Anna));
        Assert.Equal(4, ActionListRules.UndoTarget(live, Ben));
    }

    [Fact]
    public void Undo_walks_backwards_through_own_actions()
    {
        var live = List(S(Anna), S(Anna), S(Ben), S(Anna, undone: true));

        Assert.Equal(2, ActionListRules.UndoTarget(live, Anna));
    }

    [Fact]
    public void Nothing_to_undo_without_own_active_actions()
    {
        Assert.Null(ActionListRules.UndoTarget(List(S(Ben), S(Anna, undone: true)), Anna));
        Assert.Null(ActionListRules.UndoTarget([], Anna));
    }

    [Fact]
    public void Undo_reaches_exactly_fifty_own_actions_back()
    {
        var live = Strokes(Anna, 60);
        var undone = new List<long>();
        while (ActionListRules.UndoTarget(live, Anna) is { } seq)
        {
            undone.Add(seq);
            live[(int)seq - 1] = live[(int)seq - 1] with { Undone = true };
        }

        Assert.Equal(ActionListRules.UndoDepth, undone.Count);
        Assert.Equal(60, undone[0]);
        Assert.Equal(11, undone[^1]);
    }

    [Fact]
    public void Redo_brings_back_in_original_order()
    {
        var live = List(S(Anna), S(Anna, undone: true), S(Ben, undone: true), S(Anna, undone: true));

        Assert.Equal(2, ActionListRules.RedoTarget(live, Anna));
        Assert.Equal(3, ActionListRules.RedoTarget(live, Ben));
        Assert.Null(ActionListRules.RedoTarget(List(S(Anna)), Anna));
    }

    [Fact]
    public void Redo_stack_contains_only_own_undone_actions()
    {
        var live = List(S(Anna), S(Anna, undone: true), S(Ben, undone: true), S(Anna, undone: true));

        Assert.Equal([2L, 4L], ActionListRules.RedoStack(live, Anna));
    }

    [Fact]
    public void Clear_and_erase_are_undone_like_any_other_action()
    {
        var live = List(S(Ben), (Anna, ActionType.Erase, false), (Anna, ActionType.Clear, false));

        Assert.Equal(3, ActionListRules.UndoTarget(live, Anna));
    }

    // ---------------------------------------------------------------- freezing

    [Fact]
    public void Small_boards_are_not_frozen()
    {
        Assert.Null(ActionListRules.PlanFreeze(Strokes(Anna, 249)));
        Assert.Null(ActionListRules.PlanFreeze(Strokes(Anna, 50 + 249)));
    }

    [Fact]
    public void Everything_older_than_the_undoable_actions_freezes_in_a_batch()
    {
        var plan = ActionListRules.PlanFreeze(Strokes(Anna, 300));

        Assert.NotNull(plan);
        Assert.Equal(250, plan.UpToSeq);
        Assert.Equal(Enumerable.Range(1, 250).Select(i => (long)i), plan.Keep);
        Assert.False(plan.DropEarlierChunks);
    }

    [Fact]
    public void The_last_fifty_actions_of_every_author_stay_live()
    {
        // Ben drew 10 strokes long ago, then Anna 400.
        var live = Strokes(Ben, 10).Concat(Strokes(Anna, 400).Select(a => a with { Seq = a.Seq + 10 })).ToList();

        // Ben can still undo his: nothing before them may freeze, and that is no full batch.
        Assert.Null(ActionListRules.PlanFreeze(live));
    }

    [Fact]
    public void A_quiet_member_does_not_block_freezing_forever()
    {
        var live = Strokes(Ben, 10)
            .Concat(Strokes(Anna, ActionListRules.LiveWindow + ActionListRules.FreezeBatch).Select(a => a with { Seq = a.Seq + 10 }))
            .ToList();

        var plan = ActionListRules.PlanFreeze(live);

        Assert.NotNull(plan);
        Assert.Equal(live.Count - ActionListRules.LiveWindow, plan.Keep.Count);
        Assert.Equal(live.Count - ActionListRules.LiveWindow, plan.UpToSeq);
        // Afterwards the list is back at its limit and Ben's old strokes are frozen.
        Assert.Null(ActionListRules.UndoTarget(live.Where(a => a.Seq > plan.UpToSeq).ToList(), Ben));
    }

    [Fact]
    public void Undone_actions_are_dropped_when_frozen()
    {
        var live = Strokes(Anna, 300);
        live[4] = live[4] with { Undone = true }; // possible only through the window rule, but must be safe

        var plan = ActionListRules.PlanFreeze(live);

        Assert.NotNull(plan);
        Assert.DoesNotContain(5L, plan.Keep);
        Assert.Equal(249, plan.Keep.Count);
    }

    [Fact]
    public void A_frozen_clear_drops_everything_before_it()
    {
        var live = Strokes(Anna, 300);
        live[99] = live[99] with { Type = ActionType.Clear };

        var plan = ActionListRules.PlanFreeze(live);

        Assert.NotNull(plan);
        Assert.True(plan.DropEarlierChunks);
        Assert.Equal(Enumerable.Range(101, 150).Select(i => (long)i), plan.Keep);
        Assert.Equal(250, plan.UpToSeq);
    }

    [Fact]
    public void An_undone_clear_wipes_nothing()
    {
        var live = Strokes(Anna, 300);
        live[99] = live[99] with { Type = ActionType.Clear, Undone = true };

        var plan = ActionListRules.PlanFreeze(live);

        Assert.NotNull(plan);
        Assert.False(plan.DropEarlierChunks);
        Assert.Equal(249, plan.Keep.Count);
    }

    // ---------------------------------------------------------------- chunks

    [Theory]
    [InlineData(new[] { 250, 250, 250 }, 0)]
    [InlineData(new[] { 250, 250, 250, 250 }, 4)]
    [InlineData(new[] { 1000, 250, 250, 250 }, 0)]
    [InlineData(new[] { 1000, 1000, 1000, 1000 }, 4)]
    [InlineData(new[] { 4000, 1000, 250, 250, 250, 300 }, 4)]
    [InlineData(new[] { 16000, 16000, 16000, 16000 }, 0)]
    public void Equally_sized_chunks_are_merged(int[] counts, int expected)
    {
        Assert.Equal(expected, ActionListRules.ChunksToMerge(counts));
    }

    [Fact]
    public void A_board_with_a_hundred_thousand_actions_has_few_chunks()
    {
        var chunks = new List<int>();
        for (var i = 0; i < 400; i++)
        {
            chunks.Add(250);
            while (ActionListRules.ChunksToMerge(chunks) is var n and > 0)
            {
                var sum = chunks.TakeLast(n).Sum();
                chunks.RemoveRange(chunks.Count - n, n);
                chunks.Add(sum);
            }
        }

        Assert.Equal(100_000, chunks.Sum());
        Assert.True(chunks.Count <= 12, $"{chunks.Count} chunks");
    }

    [Fact]
    public void Chunk_codec_round_trips_and_merges()
    {
        ChunkAction[] first =
        [
            new(ActionType.Stroke, 3, 12.5f, PointCodec.Encode([new BoardPoint(1, 2), new BoardPoint(3, 4)])),
            new(ActionType.Erase, 0, 900f, PointCodec.Encode([new BoardPoint(12000, 16000)])),
        ];
        ChunkAction[] second = [new(ActionType.Stroke, 9, 1f, PointCodec.Encode([new BoardPoint(7, 8)]))];

        var merged = ChunkCodec.Decode(ChunkCodec.Merge([ChunkCodec.Encode(first), ChunkCodec.Encode(second)]));

        Assert.Equal(3, merged.Count);
        foreach (var (expected, actual) in first.Concat(second).Zip(merged))
        {
            Assert.Equal((expected.Type, expected.Color, expected.Width), (actual.Type, actual.Color, actual.Width));
            Assert.Equal(expected.Points, actual.Points);
        }
    }

    [Fact]
    public void Chunk_codec_rejects_damaged_data()
    {
        var data = ChunkCodec.Encode([new ChunkAction(ActionType.Stroke, 1, 2f, PointCodec.Encode([new BoardPoint(1, 2)]))]);

        Assert.Throws<FormatException>(() => ChunkCodec.Decode(data.AsSpan(0, data.Length - 1)));
        Assert.Throws<FormatException>(() => ChunkCodec.Decode(new byte[] { 99 }));
    }
}
