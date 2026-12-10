using Boratio.Core;
using Boratio.Server.Boards;
using Boratio.Server.Users;
using Microsoft.AspNetCore.SignalR;

namespace Boratio.Server.Hubs;

/// <summary>
/// Realtime channel of a board. Clients call Join, then stream strokes in progress
/// (relayed, never stored) and commit finished actions (stored, numbered, broadcast).
/// Only signed-in members of a board get in.
/// </summary>
public sealed class BoardHub(
    BoardService boards, BoardDirectory directory, BoardLocks locks, Presence presence, Auth auth, LiveSessions live) : Hub
{
    private const string FormatKey = "format";
    private const string BoardKey = "board";
    private const string UserKey = "user";

    public static string Group(int boardId) => $"board:{boardId}";

    private Guid Author => (Guid)Context.Items[UserKey]!;

    public override async Task OnConnectedAsync()
    {
        var http = Context.GetHttpContext();
        var caller = http is null ? null : await auth.FindAsync(http);
        if (caller is null)
        {
            Context.Abort();
            return;
        }
        Context.Items[UserKey] = caller.Id;
        live.Add(caller.SessionId, Context);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        live.Remove(Context.ConnectionId);
        await LeaveCurrentAsync();
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>Opens a board and returns its complete current state.</summary>
    public async Task<BoardState> Join(int boardId)
    {
        var access = await directory.AccessAsync(boardId, Author);
        if (access is null) throw new HubException("Board nicht gefunden.");
        if (BoardRights.Check(BoardOperation.Use, access.IsMember, access.IsCreator) is { } denied)
            throw new HubException(denied);

        if (presence.Leave(Context.ConnectionId) is { } old && old != boardId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(old));
            await TellOthersAsync(old);
        }

        // Join the group while holding the board lock: nothing can slip through between
        // reading the state and receiving broadcasts.
        using (await locks.EnterAsync(boardId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, Group(boardId));
            presence.Enter(Context.ConnectionId, Author, boardId);
            Context.Items[BoardKey] = boardId;
            Context.Items[FormatKey] = access.Board.Format;

            var info = await directory.InfoAsync(boardId) ?? throw new HubException("Board nicht gefunden.");
            await Clients.OthersInGroup(Group(boardId)).SendAsync("boardInfo", info);
            return await Run(() => boards.GetStateAsync(boardId, Author, info));
        }
    }

    public async Task StrokeProgress(Guid strokeId, int type, int color, float width, byte[] points)
    {
        var (boardId, format) = RequireBoard();
        if (points is null || StrokeRules.ValidateProgress(format, (ActionType)type, color, width, points) is not null) return;
        await Clients.OthersInGroup(Group(boardId)).SendAsync("strokeProgress", strokeId, type, color, width, points, Author);
    }

    public async Task StrokeCancel(Guid strokeId)
    {
        var (boardId, _) = RequireBoard();
        await Clients.OthersInGroup(Group(boardId)).SendAsync("strokeCancel", strokeId);
    }

    /// <summary>Stores a finished action (stroke, sponge trail, clear) and returns its number.</summary>
    public async Task<long> Commit(ActionInput action)
    {
        var (boardId, format) = RequireBoard();
        using (await locks.EnterAsync(boardId))
        {
            RequireBoard(); // the board may have been closed for this user while waiting
            var result = await Run(() => boards.CommitAsync(boardId, format, Author, action));
            if (result.Added is not null)
                await Clients.OthersInGroup(Group(boardId)).SendAsync("actionAdded", result.Added);
            return result.Seq;
        }
    }

    /// <summary>Takes back the caller's own latest action.</summary>
    public async Task<HistoryResult> Undo()
    {
        var (boardId, _) = RequireBoard();
        using (await locks.EnterAsync(boardId))
        {
            RequireBoard();
            var result = await Run(() => boards.UndoAsync(boardId, Author));
            if (result.RemovedSeq != 0)
                await Clients.OthersInGroup(Group(boardId)).SendAsync("actionRemoved", result.RemovedSeq);
            return result;
        }
    }

    /// <summary>Brings back the action the caller took back last.</summary>
    public async Task<HistoryResult> Redo()
    {
        var (boardId, _) = RequireBoard();
        using (await locks.EnterAsync(boardId))
        {
            RequireBoard();
            var result = await Run(() => boards.RedoAsync(boardId, Author));
            if (result.Restored is not null)
                await Clients.OthersInGroup(Group(boardId)).SendAsync("actionAdded", result.Restored);
            return result;
        }
    }

    private async Task LeaveCurrentAsync()
    {
        if (presence.Leave(Context.ConnectionId) is { } boardId) await TellOthersAsync(boardId);
    }

    /// <summary>Somebody came or went: everybody in the board gets the new list of who is there.</summary>
    private async Task TellOthersAsync(int boardId)
    {
        if (await directory.InfoAsync(boardId) is { } info)
            await Clients.Group(Group(boardId)).SendAsync("boardInfo", info);
    }

    private static async Task<T> Run<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (BoardException e)
        {
            throw new HubException(e.Message);
        }
    }

    private (int BoardId, BoardFormat Format) RequireBoard()
    {
        // Presence is the truth: a removed member or a deleted board is taken out of it at once.
        if (Context.Items.TryGetValue(BoardKey, out var id) && id is int boardId
            && Context.Items.TryGetValue(FormatKey, out var f) && f is BoardFormat format
            && presence.IsIn(Context.ConnectionId, boardId))
            return (boardId, format);
        throw new HubException("Kein Board geöffnet.");
    }
}
