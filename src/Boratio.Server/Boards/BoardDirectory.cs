using Boratio.Core;
using Boratio.Server.Hubs;
using Boratio.Server.Storage;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Boratio.Server.Boards;

public sealed record BoardAccess(BoardEntity Board, bool IsMember, bool IsCreator);

/// <summary>Boards and their members: creating, joining with a code, and everything the creator manages.</summary>
public sealed class BoardDirectory(BoratioDb db, Presence presence, DataPaths paths)
{
    public async Task<BoardAccess?> AccessAsync(int boardId, Guid user)
    {
        var board = await db.Boards.FirstOrDefaultAsync(b => b.Id == boardId);
        if (board is null) return null;
        var member = await db.Members.AnyAsync(m => m.BoardId == boardId && m.UserId == user);
        return new BoardAccess(board, member, member && board.CreatorId == user);
    }

    /// <summary>The board, if the user is allowed to do the operation; otherwise a <see cref="BoardException"/>.</summary>
    public async Task<BoardEntity> RequireAsync(int boardId, Guid actor, BoardOperation operation, Guid? target = null)
    {
        var access = await AccessAsync(boardId, actor) ?? throw new BoardException("Board nicht gefunden.");
        var targetIsMember = target is null
            || await db.Members.AnyAsync(m => m.BoardId == boardId && m.UserId == target);
        var error = BoardRights.Check(operation, access.IsMember, access.IsCreator, target == actor, targetIsMember);
        if (error is not null) throw new BoardException(error);
        return access.Board;
    }

    private async Task<Dictionary<int, List<PersonDto>>> MembersAsync(IReadOnlyCollection<int> boardIds)
    {
        var rows = await (
            from m in db.Members.AsNoTracking()
            join u in db.Users.AsNoTracking() on m.UserId equals u.Id
            where boardIds.Contains(m.BoardId)
            orderby m.JoinedUtc
            select new { m.BoardId, u.Id, u.Name, u.AvatarVersion }).ToListAsync();
        return rows.GroupBy(r => r.BoardId)
            .ToDictionary(g => g.Key, g => g.Select(r => new PersonDto(r.Id, r.Name, r.AvatarVersion)).ToList());
    }

    public async Task<BoardInfo?> InfoAsync(int boardId)
    {
        var board = await db.Boards.AsNoTracking().FirstOrDefaultAsync(b => b.Id == boardId);
        if (board is null) return null;
        var members = (await MembersAsync([boardId])).GetValueOrDefault(boardId) ?? [];
        return new BoardInfo(board.Id, board.Name, board.Format, board.CreatorId, members, presence.Online(boardId));
    }

    /// <summary>The boards of a user, the one changed last first.</summary>
    public async Task<List<BoardSummary>> ListAsync(Guid user)
    {
        var boards = await (
            from m in db.Members.AsNoTracking()
            join b in db.Boards.AsNoTracking() on m.BoardId equals b.Id
            where m.UserId == user
            orderby b.ChangedUtc descending
            select b).ToListAsync();
        var members = await MembersAsync(boards.Select(b => b.Id).ToList());
        return boards.Select(b => new BoardSummary(
            b.Id, b.Name, b.Format, DateTime.SpecifyKind(b.ChangedUtc, DateTimeKind.Utc), b.CreatorId == user, b.ThumbVersion,
            members.GetValueOrDefault(b.Id) ?? [], presence.Online(b.Id))).ToList();
    }

    public Task<int> CountBoardsCreatedByAsync(Guid user) => db.Boards.CountAsync(b => b.CreatorId == user);

    public async Task<BoardEntity> CreateAsync(Guid user, string? name, BoardFormat format)
    {
        var clean = Names.Clean(name, Names.MaxBoard) ?? throw new BoardException("Bitte gib dem Board einen Namen (höchstens 40 Zeichen).");
        if (!Enum.IsDefined(format)) throw new BoardException("Unbekanntes Format.");
        var now = DateTime.UtcNow;
        var board = new BoardEntity
        {
            Name = clean,
            Format = format,
            CreatedUtc = now,
            ChangedUtc = now,
            CreatorId = user,
            InviteCode = await NewInviteCodeAsync(),
        };
        db.Boards.Add(board);
        await db.SaveChangesAsync();
        db.Members.Add(new MemberEntity { BoardId = board.Id, UserId = user, JoinedUtc = now });
        await db.SaveChangesAsync();
        return board;
    }

    /// <summary>Makes the user a member of the board the invite code belongs to. Null if there is no such board.</summary>
    public async Task<BoardEntity?> JoinAsync(Guid user, string? input)
    {
        var code = Codes.Normalize(input);
        if (!Codes.IsValid(code, Codes.InviteLength)) return null;
        var board = await db.Boards.FirstOrDefaultAsync(b => b.InviteCode == code);
        if (board is null) return null;
        if (!await db.Members.AnyAsync(m => m.BoardId == board.Id && m.UserId == user))
        {
            db.Members.Add(new MemberEntity { BoardId = board.Id, UserId = user, JoinedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        return board;
    }

    public async Task RenameAsync(int boardId, Guid actor, string? name)
    {
        var board = await RequireAsync(boardId, actor, BoardOperation.Rename);
        board.Name = Names.Clean(name, Names.MaxBoard) ?? throw new BoardException("Bitte gib dem Board einen Namen (höchstens 40 Zeichen).");
        await db.SaveChangesAsync();
    }

    public async Task DeleteAsync(int boardId, Guid actor)
    {
        var board = await RequireAsync(boardId, actor, BoardOperation.Delete);
        db.Boards.Remove(board); // actions, chunks, pictures and memberships go with it
        await db.SaveChangesAsync();
        try { File.Delete(paths.Thumbnail(boardId)); } catch (IOException) { }
        try { Directory.Delete(paths.BoardImages(boardId), recursive: true); } catch (IOException) { }
    }

    public async Task<string> RenewInviteAsync(int boardId, Guid actor)
    {
        var board = await RequireAsync(boardId, actor, BoardOperation.RenewInvite);
        board.InviteCode = await NewInviteCodeAsync();
        await db.SaveChangesAsync();
        return board.InviteCode;
    }

    /// <summary>
    /// Takes a member out of the board (or lets the actor leave). When the creator removes somebody,
    /// the invite code is renewed, so the removed person cannot simply come back.
    /// </summary>
    public async Task RemoveMemberAsync(int boardId, Guid actor, Guid target)
    {
        var board = await RequireAsync(boardId, actor, BoardOperation.RemoveMember, target);
        await db.Members.Where(m => m.BoardId == boardId && m.UserId == target).ExecuteDeleteAsync();
        if (target != actor)
        {
            board.InviteCode = await NewInviteCodeAsync();
            await db.SaveChangesAsync();
        }
    }

    public async Task HandOverAsync(int boardId, Guid actor, Guid target)
    {
        var board = await RequireAsync(boardId, actor, BoardOperation.HandOver, target);
        board.CreatorId = target;
        await db.SaveChangesAsync();
    }

    public async Task<int> SetThumbnailAsync(int boardId, Guid actor, byte[] png)
    {
        var board = await RequireAsync(boardId, actor, BoardOperation.Use);
        await File.WriteAllBytesAsync(paths.Thumbnail(boardId), png);
        board.ThumbVersion++;
        await db.SaveChangesAsync();
        return board.ThumbVersion;
    }

    private async Task<string> NewInviteCodeAsync()
    {
        for (;;)
        {
            var code = Codes.NewInvite();
            if (!await db.Boards.AnyAsync(b => b.InviteCode == code)) return code;
        }
    }
}

/// <summary>Tells the people who have a board open about changes made outside the drawing itself.</summary>
public sealed class BoardNotifier(IHubContext<BoardHub> hub, Presence presence)
{
    public Task InfoAsync(BoardInfo? info)
        => info is null ? Task.CompletedTask : hub.Clients.Group(BoardHub.Group(info.Id)).SendAsync("boardInfo", info);

    /// <summary>Closes the board for one user (removed) or for everybody (deleted).</summary>
    public async Task CloseAsync(int boardId, Guid? user, string reason)
    {
        foreach (var connection in presence.Connections(boardId, user))
        {
            presence.Leave(connection);
            await hub.Groups.RemoveFromGroupAsync(connection, BoardHub.Group(boardId));
            await hub.Clients.Client(connection).SendAsync("boardClosed", reason);
        }
    }
}
