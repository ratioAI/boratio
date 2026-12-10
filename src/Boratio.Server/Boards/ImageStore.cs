using Boratio.Core;
using Boratio.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Boratio.Server.Boards;

/// <summary>
/// The picture files of the boards. A picture is uploaded first and then placed with an action;
/// each upload can be placed once, so a file belongs to exactly one action and can be deleted
/// as soon as that action is gone for good.
/// </summary>
public sealed class ImageStore(BoratioDb db, DataPaths paths)
{
    /// <summary>How many uploaded but not yet placed pictures one person may have per board.</summary>
    public const int MaxWaiting = 20;

    /// <summary>Uploads that were never placed are deleted after this time.</summary>
    public static readonly TimeSpan WaitingTime = TimeSpan.FromDays(1);

    public async Task<Guid> SaveAsync(int boardId, Guid uploader, byte[] jpeg)
    {
        var waiting = await db.Images.CountAsync(i => i.BoardId == boardId && i.UploaderId == uploader && !i.Used);
        if (waiting >= MaxWaiting) throw new BoardException("Zu viele Bilder auf einmal. Bitte versuch es später noch einmal.");

        var id = Guid.NewGuid();
        Directory.CreateDirectory(paths.BoardImages(boardId));
        await File.WriteAllBytesAsync(paths.Image(boardId, id), jpeg);
        db.Images.Add(new ImageEntity { Id = id, BoardId = boardId, UploaderId = uploader, CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();
        return id;
    }

    /// <summary>The picture, if it was uploaded for this board and is not placed yet.</summary>
    public Task<ImageEntity?> FindWaitingAsync(int boardId, Guid imageId)
        => db.Images.FirstOrDefaultAsync(i => i.Id == imageId && i.BoardId == boardId && !i.Used);

    /// <summary>The file of a picture of this board, or null.</summary>
    public async Task<string?> FileAsync(int boardId, Guid imageId)
    {
        if (!await db.Images.AnyAsync(i => i.Id == imageId && i.BoardId == boardId)) return null;
        var file = paths.Image(boardId, imageId);
        return File.Exists(file) ? file : null;
    }

    /// <summary>The pictures the given actions refer to.</summary>
    public static List<Guid> IdsOf(IEnumerable<(ActionType Type, byte[] Data)> actions)
    {
        var ids = new List<Guid>();
        foreach (var (type, data) in actions)
        {
            if (type == ActionType.Image && ImageRules.TryDecode(data, out var placement)) ids.Add(placement.ImageId);
        }
        return ids;
    }

    /// <summary>Deletes pictures whose actions no longer exist anywhere.</summary>
    public async Task RemoveAsync(int boardId, IReadOnlyCollection<Guid> imageIds)
    {
        if (imageIds.Count == 0) return;
        await db.Images.Where(i => i.BoardId == boardId && imageIds.Contains(i.Id)).ExecuteDeleteAsync();
        foreach (var id in imageIds) DeleteFile(paths.Image(boardId, id));
    }

    /// <summary>Deletes uploads that were never placed (the app was closed in between, for example).</summary>
    public async Task<int> SweepAsync(DateTime nowUtc)
    {
        var before = nowUtc - WaitingTime;
        var old = await db.Images.Where(i => !i.Used && i.CreatedUtc < before).ToListAsync();
        foreach (var group in old.GroupBy(i => i.BoardId))
            await RemoveAsync(group.Key, group.Select(i => i.Id).ToList());
        return old.Count;
    }

    private static void DeleteFile(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
