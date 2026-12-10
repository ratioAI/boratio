using Boratio.Core;
using Boratio.Server.Boards;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace Boratio.Tests;

internal static class HubTestExtensions
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    public static ActionInput Stroke(params (int X, int Y)[] points) => new(
        Guid.NewGuid(), (int)ActionType.Stroke, 2, 40f,
        PointCodec.Encode(points.Select(p => new BoardPoint((ushort)p.X, (ushort)p.Y)).ToArray()));

    public static Task<long> Commit(this HubConnection c, ActionInput action) => c.InvokeAsync<long>("Commit", action);

    public static Task<BoardState> State(this HubConnection c) => c.InvokeAsync<BoardState>("Join", 1);

    public static Task<HistoryResult> Undo(this HubConnection c) => c.InvokeAsync<HistoryResult>("Undo");

    public static Task<HistoryResult> Redo(this HubConnection c) => c.InvokeAsync<HistoryResult>("Redo");
}

public class BoardHubTests : IClassFixture<BoratioApp>
{
    private static readonly TimeSpan Wait = HubTestExtensions.Wait;
    private readonly BoratioApp _app;

    public BoardHubTests(BoratioApp app) => _app = app;

    private static ActionInput Stroke(params (int X, int Y)[] points) => HubTestExtensions.Stroke(points);

    [Fact]
    public async Task Join_returns_the_board_size()
    {
        await using var a = await _app.ConnectAsync();

        var joined = await a.State();

        Assert.Equal(12000, joined.Width);
        Assert.Equal(16000, joined.Height);
        Assert.Equal("Unser Board", joined.Name);
    }

    [Fact]
    public async Task Committed_stroke_reaches_the_other_device_and_is_stored()
    {
        await using var a = await _app.JoinAsync();
        await using var b = await _app.JoinAsync();

        var received = new TaskCompletionSource<ActionDto>();
        var echoed = false;
        b.On<ActionDto>("actionAdded", dto => received.TrySetResult(dto));
        a.On<ActionDto>("actionAdded", _ => echoed = true);

        var stroke = Stroke((100, 100), (200, 300));
        var seq = await a.Commit(stroke);

        var dto = await received.Task.WaitAsync(Wait);
        Assert.Equal(seq, dto.Seq);
        Assert.Equal(stroke.ClientId, dto.ClientId);
        Assert.Equal(stroke.Points, dto.Points);
        Assert.Equal((int)ActionType.Stroke, dto.Type);

        // A device that opens the board later gets the stroke from the stored list.
        await using var c = await _app.ConnectAsync();
        var later = await c.State();
        Assert.Contains(later.Actions, x => x.ClientId == stroke.ClientId && x.Seq == seq);
        Assert.False(echoed, "the author must not get its own stroke back as a broadcast");
    }

    [Fact]
    public async Task Actions_are_numbered_and_returned_in_order()
    {
        await using var a = await _app.JoinAsync();
        var first = await a.Commit(Stroke((1, 1)));
        var second = await a.Commit(Stroke((2, 2)));
        var third = await a.Commit(Stroke((3, 3)));

        var state = await a.State();

        Assert.True(first < second && second < third);
        Assert.Equal(state.Actions.OrderBy(x => x.Seq).Select(x => x.Seq), state.Actions.Select(x => x.Seq));
        Assert.Contains(state.Actions, x => x.Seq == third);
    }

    [Fact]
    public async Task Sending_the_same_action_twice_stores_it_once()
    {
        await using var a = await _app.JoinAsync();
        var stroke = Stroke((5, 5), (6, 6));

        var first = await a.Commit(stroke);
        var second = await a.Commit(stroke);

        Assert.Equal(first, second);
        Assert.Single((await a.State()).Actions, x => x.ClientId == stroke.ClientId);
    }

    [Fact]
    public async Task Stroke_in_progress_is_relayed_to_others_only_and_not_stored()
    {
        await using var a = await _app.JoinAsync();
        await using var b = await _app.JoinAsync();

        var progress = new TaskCompletionSource<(Guid Id, int Type, int Color, float Width, byte[] Points)>();
        var cancelled = new TaskCompletionSource<Guid>();
        var echoed = false;
        b.On<Guid, int, int, float, byte[], Guid>("strokeProgress", (id, type, color, width, points, _) => progress.TrySetResult((id, type, color, width, points)));
        b.On<Guid>("strokeCancel", id => cancelled.TrySetResult(id));
        a.On<Guid, int, int, float, byte[], Guid>("strokeProgress", (_, _, _, _, _, _) => echoed = true);

        var strokeId = Guid.NewGuid();
        var points = PointCodec.Encode([new BoardPoint(10, 20), new BoardPoint(30, 40)]);
        await a.InvokeAsync("StrokeProgress", strokeId, (int)ActionType.Erase, 0, 250f, points);
        await a.InvokeAsync("StrokeCancel", strokeId);

        var seen = await progress.Task.WaitAsync(Wait);
        Assert.Equal((strokeId, (int)ActionType.Erase, 0, 250f), (seen.Id, seen.Type, seen.Color, seen.Width));
        Assert.Equal(points, seen.Points);
        Assert.Equal(strokeId, await cancelled.Task.WaitAsync(Wait));
        Assert.False(echoed);
        Assert.DoesNotContain((await a.State()).Actions, x => x.ClientId == strokeId);
    }

    [Fact]
    public async Task Sponge_trails_and_clear_are_stored_as_actions_in_order()
    {
        await using var a = await _app.JoinAsync();
        var stroke = Stroke((50, 50), (60, 60));
        var erase = Stroke((55, 55)) with { Type = (int)ActionType.Erase, Color = 0, Width = 900f };
        var clear = new ActionInput(Guid.NewGuid(), (int)ActionType.Clear, 0, 0f, []);

        await a.Commit(stroke);
        await a.Commit(erase);
        await a.Commit(clear);

        var mine = (await a.State()).Actions
            .Where(x => x.ClientId == stroke.ClientId || x.ClientId == erase.ClientId || x.ClientId == clear.ClientId)
            .Select(x => (ActionType)x.Type);
        Assert.Equal([ActionType.Stroke, ActionType.Erase, ActionType.Clear], mine);
    }

    [Fact]
    public async Task Invalid_actions_are_rejected()
    {
        await using var a = await _app.JoinAsync();

        var outside = Stroke((12001, 5));
        var badColor = Stroke((5, 5)) with { Color = 99 };
        var noId = Stroke((5, 5)) with { ClientId = Guid.Empty };
        var badType = Stroke((5, 5)) with { Type = 42 };
        var image = Stroke((5, 5)) with { Type = (int)ActionType.Image };

        foreach (var bad in new[] { outside, badColor, noId, badType, image })
            await Assert.ThrowsAsync<HubException>(() => a.Commit(bad));
    }

    [Fact]
    public async Task Drawing_requires_an_opened_board()
    {
        await using var a = await _app.ConnectAsync();

        await Assert.ThrowsAsync<HubException>(() => a.Commit(Stroke((5, 5))));
        await Assert.ThrowsAsync<HubException>(() => a.Undo());
        await Assert.ThrowsAsync<HubException>(() => a.InvokeAsync<BoardState>("Join", 9999));
    }

    [Fact]
    public async Task Connection_without_a_profile_is_refused()
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_app.Server.BaseAddress, "hubs/board"),
                options => options.HttpMessageHandlerFactory = _ => _app.Server.CreateHandler())
            .Build();
        await using var _ = connection;
        var closed = new TaskCompletionSource();
        connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };

        try
        {
            await connection.StartAsync();
            await closed.Task.WaitAsync(Wait);
        }
        catch (Exception e) when (e is not TimeoutException)
        {
            // Refused during the handshake: just as good.
        }

        Assert.NotEqual(HubConnectionState.Connected, connection.State);
    }

    // ---------------------------------------------------------------- undo / redo

    [Fact]
    public async Task Undo_removes_only_the_own_latest_action_for_everybody()
    {
        await using var a = await _app.JoinAsync();
        await using var b = await _app.JoinAsync();
        var removedAtB = new TaskCompletionSource<long>();
        b.On<long>("actionRemoved", seq => removedAtB.TrySetResult(seq));

        var mine1 = await a.Commit(Stroke((1, 1)));
        var theirs = await b.Commit(Stroke((2, 2)));
        var mine2 = await a.Commit(Stroke((3, 3)));

        var undo = await a.Undo();

        Assert.Equal(mine2, undo.RemovedSeq);
        Assert.True(undo.CanUndo);
        Assert.True(undo.CanRedo);
        Assert.Equal(mine2, await removedAtB.Task.WaitAsync(Wait));

        var state = await b.State();
        Assert.DoesNotContain(state.Actions, x => x.Seq == mine2);
        Assert.Contains(state.Actions, x => x.Seq == mine1);
        Assert.Contains(state.Actions, x => x.Seq == theirs);

        // The next undo goes on with the own action before, never with somebody else's.
        Assert.Equal(mine1, (await a.Undo()).RemovedSeq);
        var end = await a.Undo();
        Assert.Equal(0, end.RemovedSeq);
        Assert.False(end.CanUndo);
        Assert.Contains((await b.State()).Actions, x => x.Seq == theirs);
    }

    [Fact]
    public async Task Redo_brings_actions_back_at_their_old_place()
    {
        await using var a = await _app.JoinAsync();
        await using var b = await _app.JoinAsync();
        var first = await a.Commit(Stroke((1, 1)));
        var second = await a.Commit(Stroke((2, 2)));
        var later = await b.Commit(Stroke((9, 9)));
        await a.Undo();
        await a.Undo();

        var restoredAtB = new TaskCompletionSource<ActionDto>();
        b.On<ActionDto>("actionAdded", dto => restoredAtB.TrySetResult(dto));

        var redo1 = await a.Redo();
        var redo2 = await a.Redo();
        var redo3 = await a.Redo();

        Assert.Equal(first, redo1.Restored?.Seq);
        Assert.Equal(first, (await restoredAtB.Task.WaitAsync(Wait)).Seq);
        Assert.Equal(second, redo2.Restored?.Seq);
        Assert.False(redo2.CanRedo);
        Assert.Null(redo3.Restored);

        var seqs = (await a.State()).Actions.Select(x => x.Seq).ToList();
        Assert.True(seqs.IndexOf(first) < seqs.IndexOf(second) && seqs.IndexOf(second) < seqs.IndexOf(later));
    }

    [Fact]
    public async Task A_new_action_ends_redo()
    {
        await using var a = await _app.JoinAsync();
        var first = await a.Commit(Stroke((1, 1)));
        await a.Undo();

        var second = await a.Commit(Stroke((2, 2)));
        var redo = await a.Redo();

        Assert.Null(redo.Restored);
        Assert.False(redo.CanRedo);
        var state = await a.State();
        Assert.DoesNotContain(state.Actions, x => x.Seq == first);
        Assert.Contains(state.Actions, x => x.Seq == second);
        Assert.True(second > first, "numbers are never handed out twice");
    }

    [Fact]
    public async Task Undo_still_works_after_reopening_the_app()
    {
        var user = await _app.MemberAsync();
        long seq;
        await using (var a = await _app.JoinAsync(user))
        {
            seq = await a.Commit(Stroke((4, 4)));
        }

        await using var again = await _app.ConnectAsync(user);
        var state = await again.State();
        var undo = await again.Undo();

        Assert.True(state.CanUndo);
        Assert.False(state.CanRedo);
        Assert.Equal(seq, undo.RemovedSeq);
    }

    [Fact]
    public async Task Clearing_the_board_can_be_undone_by_who_cleared_it()
    {
        await using var a = await _app.JoinAsync();
        await using var b = await _app.JoinAsync();
        var drawing = await b.Commit(Stroke((7, 7)));
        var clear = await a.Commit(new ActionInput(Guid.NewGuid(), (int)ActionType.Clear, 0, 0f, []));

        // The other member's undo does not touch the clear ...
        Assert.Equal(drawing, (await b.Undo()).RemovedSeq);
        await b.Redo();
        Assert.Contains((await a.State()).Actions, x => x.Seq == clear);

        // ... but the one who cleared can take it back.
        Assert.Equal(clear, (await a.Undo()).RemovedSeq);
        var state = await a.State();
        Assert.DoesNotContain(state.Actions, x => x.Seq == clear);
        Assert.Contains(state.Actions, x => x.Seq == drawing);
    }
}

/// <summary>Each test gets a fresh server and database, because freezing looks at the whole board.</summary>
public class FreezingTests
{
    private static async Task CommitMany(HubConnection c, int count, int startX = 0)
    {
        for (var i = 0; i < count; i++)
            await c.Commit(HubTestExtensions.Stroke((startX + i, 10), (startX + i, 20 + i)));
    }

    private static async Task<List<ChunkAction>> LoadChunks(BoratioApp app, BoardState state)
    {
        var http = (await app.OwnerAsync()).Http;
        var all = new List<ChunkAction>();
        foreach (var n in state.Chunks)
        {
            var response = await http.GetAsync($"api/boards/1/chunks/{n}");
            response.EnsureSuccessStatusCode();
            Assert.Contains("immutable", response.Headers.CacheControl?.ToString());
            all.AddRange(ChunkCodec.Decode(await response.Content.ReadAsByteArrayAsync()));
        }
        return all;
    }

    [Fact]
    public async Task Old_actions_move_into_a_chunk_and_nothing_is_lost()
    {
        using var app = new BoratioApp();
        await using var a = await app.JoinAsync();

        await CommitMany(a, 320);

        var state = await a.State();
        var frozen = await LoadChunks(app, state);
        Assert.Single(state.Chunks);
        Assert.Equal(250, frozen.Count);
        Assert.Equal(70, state.Actions.Count);
        Assert.Equal(250, state.FrozenSeq);
        Assert.All(state.Actions, x => Assert.True(x.Seq > state.FrozenSeq));

        // Order is kept: the chunk holds the first 250 strokes, the live list the rest.
        var xs = frozen.Select(f => (int)PointCodec.Decode(f.Points)[0].X)
            .Concat(state.Actions.Select(x => (int)PointCodec.Decode(x.Points)[0].X));
        Assert.Equal(Enumerable.Range(0, 320), xs);

        // The own latest fifty are still undoable, frozen ones are not.
        var undone = 0;
        while ((await a.Undo()).RemovedSeq != 0) undone++;
        Assert.Equal(ActionListRules.UndoDepth, undone);
        Assert.Equal(250, (await LoadChunks(app, await a.State())).Count);
    }

    [Fact]
    public async Task Chunks_are_merged_and_numbers_never_reused()
    {
        using var app = new BoratioApp();
        await using var a = await app.JoinAsync();

        await CommitMany(a, 50 + 4 * 250);

        var state = await a.State();
        Assert.Equal([4], state.Chunks); // 0..3 were merged into 4
        Assert.Equal(1000, (await LoadChunks(app, state)).Count);
        Assert.Equal(50, state.Actions.Count);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await (await app.OwnerAsync()).Http.GetAsync("api/boards/1/chunks/0")).StatusCode);
    }

    [Fact]
    public async Task A_frozen_clear_removes_everything_before_it()
    {
        using var app = new BoratioApp();
        await using var a = await app.JoinAsync();

        await CommitMany(a, 300);                       // chunk 0 with 250 strokes
        await a.Commit(new ActionInput(Guid.NewGuid(), (int)ActionType.Clear, 0, 0f, []));
        await CommitMany(a, 320, startX: 1000);         // pushes the clear out of the live list

        var state = await a.State();
        var frozen = await LoadChunks(app, state);
        Assert.DoesNotContain(state.Actions, x => x.Type == (int)ActionType.Clear);
        Assert.All(frozen, f => Assert.True(PointCodec.Decode(f.Points)[0].X >= 1000));
        Assert.Equal(320, frozen.Count + state.Actions.Count);
    }

    [Fact]
    public async Task Two_devices_drawing_at_once_lose_nothing()
    {
        using var app = new BoratioApp();
        await using var a = await app.JoinAsync();
        await using var b = await app.JoinAsync();

        await Task.WhenAll(CommitMany(a, 200), CommitMany(b, 200, startX: 5000));

        var state = await a.State();
        var total = (await LoadChunks(app, state)).Count + state.Actions.Count;
        Assert.Equal(400, total);
        Assert.Equal(state.Actions.Select(x => x.Seq).Distinct().Count(), state.Actions.Count);
    }
}
