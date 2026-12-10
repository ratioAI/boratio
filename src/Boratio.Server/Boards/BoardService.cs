using System.Collections.Concurrent;
using Boratio.Core;
using Boratio.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Boratio.Server.Boards;

public sealed record ActionDto(
    long Seq, Guid ClientId, Guid AuthorId, int Type, int Color, float Width, byte[] Points);

public sealed record BoardState(
    int BoardId, string Name, int Width, int Height,
    long FrozenSeq, IReadOnlyList<int> Chunks, IReadOnlyList<ActionDto> Actions,
    bool CanUndo, bool CanRedo, BoardInfo Info);

public sealed record ActionInput(Guid ClientId, int Type, int Color, float Width, byte[] Points);

public sealed record CommitResult(long Seq, ActionDto? Added);

public sealed record HistoryResult(long RemovedSeq, ActionDto? Restored, bool CanUndo, bool CanRedo);

public sealed class BoardException(string message) : Exception(message);

/// <summary>One lock per board: changes to a board's action list happen strictly one after another.</summary>
public sealed class BoardLocks
{
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _locks = new();

    public async Task<IDisposable> EnterAsync(int boardId)
    {
        var gate = _locks.GetOrAdd(boardId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}

/// <summary>Reads and changes the action list of a board. The rules themselves live in Boratio.Core.</summary>
public sealed class BoardService(BoratioDb db, ImageStore images)
{
    private static ActionDto ToDto(ActionEntity a)
        => new(a.Seq, a.ClientId, a.AuthorId, (int)a.Type, a.Color, a.Width, a.Points);

    public Task<BoardEntity?> FindBoardAsync(int boardId)
        => db.Boards.AsNoTracking().FirstOrDefaultAsync(b => b.Id == boardId);

    private Task<List<ActionInfo>> LiveInfoAsync(int boardId)
        => db.Actions.AsNoTracking()
            .Where(a => a.BoardId == boardId)
            .OrderBy(a => a.Seq)
            .Select(a => new ActionInfo(a.Seq, a.AuthorId, a.Type, a.Undone))
            .ToListAsync();

    public async Task<BoardState> GetStateAsync(int boardId, Guid author, BoardInfo people)
    {
        var board = await FindBoardAsync(boardId) ?? throw new BoardException("Board nicht gefunden.");
        var chunks = await db.Chunks.AsNoTracking()
            .Where(c => c.BoardId == boardId).OrderBy(c => c.Number).Select(c => c.Number).ToListAsync();
        var actions = await db.Actions.AsNoTracking()
            .Where(a => a.BoardId == boardId && !a.Undone).OrderBy(a => a.Seq).ToListAsync();
        var info = await LiveInfoAsync(boardId);
        var (w, h) = BoardGeometry.Size(board.Format);
        return new BoardState(
            board.Id, board.Name, w, h, board.FrozenSeq, chunks, actions.Select(ToDto).ToList(),
            ActionListRules.UndoTarget(info, author) is not null,
            ActionListRules.RedoTarget(info, author) is not null, people);
    }

    private Task TouchAsync(int boardId)
        => db.Boards.Where(b => b.Id == boardId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.ChangedUtc, DateTime.UtcNow));

    public Task<byte[]?> GetChunkAsync(int boardId, int number)
        => db.Chunks.AsNoTracking()
            .Where(c => c.BoardId == boardId && c.Number == number).Select(c => c.Data).FirstOrDefaultAsync();

    /// <summary>Appends an action. Sending the same action again returns the number it already has.</summary>
    public async Task<CommitResult> CommitAsync(int boardId, BoardFormat format, Guid author, ActionInput input)
    {
        if (input is null || input.ClientId == Guid.Empty || input.Points is null)
            throw new BoardException("Ungültige Aktion.");
        var type = (ActionType)input.Type;
        if (StrokeRules.Validate(format, type, input.Color, input.Width, input.Points) is { } error)
            throw new BoardException($"Ungültige Aktion ({error}).");

        var existing = await db.Actions.AsNoTracking().FirstOrDefaultAsync(a => a.ClientId == input.ClientId);
        if (existing is not null) return new CommitResult(existing.Seq, null);

        // A picture has to be uploaded for this board first, and each upload can be placed once.
        ImageEntity? image = null;
        if (type == ActionType.Image && ImageRules.TryDecode(input.Points, out var placement))
        {
            image = await images.FindWaitingAsync(boardId, placement.ImageId)
                ?? throw new BoardException("Das Bild ist nicht mehr vorhanden. Bitte wähle es noch einmal aus.");
        }

        // A new action ends the possibility to redo: what the author had taken back is gone for good.
        var info = await LiveInfoAsync(boardId);
        var stale = ActionListRules.RedoStack(info, author);
        List<Guid> gone = [];
        if (stale.Count > 0)
        {
            gone = await ImageIdsAsync(db.Actions.Where(a => stale.Contains(a.Seq)));
            await db.Actions.Where(a => stale.Contains(a.Seq)).ExecuteDeleteAsync();
        }
        if (image is not null) image.Used = true;

        var entity = new ActionEntity
        {
            BoardId = boardId,
            ClientId = input.ClientId,
            AuthorId = author,
            Type = type,
            Color = type == ActionType.Stroke ? input.Color : 0,
            Width = type == ActionType.Clear ? 0 : input.Width,
            Points = input.Points,
            CreatedUtc = DateTime.UtcNow,
        };
        db.Actions.Add(entity);
        await db.SaveChangesAsync();
        await TouchAsync(boardId);
        await images.RemoveAsync(boardId, gone);

        await FreezeAsync(boardId);
        return new CommitResult(entity.Seq, ToDto(entity));
    }

    private static async Task<List<Guid>> ImageIdsAsync(IQueryable<ActionEntity> actions)
        => ImageStore.IdsOf((await actions.AsNoTracking()
            .Where(a => a.Type == ActionType.Image).Select(a => a.Points).ToListAsync())
            .Select(points => (ActionType.Image, points)));

    public async Task<HistoryResult> UndoAsync(int boardId, Guid author)
    {
        var info = await LiveInfoAsync(boardId);
        var target = ActionListRules.UndoTarget(info, author);
        if (target is { } seq)
        {
            await db.Actions.Where(a => a.Seq == seq).ExecuteUpdateAsync(s => s.SetProperty(a => a.Undone, true));
            await TouchAsync(boardId);
            info = await LiveInfoAsync(boardId);
        }
        return new HistoryResult(target ?? 0, null,
            ActionListRules.UndoTarget(info, author) is not null,
            ActionListRules.RedoTarget(info, author) is not null);
    }

    public async Task<HistoryResult> RedoAsync(int boardId, Guid author)
    {
        var info = await LiveInfoAsync(boardId);
        ActionDto? restored = null;
        if (ActionListRules.RedoTarget(info, author) is { } seq)
        {
            await db.Actions.Where(a => a.Seq == seq).ExecuteUpdateAsync(s => s.SetProperty(a => a.Undone, false));
            await TouchAsync(boardId);
            restored = ToDto(await db.Actions.AsNoTracking().FirstAsync(a => a.Seq == seq));
            info = await LiveInfoAsync(boardId);
        }
        return new HistoryResult(0, restored,
            ActionListRules.UndoTarget(info, author) is not null,
            ActionListRules.RedoTarget(info, author) is not null);
    }

    /// <summary>Moves old actions out of the live list into an immutable chunk, if a batch is due.</summary>
    private async Task FreezeAsync(int boardId)
    {
        var plan = ActionListRules.PlanFreeze(await LiveInfoAsync(boardId));
        if (plan is null) return;

        await using var tx = await db.Database.BeginTransactionAsync();
        var board = await db.Boards.FirstAsync(b => b.Id == boardId);

        // Pictures whose actions are dropped here (taken back, or wiped by a "clear") lose their files.
        var kept = plan.Keep.ToHashSet();
        var gone = ImageStore.IdsOf((await db.Actions.AsNoTracking()
            .Where(a => a.BoardId == boardId && a.Seq <= plan.UpToSeq && a.Type == ActionType.Image)
            .Select(a => new { a.Seq, a.Points }).ToListAsync())
            .Where(a => !kept.Contains(a.Seq)).Select(a => (ActionType.Image, a.Points)));

        if (plan.DropEarlierChunks)
        {
            foreach (var data in await db.Chunks.AsNoTracking().Where(c => c.BoardId == boardId).Select(c => c.Data).ToListAsync())
                gone.AddRange(ImageStore.IdsOf(ChunkCodec.Decode(data).Select(a => (a.Type, a.Points))));
            await db.Chunks.Where(c => c.BoardId == boardId).ExecuteDeleteAsync();
        }

        if (plan.Keep.Count > 0)
        {
            var keep = plan.Keep.ToHashSet();
            var rows = await db.Actions.AsNoTracking()
                .Where(a => a.BoardId == boardId && a.Seq <= plan.UpToSeq).OrderBy(a => a.Seq).ToListAsync();
            var data = ChunkCodec.Encode(rows.Where(a => keep.Contains(a.Seq))
                .Select(a => new ChunkAction(a.Type, a.Color, a.Width, a.Points)));
            db.Chunks.Add(new ChunkEntity { BoardId = boardId, Number = board.NextChunk++, Count = keep.Count, Data = data });
        }

        board.FrozenSeq = plan.UpToSeq;
        await db.SaveChangesAsync();
        await db.Actions.Where(a => a.BoardId == boardId && a.Seq <= plan.UpToSeq).ExecuteDeleteAsync();

        // Keep the number of chunks small by merging equally sized ones.
        for (;;)
        {
            var chunks = await db.Chunks.Where(c => c.BoardId == boardId).OrderBy(c => c.Number)
                .Select(c => new { c.Id, c.Count }).ToListAsync();
            var n = ActionListRules.ChunksToMerge(chunks.Select(c => c.Count).ToList());
            if (n == 0) break;

            var ids = chunks.TakeLast(n).Select(c => c.Id).ToList();
            var parts = await db.Chunks.AsNoTracking().Where(c => ids.Contains(c.Id)).OrderBy(c => c.Number).ToListAsync();
            await db.Chunks.Where(c => ids.Contains(c.Id)).ExecuteDeleteAsync();
            db.Chunks.Add(new ChunkEntity
            {
                BoardId = boardId,
                Number = board.NextChunk++,
                Count = parts.Sum(p => p.Count),
                Data = ChunkCodec.Merge(parts.Select(p => p.Data)),
            });
            await db.SaveChangesAsync();
        }

        await tx.CommitAsync();
        await images.RemoveAsync(boardId, gone);
    }
}
