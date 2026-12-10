namespace Boratio.Core;

/// <summary>What the rules need to know about one live (not yet frozen) action of a board.</summary>
public readonly record struct ActionInfo(long Seq, Guid Author, ActionType Type, bool Undone);

/// <summary>
/// Result of <see cref="ActionListRules.PlanFreeze"/>: all live actions up to <see cref="UpToSeq"/>
/// leave the live list. <see cref="Keep"/> go into a new immutable chunk; the rest (undone actions,
/// everything wiped by a "clear") is dropped for good.
/// </summary>
public sealed record FreezePlan(long UpToSeq, IReadOnlyList<long> Keep, bool DropEarlierChunks);

/// <summary>
/// A board is an ordered list of actions (stroke, erase, image, clear) that is replayed in order.
/// These rules decide what "undo" and "redo" refer to and which old actions get frozen.
///
/// Undo only ever takes back the author's own latest action that is still active, so an author's
/// undone actions are always the newest ones they made: together they form the redo stack.
/// A new action by the same author empties that stack.
/// </summary>
public static class ActionListRules
{
    /// <summary>How many of their own latest actions an author can take back.</summary>
    public const int UndoDepth = 50;

    /// <summary>Upper bound of live actions per board; beyond it even undoable actions freeze.</summary>
    public const int LiveWindow = 1500;

    /// <summary>Freezing happens in batches of at least this many actions.</summary>
    public const int FreezeBatch = 250;

    /// <param name="live">Live actions of one board ordered by Seq (including undone ones).</param>
    /// <returns>The action the author's next "undo" takes back, or null.</returns>
    public static long? UndoTarget(IReadOnlyList<ActionInfo> live, Guid author)
    {
        var rank = 0;
        for (var i = live.Count - 1; i >= 0 && rank < UndoDepth; i--)
        {
            if (live[i].Author != author) continue;
            if (!live[i].Undone) return live[i].Seq;
            rank++;
        }
        return null;
    }

    /// <returns>The action the author's next "redo" brings back, or null.</returns>
    public static long? RedoTarget(IReadOnlyList<ActionInfo> live, Guid author)
    {
        foreach (var a in live)
        {
            if (a.Author == author && a.Undone) return a.Seq;
        }
        return null;
    }

    /// <returns>The author's undone actions; they are deleted when the author adds a new action.</returns>
    public static IReadOnlyList<long> RedoStack(IReadOnlyList<ActionInfo> live, Guid author)
        => live.Where(a => a.Author == author && a.Undone).Select(a => a.Seq).ToList();

    /// <summary>
    /// Decides whether a batch of old actions should be frozen now. Only a prefix of the list can
    /// freeze (the order must stay intact). The prefix ends before the oldest action anybody can
    /// still undo, unless the live list has outgrown <see cref="LiveWindow"/>.
    /// </summary>
    public static FreezePlan? PlanFreeze(IReadOnlyList<ActionInfo> live)
    {
        if (live.Count < FreezeBatch) return null;

        // Oldest action that is among some author's latest UndoDepth actions.
        var seen = new Dictionary<Guid, int>();
        var firstProtected = live.Count;
        for (var i = live.Count - 1; i >= 0; i--)
        {
            var count = seen.GetValueOrDefault(live[i].Author);
            if (count >= UndoDepth) continue;
            seen[live[i].Author] = count + 1;
            firstProtected = i;
        }

        var end = firstProtected; // number of actions to freeze
        if (live.Count >= LiveWindow + FreezeBatch) end = Math.Max(end, live.Count - LiveWindow);
        if (end < FreezeBatch) return null;

        var lastClear = -1;
        for (var i = end - 1; i >= 0; i--)
        {
            if (live[i].Type == ActionType.Clear && !live[i].Undone) { lastClear = i; break; }
        }

        var keep = new List<long>();
        for (var i = lastClear + 1; i < end; i++)
        {
            if (!live[i].Undone && live[i].Type != ActionType.Clear) keep.Add(live[i].Seq);
        }
        return new FreezePlan(live[end - 1].Seq, keep, DropEarlierChunks: lastClear >= 0);
    }

    /// <summary>
    /// Chunks are merged like a log-structured store so that a board never consists of many small
    /// files: whenever the newest four chunks are of the same size class, they become one.
    /// </summary>
    /// <param name="counts">Number of actions per chunk, oldest first.</param>
    /// <returns>How many of the newest chunks to merge into one (0 = nothing to do).</returns>
    public static int ChunksToMerge(IReadOnlyList<int> counts)
    {
        const int fanOut = 4;
        if (counts.Count < fanOut) return 0;
        var tier = Tier(counts[^1]);
        if (tier >= 3) return 0;
        for (var i = 2; i <= fanOut; i++)
        {
            if (Tier(counts[^i]) != tier) return 0;
        }
        return fanOut;
    }

    private static int Tier(int count) => count switch
    {
        < 4 * FreezeBatch => 0,
        < 16 * FreezeBatch => 1,
        < 64 * FreezeBatch => 2,
        _ => 3,
    };
}
