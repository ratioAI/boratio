using System.Net;
using System.Net.Http.Json;
using Boratio.Core;
using Boratio.Server.Boards;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace Boratio.Tests;

public sealed class LockedApp : BoratioApp
{
    protected override string? AccessCode => "sesam-123";
}

public class ProfileTests : IClassFixture<BoratioApp>
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
    private readonly BoratioApp _app;

    public ProfileTests(BoratioApp app) => _app = app;

    [Fact]
    public async Task Without_a_profile_nothing_is_accessible()
    {
        var http = _app.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("api/boards")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("api/boards/1/chunks/0")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync($"api/avatars/{Guid.NewGuid()}")).StatusCode);
        Assert.False((await http.GetFromJsonAsync<ServerInfo>("api/server"))!.AccessCodeRequired);
    }

    [Fact]
    public async Task Registering_creates_a_profile_with_a_recovery_code()
    {
        var user = await _app.UserAsync("  Alex  ");

        var me = await user.Http.GetFromJsonAsync<MeDto>("api/me");

        Assert.Equal("Alex", me!.Name);
        Assert.Equal(user.Id, me.Id);
        Assert.Matches("^[2-9A-Z]{4}-[2-9A-Z]{4}-[2-9A-Z]{4}$", me.RecoveryCode);
    }

    [Fact]
    public async Task A_name_is_required()
    {
        var response = await _app.CreateClient().PostAsJsonAsync("api/register", new RegisterRequest("   ", null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_recovery_code_brings_the_profile_to_another_device()
    {
        var user = await _app.UserAsync("Mia");
        var board = await user.CreateBoardAsync("Mias Board");

        var other = _app.CreateClient();
        var typed = user.Me.RecoveryCode.ToLowerInvariant().Replace("-", " ");
        var restored = await other.PostAsJsonAsync("api/restore", new RestoreRequest(typed));

        restored.EnsureSuccessStatusCode();
        Assert.Equal(user.Id, (await restored.Content.ReadFromJsonAsync<MeDto>())!.Id);
        var boards = await other.GetFromJsonAsync<List<BoardSummary>>("api/boards");
        Assert.Contains(boards!, b => b.Id == board.Id);
        // Both devices stay signed in.
        Assert.Equal(HttpStatusCode.OK, (await user.Http.GetAsync("api/me")).StatusCode);
    }

    [Fact]
    public async Task A_wrong_recovery_code_is_refused()
    {
        var http = _app.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("api/restore", new RestoreRequest("AAAA-BBBB-CCCC"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("api/restore", new RestoreRequest(""))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("api/me")).StatusCode);
    }

    [Fact]
    public async Task A_new_recovery_code_invalidates_the_old_one_and_signs_other_devices_out()
    {
        var user = await _app.UserAsync("Jonas");
        var second = _app.CreateClient();
        (await second.PostAsJsonAsync("api/restore", new RestoreRequest(user.Me.RecoveryCode))).EnsureSuccessStatusCode();

        var renewed = await (await second.PostAsync("api/me/recovery-code", null)).Content.ReadFromJsonAsync<MeDto>();

        Assert.NotEqual(user.Me.RecoveryCode, renewed!.RecoveryCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await user.Http.GetAsync("api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("api/me")).StatusCode);
        var third = _app.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await third.PostAsJsonAsync("api/restore", new RestoreRequest(user.Me.RecoveryCode))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await third.PostAsJsonAsync("api/restore", new RestoreRequest(renewed.RecoveryCode))).StatusCode);
    }

    [Fact]
    public async Task Signing_out_ends_only_this_device()
    {
        var user = await _app.UserAsync();
        var second = _app.CreateClient();
        (await second.PostAsJsonAsync("api/restore", new RestoreRequest(user.Me.RecoveryCode))).EnsureSuccessStatusCode();

        (await second.PostAsync("api/logout", null)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.Http.GetAsync("api/me")).StatusCode);
    }

    [Fact]
    public async Task Name_and_picture_can_be_changed()
    {
        var user = await _app.UserAsync("Alt");

        var renamed = await (await user.Http.PutAsJsonAsync("api/me", new NameRequest("Neu"))).Content.ReadFromJsonAsync<MeDto>();
        var withPicture = await (await user.Http.PutAsync("api/me/avatar", new ByteArrayContent(Jpeg))).Content.ReadFromJsonAsync<MeDto>();
        var picture = await user.Http.GetAsync($"api/avatars/{user.Id}?v={withPicture!.AvatarVersion}");

        Assert.Equal("Neu", renamed!.Name);
        Assert.Equal(1, withPicture.AvatarVersion);
        Assert.Equal(Jpeg, await picture.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await user.Http.PutAsJsonAsync("api/me", new NameRequest(""))).StatusCode);

        var removed = await (await user.Http.DeleteAsync("api/me/avatar")).Content.ReadFromJsonAsync<MeDto>();
        Assert.Equal(0, removed!.AvatarVersion);
        Assert.Equal(HttpStatusCode.NotFound, (await user.Http.GetAsync($"api/avatars/{user.Id}")).StatusCode);
    }

    [Fact]
    public async Task Pictures_that_are_no_pictures_or_too_big_are_refused()
    {
        var user = await _app.UserAsync();

        var text = await user.Http.PutAsync("api/me/avatar", new ByteArrayContent("hello"u8.ToArray()));
        var huge = new byte[500 * 1024];
        Jpeg.CopyTo(huge, 0);
        var big = await user.Http.PutAsync("api/me/avatar", new ByteArrayContent(huge));

        Assert.Equal(HttpStatusCode.BadRequest, text.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, big.StatusCode);
    }

    [Fact]
    public async Task The_qr_code_is_an_svg_picture()
    {
        var user = await _app.UserAsync();

        var response = await user.Http.GetAsync("api/me/recovery-qr");

        Assert.Equal("image/svg+xml", response.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("<svg", await response.Content.ReadAsStringAsync());
    }
}

public class AccessCodeTests : IClassFixture<LockedApp>
{
    private readonly LockedApp _app;

    public AccessCodeTests(LockedApp app) => _app = app;

    [Fact]
    public async Task A_new_profile_needs_the_access_code_of_the_server()
    {
        var http = _app.CreateClient();

        Assert.True((await http.GetFromJsonAsync<ServerInfo>("api/server"))!.AccessCodeRequired);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("api/register", new RegisterRequest("Fremd", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("api/register", new RegisterRequest("Fremd", "falsch"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync("api/register", new RegisterRequest("Freund", " sesam-123 "))).StatusCode);
    }

    [Fact]
    public async Task Restoring_a_profile_needs_no_access_code()
    {
        var user = await _app.UserAsync();

        var restored = await _app.CreateClient().PostAsJsonAsync("api/restore", new RestoreRequest(user.Me.RecoveryCode));

        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
    }
}

public class BoardTests : IClassFixture<BoratioApp>
{
    private static readonly TimeSpan Wait = HubTestExtensions.Wait;
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private readonly BoratioApp _app;

    public BoardTests(BoratioApp app) => _app = app;

    private static async Task<List<BoardSummary>> Boards(TestUser user)
        => (await user.Http.GetFromJsonAsync<List<BoardSummary>>("api/boards"))!;

    [Fact]
    public async Task A_new_board_belongs_to_its_creator_and_has_the_chosen_format()
    {
        var alex = await _app.UserAsync("Alex");

        var board = await alex.CreateBoardAsync("  Quer  ", BoardFormat.Landscape);
        await using var hub = await _app.ConnectAsync(alex);
        var state = await hub.InvokeAsync<BoardState>("Join", board.Id);

        Assert.Equal("Quer", board.Name);
        Assert.Equal(alex.Id, board.CreatorId);
        Assert.Equal([alex.Id], board.Members.Select(m => m.Id));
        Assert.Equal((16000, 12000), (state.Width, state.Height));
        var listed = Assert.Single(await Boards(alex), b => b.Id == board.Id);
        Assert.True(listed.IsCreator);
        Assert.Equal(HttpStatusCode.BadRequest, (await alex.Http.PostAsJsonAsync("api/boards", new CreateBoardRequest(" ", BoardFormat.Portrait))).StatusCode);
    }

    [Fact]
    public async Task Strangers_see_and_reach_nothing_of_a_board()
    {
        var alex = await _app.UserAsync("Alex");
        var stranger = await _app.UserAsync("Fremd");
        var board = await alex.CreateBoardAsync();

        Assert.DoesNotContain(await Boards(stranger), b => b.Id == board.Id);
        foreach (var path in new[] { "", "/invite", "/chunks/0", "/thumbnail" })
            Assert.Equal(HttpStatusCode.BadRequest, (await stranger.Http.GetAsync($"api/boards/{board.Id}{path}")).StatusCode);
        await using var hub = await _app.ConnectAsync(stranger);
        await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync<BoardState>("Join", board.Id));
        await Assert.ThrowsAsync<HubException>(() => hub.Commit(HubTestExtensions.Stroke((1, 1))));
    }

    [Fact]
    public async Task The_invite_code_makes_somebody_a_member()
    {
        var alex = await _app.UserAsync("Alex");
        var mia = await _app.UserAsync("Mia");
        var board = await alex.CreateBoardAsync();
        var code = await alex.InviteCodeAsync(board.Id);

        var wrong = await mia.JoinBoardAsync("AAAA-BBBB");
        var joined = await mia.JoinBoardAsync(code.ToLowerInvariant());
        var again = await mia.JoinBoardAsync(code);

        Assert.Matches("^[2-9A-Z]{4}-[2-9A-Z]{4}$", code);
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var info = await mia.Http.GetFromJsonAsync<BoardInfo>($"api/boards/{board.Id}");
        Assert.Equal([alex.Id, mia.Id], info!.Members.Select(m => m.Id));
        Assert.False(Assert.Single(await Boards(mia), b => b.Id == board.Id).IsCreator);
        // Members see the code, too, and can pass it on.
        Assert.Equal(code, await mia.InviteCodeAsync(board.Id));
    }

    [Fact]
    public async Task Only_the_creator_manages_the_board()
    {
        var alex = await _app.UserAsync("Alex");
        var mia = await _app.UserAsync("Mia");
        var board = await alex.CreateBoardAsync("Alt");
        await mia.JoinBoardAsync(await alex.InviteCodeAsync(board.Id));
        var url = $"api/boards/{board.Id}";

        Assert.Equal(HttpStatusCode.BadRequest, (await mia.Http.PutAsJsonAsync(url, new NameRequest("Neu"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await mia.Http.PostAsync($"{url}/invite", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await mia.Http.DeleteAsync($"{url}/members/{alex.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await mia.Http.PostAsJsonAsync($"{url}/creator", new UserRequest(mia.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await mia.Http.DeleteAsync(url)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await alex.Http.PutAsJsonAsync(url, new NameRequest("Neu"))).StatusCode);
        Assert.Equal("Neu", (await mia.Http.GetFromJsonAsync<BoardInfo>(url))!.Name);
    }

    [Fact]
    public async Task Renewing_the_invite_code_makes_the_old_one_useless()
    {
        var alex = await _app.UserAsync("Alex");
        var mia = await _app.UserAsync("Mia");
        var board = await alex.CreateBoardAsync();
        var old = await alex.InviteCodeAsync(board.Id);

        var renewed = await (await alex.Http.PostAsync($"api/boards/{board.Id}/invite", null)).Content.ReadFromJsonAsync<InviteDto>();

        Assert.NotEqual(old, renewed!.Code);
        Assert.Equal(HttpStatusCode.NotFound, (await mia.JoinBoardAsync(old)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await mia.JoinBoardAsync(renewed.Code)).StatusCode);
    }

    [Fact]
    public async Task A_removed_member_is_out_at_once_and_the_invite_code_changes()
    {
        var alex = await _app.UserAsync("Alex");
        var mia = await _app.UserAsync("Mia");
        var board = await alex.CreateBoardAsync();
        var code = await alex.InviteCodeAsync(board.Id);
        await mia.JoinBoardAsync(code);
        await using var miaHub = await _app.JoinAsync(mia, board.Id);
        await using var alexHub = await _app.JoinAsync(alex, board.Id);
        var closed = new TaskCompletionSource<string>();
        miaHub.On<string>("boardClosed", reason => closed.TrySetResult(reason));
        var leftover = false;
        miaHub.On<ActionDto>("actionAdded", _ => leftover = true);

        var removed = await alex.Http.DeleteAsync($"api/boards/{board.Id}/members/{mia.Id}");

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Contains("entfernt", await closed.Task.WaitAsync(Wait));
        await Assert.ThrowsAsync<HubException>(() => miaHub.Commit(HubTestExtensions.Stroke((1, 1))));
        await Assert.ThrowsAsync<HubException>(() => miaHub.InvokeAsync<BoardState>("Join", board.Id));
        await alexHub.Commit(HubTestExtensions.Stroke((2, 2)));
        Assert.DoesNotContain(await Boards(mia), b => b.Id == board.Id);
        Assert.NotEqual(code, await alex.InviteCodeAsync(board.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await mia.JoinBoardAsync(code)).StatusCode);
        Assert.False(leftover, "a removed member must not receive drawings any more");
    }

    [Fact]
    public async Task A_member_can_leave_the_creator_cannot()
    {
        var alex = await _app.UserAsync("Alex");
        var mia = await _app.UserAsync("Mia");
        var board = await alex.CreateBoardAsync();
        var code = await alex.InviteCodeAsync(board.Id);
        await mia.JoinBoardAsync(code);

        var creatorLeaves = await alex.Http.DeleteAsync($"api/boards/{board.Id}/members/{alex.Id}");
        var memberLeaves = await mia.Http.DeleteAsync($"api/boards/{board.Id}/members/{mia.Id}");

        Assert.Equal(HttpStatusCode.BadRequest, creatorLeaves.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, memberLeaves.StatusCode);
        Assert.DoesNotContain(await Boards(mia), b => b.Id == board.Id);
        // Leaving on one's own does not change the code.
        Assert.Equal(code, await alex.InviteCodeAsync(board.Id));
    }

    [Fact]
    public async Task The_creator_can_hand_the_board_over_and_then_leave()
    {
        var alex = await _app.UserAsync("Alex");
        var mia = await _app.UserAsync("Mia");
        var stranger = await _app.UserAsync("Fremd");
        var board = await alex.CreateBoardAsync();
        await mia.JoinBoardAsync(await alex.InviteCodeAsync(board.Id));
        var url = $"api/boards/{board.Id}";

        var toStranger = await alex.Http.PostAsJsonAsync($"{url}/creator", new UserRequest(stranger.Id));
        var toMia = await alex.Http.PostAsJsonAsync($"{url}/creator", new UserRequest(mia.Id));

        Assert.Equal(HttpStatusCode.BadRequest, toStranger.StatusCode);
        Assert.Equal(mia.Id, (await toMia.Content.ReadFromJsonAsync<BoardInfo>())!.CreatorId);
        Assert.Equal(HttpStatusCode.BadRequest, (await alex.Http.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await alex.Http.DeleteAsync($"{url}/members/{alex.Id}")).StatusCode);
        Assert.True(Assert.Single(await Boards(mia), b => b.Id == board.Id).IsCreator);
    }

    [Fact]
    public async Task Deleting_a_board_closes_it_for_everybody_and_removes_its_content()
    {
        var alex = await _app.UserAsync("Alex");
        var mia = await _app.UserAsync("Mia");
        var board = await alex.CreateBoardAsync();
        await mia.JoinBoardAsync(await alex.InviteCodeAsync(board.Id));
        await using var miaHub = await _app.JoinAsync(mia, board.Id);
        await miaHub.Commit(HubTestExtensions.Stroke((3, 3)));
        var closed = new TaskCompletionSource<string>();
        miaHub.On<string>("boardClosed", reason => closed.TrySetResult(reason));

        var deleted = await alex.Http.DeleteAsync($"api/boards/{board.Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Contains("gelöscht", await closed.Task.WaitAsync(Wait));
        Assert.DoesNotContain(await Boards(mia), b => b.Id == board.Id);
        Assert.DoesNotContain(await Boards(alex), b => b.Id == board.Id);
        await Assert.ThrowsAsync<HubException>(() => miaHub.InvokeAsync<BoardState>("Join", board.Id));
    }

    [Fact]
    public async Task Everybody_in_a_board_sees_who_else_is_there()
    {
        var alex = await _app.UserAsync("Alex");
        var mia = await _app.UserAsync("Mia");
        var board = await alex.CreateBoardAsync();
        await mia.JoinBoardAsync(await alex.InviteCodeAsync(board.Id));

        await using var alexHub = await _app.ConnectAsync(alex);
        var infos = System.Threading.Channels.Channel.CreateUnbounded<BoardInfo>();
        alexHub.On<BoardInfo>("boardInfo", info => infos.Writer.TryWrite(info));
        var alone = await alexHub.InvokeAsync<BoardState>("Join", board.Id);

        var miaHub = await _app.ConnectAsync(mia);
        var both = await miaHub.InvokeAsync<BoardState>("Join", board.Id);
        var cameIn = await infos.Reader.ReadAsync().AsTask().WaitAsync(Wait);
        await miaHub.DisposeAsync();
        var went = await infos.Reader.ReadAsync().AsTask().WaitAsync(Wait);

        Assert.Equal([alex.Id], alone.Info.Online);
        Assert.Equal(2, alone.Info.Members.Count);
        Assert.Equal(new[] { alex.Id, mia.Id }.Order(), both.Info.Online.Order());
        Assert.Equal(new[] { alex.Id, mia.Id }.Order(), cameIn.Online.Order());
        Assert.Equal([alex.Id], went.Online);
        Assert.Equal([alex.Id], Assert.Single(await Boards(mia), b => b.Id == board.Id).Online);
    }

    [Fact]
    public async Task A_changed_name_shows_up_in_open_boards()
    {
        var alex = await _app.UserAsync("Alex");
        var mia = await _app.UserAsync("Mia");
        var board = await alex.CreateBoardAsync();
        await mia.JoinBoardAsync(await alex.InviteCodeAsync(board.Id));
        await using var alexHub = await _app.JoinAsync(alex, board.Id);
        await using var miaHub = await _app.JoinAsync(mia, board.Id);
        var renamed = new TaskCompletionSource<BoardInfo>();
        alexHub.On<BoardInfo>("boardInfo", info => { if (info.Members.Any(m => m.Name == "Mia Maus")) renamed.TrySetResult(info); });

        await mia.Http.PutAsJsonAsync("api/me", new NameRequest("Mia Maus"));

        Assert.Contains((await renamed.Task.WaitAsync(Wait)).Members, m => m.Id == mia.Id && m.Name == "Mia Maus");
    }

    [Fact]
    public async Task The_same_person_on_two_devices_shares_undo()
    {
        var alex = await _app.UserAsync("Alex");
        var board = await alex.CreateBoardAsync();
        var second = _app.CreateClient();
        var restored = await second.PostAsJsonAsync("api/restore", new RestoreRequest(alex.Me.RecoveryCode));
        await using var phone = await _app.JoinAsync(alex, board.Id);
        await using var tablet = await _app.ConnectAsync(cookie: BoratioApp.SessionCookie(restored));
        await tablet.InvokeAsync<BoardState>("Join", board.Id);

        var seq = await phone.Commit(HubTestExtensions.Stroke((8, 8)));
        var undo = await tablet.Undo();

        Assert.Equal(seq, undo.RemovedSeq);
    }

    [Fact]
    public async Task Drawing_moves_a_board_to_the_top_of_the_list()
    {
        var alex = await _app.UserAsync("Alex");
        var first = await alex.CreateBoardAsync("Erstes");
        var second = await alex.CreateBoardAsync("Zweites");
        Assert.Equal(second.Id, (await Boards(alex))[0].Id);

        await using var hub = await _app.JoinAsync(alex, first.Id);
        await hub.Commit(HubTestExtensions.Stroke((1, 1)));

        Assert.Equal(first.Id, (await Boards(alex))[0].Id);
    }

    [Fact]
    public async Task Members_can_store_a_preview_picture()
    {
        var alex = await _app.UserAsync("Alex");
        var stranger = await _app.UserAsync("Fremd");
        var board = await alex.CreateBoardAsync();
        var url = $"api/boards/{board.Id}/thumbnail";

        Assert.Equal(HttpStatusCode.NotFound, (await alex.Http.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await stranger.Http.PutAsync(url, new ByteArrayContent(Png))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await alex.Http.PutAsync(url, new ByteArrayContent([1, 2, 3]))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await alex.Http.PutAsync(url, new ByteArrayContent(Png))).StatusCode);

        Assert.Equal(Png, await alex.Http.GetByteArrayAsync(url));
        Assert.Equal(1, Assert.Single(await Boards(alex), b => b.Id == board.Id).ThumbVersion);
    }
}
