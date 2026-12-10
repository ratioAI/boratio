using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Boratio.Core;
using Boratio.Server.Boards;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Boratio.Tests;

public class ImageRulesTests
{
    private static readonly Guid Id = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");

    private static byte[] Data(int cx = 6000, int cy = 8000, int w = 3000, int h = 2000, Guid? id = null)
        => ImageRules.Encode(new ImagePlacement(id ?? Id, cx, cy, w, h));

    [Fact]
    public void Codec_round_trips_a_placement()
    {
        var placement = new ImagePlacement(Id, 12000, 16000, 40, 32000);

        Assert.True(ImageRules.TryDecode(ImageRules.Encode(placement), out var decoded));
        Assert.Equal(placement, decoded);
    }

    [Fact]
    public void Codec_matches_what_the_browser_reads()
    {
        var bytes = Data(cx: 0x0102, cy: 0x0304, w: 0x0506, h: 0x0708);

        // Numbers like points (little-endian), the id in the order it is written as text.
        Assert.Equal(new byte[] { 0x02, 0x01, 0x04, 0x03, 0x06, 0x05, 0x08, 0x07 }, bytes[..8]);
        Assert.Equal(Convert.FromHexString("00112233445566778899aabbccddeeff"), bytes[8..]);
        Assert.Equal(6, PointCodec.Count(bytes));
    }

    [Fact]
    public void A_placed_picture_is_a_valid_action()
    {
        Assert.Null(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Image, 0, 0f, Data()));
        Assert.Null(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Image, 0, -MathF.PI, Data(cx: 0, cy: 0)));
        Assert.Null(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Image, 0, MathF.PI, Data(cx: 12000, cy: 16000, w: 32000, h: 40)));
    }

    [Theory]
    [InlineData(3.2f)]
    [InlineData(-3.2f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void Rotation_outside_half_a_turn_is_rejected(float rotation)
    {
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Image, 0, rotation, Data()));
    }

    [Theory]
    [InlineData(39, 2000)]
    [InlineData(2000, 39)]
    [InlineData(32001, 2000)]
    [InlineData(2000, 32001)]
    public void Size_outside_limits_is_rejected(int w, int h)
    {
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Image, 0, 0f, Data(w: w, h: h)));
    }

    [Fact]
    public void The_centre_must_lie_on_the_board()
    {
        var data = Data(cx: 15000, cy: 100);

        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Image, 0, 0f, data));
        Assert.Null(StrokeRules.Validate(BoardFormat.Landscape, ActionType.Image, 0, 0f, data));
    }

    [Fact]
    public void Malformed_data_is_rejected()
    {
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Image, 0, 0f, []));
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Image, 0, 0f, new byte[20]));
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Image, 0, 0f, new byte[28]));
        Assert.NotNull(StrokeRules.Validate(BoardFormat.Portrait, ActionType.Image, 0, 0f, Data(id: Guid.Empty)));
    }

    [Fact]
    public void A_picture_cannot_be_streamed_like_a_stroke()
    {
        Assert.NotNull(StrokeRules.ValidateProgress(BoardFormat.Portrait, ActionType.Image, 0, 0f, Data()));
    }
}

/// <summary>Each test gets a fresh server, because some look at the files in the data folder.</summary>
public class ImageTests
{
    private static readonly TimeSpan Wait = HubTestExtensions.Wait;
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5];

    private static ByteArrayContent Body(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return content;
    }

    private static async Task<Guid> Upload(TestUser user, int boardId = 1)
    {
        var response = await user.Http.PostAsync($"api/boards/{boardId}/images", Body(Jpeg));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ImageDto>())!.Id;
    }

    private static ActionInput Place(Guid imageId, float rotation = 0.5f)
        => new(Guid.NewGuid(), (int)ActionType.Image, 0, rotation,
            ImageRules.Encode(new ImagePlacement(imageId, 6000, 8000, 3000, 2000)));

    private static string FileOf(BoratioApp app, Guid imageId, int boardId = 1)
        => Path.Combine(app.DataDir, "images", boardId.ToString(), imageId.ToString("N") + ".jpg");

    private static async Task CommitStrokes(HubConnection c, int count, int startX = 0)
    {
        for (var i = 0; i < count; i++)
            await c.Commit(HubTestExtensions.Stroke((startX + i, 10), (startX + i, 20)));
    }

    [Fact]
    public async Task Only_members_upload_pictures_and_only_jpeg_within_the_size_limit()
    {
        using var app = new BoratioApp();
        var member = await app.MemberAsync();
        var stranger = await app.UserAsync("Fremd");
        var url = "api/boards/1/images";

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().PostAsync(url, Body(Jpeg))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await stranger.Http.PostAsync(url, Body(Jpeg))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Http.PostAsync(url, Body([1, 2, 3, 4, 5]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Http.PostAsync(url, Body([]))).StatusCode);
        var tooBig = new byte[ImageRules.MaxFileBytes + 1];
        Jpeg.CopyTo(tooBig, 0);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Http.PostAsync(url, Body(tooBig))).StatusCode);
        Assert.False(Directory.Exists(Path.Combine(app.DataDir, "images", "1")));

        var id = await Upload(member);
        Assert.Equal(Jpeg, await File.ReadAllBytesAsync(FileOf(app, id)));
    }

    [Fact]
    public async Task A_placed_picture_reaches_the_other_device_and_its_file_is_served_to_members()
    {
        using var app = new BoratioApp();
        var anna = await app.MemberAsync("Anna");
        var ben = await app.MemberAsync("Ben");
        var stranger = await app.UserAsync("Fremd");
        await using var a = await app.JoinAsync(anna);
        await using var b = await app.JoinAsync(ben);
        var received = new TaskCompletionSource<ActionDto>();
        b.On<ActionDto>("actionAdded", dto => received.TrySetResult(dto));

        var id = await Upload(anna);
        var action = Place(id, rotation: -1.25f);
        var seq = await a.Commit(action);

        var dto = await received.Task.WaitAsync(Wait);
        Assert.Equal((seq, (int)ActionType.Image, -1.25f), (dto.Seq, dto.Type, dto.Width));
        Assert.Equal(action.Points, dto.Points);
        Assert.Contains((await b.State()).Actions, x => x.Seq == seq && x.Type == (int)ActionType.Image);

        var file = await ben.Http.GetAsync($"api/boards/1/images/{id}");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("image/jpeg", file.Content.Headers.ContentType?.MediaType);
        Assert.Contains("immutable", file.Headers.CacheControl?.ToString());
        Assert.Equal(Jpeg, await file.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await stranger.Http.GetAsync($"api/boards/1/images/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Http.GetAsync($"api/boards/1/images/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task A_picture_must_be_uploaded_for_this_board_and_can_be_placed_only_once()
    {
        using var app = new BoratioApp();
        var owner = await app.OwnerAsync();
        var other = await owner.CreateBoardAsync("Zweites Board");
        await using var a = await app.JoinAsync(owner);

        var id = await Upload(owner);
        var elsewhere = await Upload(owner, other.Id);
        var first = Place(id);

        await Assert.ThrowsAsync<HubException>(() => a.Commit(Place(Guid.NewGuid())));
        await Assert.ThrowsAsync<HubException>(() => a.Commit(Place(elsewhere)));
        var seq = await a.Commit(first);
        await Assert.ThrowsAsync<HubException>(() => a.Commit(Place(id)));

        // Sending the very same action again (after a lost connection) is harmless.
        Assert.Equal(seq, await a.Commit(first));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Http.GetAsync($"api/boards/1/images/{elsewhere}")).StatusCode);
    }

    [Fact]
    public async Task Undo_and_redo_keep_the_picture_but_a_new_action_after_undo_deletes_it()
    {
        using var app = new BoratioApp();
        var user = await app.MemberAsync();
        await using var a = await app.JoinAsync(user);
        var id = await Upload(user);
        var seq = await a.Commit(Place(id));

        Assert.Equal(seq, (await a.Undo()).RemovedSeq);
        Assert.DoesNotContain((await a.State()).Actions, x => x.Seq == seq);
        Assert.True(File.Exists(FileOf(app, id)));

        Assert.Equal(seq, (await a.Redo()).Restored?.Seq);
        Assert.True(File.Exists(FileOf(app, id)));

        await a.Undo();
        await a.Commit(HubTestExtensions.Stroke((1, 1)));

        Assert.False(File.Exists(FileOf(app, id)));
        Assert.Equal(HttpStatusCode.NotFound, (await user.Http.GetAsync($"api/boards/1/images/{id}")).StatusCode);
    }

    [Fact]
    public async Task A_frozen_picture_stays_in_its_place_in_the_chunk()
    {
        using var app = new BoratioApp();
        var user = await app.MemberAsync();
        await using var a = await app.JoinAsync(user);

        await CommitStrokes(a, 10);
        var id = await Upload(user);
        var action = Place(id, rotation: 2f);
        await a.Commit(action);
        await CommitStrokes(a, 320);

        var state = await a.State();
        var number = Assert.Single(state.Chunks);
        var frozen = ChunkCodec.Decode(await user.Http.GetByteArrayAsync($"api/boards/1/chunks/{number}"));
        Assert.DoesNotContain(state.Actions, x => x.Type == (int)ActionType.Image);
        Assert.Equal((ActionType.Image, 2f), (frozen[10].Type, frozen[10].Width));
        Assert.Equal(action.Points, frozen[10].Points);
        Assert.True(File.Exists(FileOf(app, id)));
    }

    [Fact]
    public async Task Pictures_wiped_by_a_frozen_clear_lose_their_files()
    {
        using var app = new BoratioApp();
        var user = await app.MemberAsync();
        await using var a = await app.JoinAsync(user);

        var early = await Upload(user);
        await a.Commit(Place(early));
        await CommitStrokes(a, 300);                    // freezes the first picture into a chunk
        var late = await Upload(user);
        await a.Commit(Place(late));
        await a.Commit(new ActionInput(Guid.NewGuid(), (int)ActionType.Clear, 0, 0f, []));
        var after = await Upload(user);
        await a.Commit(Place(after));
        Assert.True(File.Exists(FileOf(app, early)) && File.Exists(FileOf(app, late)));

        await CommitStrokes(a, 320, startX: 1000);      // pushes the clear out of the live list

        Assert.DoesNotContain((await a.State()).Actions, x => x.Type == (int)ActionType.Clear);
        Assert.False(File.Exists(FileOf(app, early)));
        Assert.False(File.Exists(FileOf(app, late)));
        Assert.True(File.Exists(FileOf(app, after)));
    }

    [Fact]
    public async Task Deleting_a_board_deletes_its_pictures()
    {
        using var app = new BoratioApp();
        var user = await app.UserAsync();
        var board = await user.CreateBoardAsync();
        await using var a = await app.JoinAsync(user, board.Id);
        var id = await Upload(user, board.Id);
        await a.Commit(Place(id));

        (await user.Http.DeleteAsync($"api/boards/{board.Id}")).EnsureSuccessStatusCode();

        Assert.False(File.Exists(FileOf(app, id, board.Id)));
    }

    [Fact]
    public async Task Uploads_that_were_never_placed_are_cleaned_up_later()
    {
        using var app = new BoratioApp();
        var user = await app.MemberAsync();
        await using var a = await app.JoinAsync(user);
        var placed = await Upload(user);
        await a.Commit(Place(placed));
        var waiting = await Upload(user);

        using var scope = app.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ImageStore>();
        Assert.Equal(0, await store.SweepAsync(DateTime.UtcNow));
        Assert.True(File.Exists(FileOf(app, waiting)));

        Assert.Equal(1, await store.SweepAsync(DateTime.UtcNow + ImageStore.WaitingTime + TimeSpan.FromMinutes(1)));

        Assert.False(File.Exists(FileOf(app, waiting)));
        Assert.True(File.Exists(FileOf(app, placed)));
        await Assert.ThrowsAsync<HubException>(() => a.Commit(Place(waiting)));
    }

    [Fact]
    public async Task Only_a_limited_number_of_uploads_may_wait_to_be_placed()
    {
        using var app = new BoratioApp();
        var user = await app.MemberAsync();
        for (var i = 0; i < ImageStore.MaxWaiting; i++) await Upload(user);

        var response = await user.Http.PostAsync("api/boards/1/images", Body(Jpeg));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
