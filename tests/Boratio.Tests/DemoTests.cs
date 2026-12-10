using System.Net;
using System.Net.Http.Json;
using Boratio.Core;
using Boratio.Server.Boards;
using Boratio.Server.Demo;
using Microsoft.AspNetCore.SignalR.Client;

namespace Boratio.Tests;

public sealed class DemoApp : BoratioApp
{
    protected override bool Demo => true;
}

public class WelcomeDrawingTests
{
    [Theory]
    [InlineData(BoardFormat.Portrait)]
    [InlineData(BoardFormat.Landscape)]
    public void The_welcome_drawing_is_made_of_valid_strokes(BoardFormat format)
    {
        var strokes = WelcomeDrawing.Strokes(format);

        Assert.NotEmpty(strokes);
        Assert.All(strokes, points => Assert.Null(StrokeRules.Validate(
            format, ActionType.Stroke, WelcomeDrawing.Color, WelcomeDrawing.Width, PointCodec.Encode(points))));
    }
}

/// <summary>Without the demo switch the server is the private one it always was.</summary>
public class NoDemoTests : IClassFixture<BoratioApp>
{
    private readonly BoratioApp _app;

    public NoDemoTests(BoratioApp app) => _app = app;

    [Fact]
    public async Task The_server_says_it_is_no_demo()
    {
        var info = await _app.CreateClient().GetFromJsonAsync<ServerInfo>("api/server");

        Assert.False(info!.Demo);
    }

    [Fact]
    public async Task A_demo_cannot_be_started()
    {
        var http = _app.CreateClient();

        var response = await http.PostAsJsonAsync("api/demo", new { });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("api/me")).StatusCode);
    }

    [Fact]
    public async Task Health_answers_without_a_profile()
    {
        var health = await _app.CreateClient().GetFromJsonAsync<HealthDto>("api/health");

        Assert.Equal("ok", health!.Status);
    }

    [Theory]
    [InlineData(BoratioApp.HealthOrigin, true)]
    [InlineData("https://elsewhere.example", false)]
    public async Task Only_the_configured_site_may_read_health_from_a_browser(string origin, bool allowed)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/health");
        request.Headers.Add("Origin", origin);

        var response = await _app.CreateClient().SendAsync(request);

        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Other_addresses_stay_closed_to_the_configured_site()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/server");
        request.Headers.Add("Origin", BoratioApp.HealthOrigin);

        var response = await _app.CreateClient().SendAsync(request);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }
}

public class DemoTests : IClassFixture<DemoApp>
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
    private readonly DemoApp _app;

    public DemoTests(DemoApp app) => _app = app;

    [Fact]
    public async Task The_server_says_it_is_a_demo()
    {
        var info = await _app.CreateClient().GetFromJsonAsync<ServerInfo>("api/server");

        Assert.True(info!.Demo);
    }

    [Fact]
    public async Task Starting_the_demo_gives_a_guest_a_board_with_the_welcome_drawing()
    {
        var http = _app.CreateClient();

        var response = await http.PostAsJsonAsync("api/demo", new { });
        response.EnsureSuccessStatusCode();
        var start = (await response.Content.ReadFromJsonAsync<DemoStart>())!;
        await using var connection = await _app.ConnectAsync(cookie: BoratioApp.SessionCookie(response));
        var state = await connection.InvokeAsync<BoardState>("Join", start.BoardId);

        Assert.Matches("^Gast [0-9]{4}$", start.Me.Name);
        Assert.Equal("Probe-Board", state.Name);
        Assert.Equal(WelcomeDrawing.Strokes(BoardFormat.Portrait).Count, state.Actions.Count);
        Assert.All(state.Actions, action => Assert.Equal((int)ActionType.Stroke, action.Type));
        Assert.Equal(start.Me.Id, (await http.GetFromJsonAsync<MeDto>("api/me"))!.Id);
    }

    [Fact]
    public async Task Profile_pictures_are_refused()
    {
        var user = await _app.UserAsync("Mia");

        var response = await user.Http.PutAsync("api/me/avatar", new ByteArrayContent(Jpeg));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, (await user.Http.GetFromJsonAsync<MeDto>("api/me"))!.AvatarVersion);
    }

    [Fact]
    public async Task Pictures_on_boards_are_refused()
    {
        var user = await _app.UserAsync("Jonas");
        var board = await user.CreateBoardAsync();

        var response = await user.Http.PostAsync($"api/boards/{board.Id}/images", new ByteArrayContent(Jpeg));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_profile_cannot_create_more_boards_than_the_demo_allows()
    {
        var user = await _app.UserAsync("Tom");
        for (var i = 0; i < DemoMode.MaxBoardsPerUser; i++) await user.CreateBoardAsync($"Board {i + 1}");

        var response = await user.Http.PostAsJsonAsync("api/boards", new CreateBoardRequest("Noch eins", BoardFormat.Portrait));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(DemoMode.MaxBoardsPerUser, (await user.Http.GetFromJsonAsync<List<BoardSummary>>("api/boards"))!.Count);
    }
}

public class FullDemoTests : IClassFixture<DemoApp>
{
    private readonly DemoApp _app;

    public FullDemoTests(DemoApp app) => _app = app;

    [Fact]
    public async Task A_full_demo_takes_no_more_profiles()
    {
        for (var i = 0; i < DemoMode.MaxUsers; i++) await _app.UserAsync($"Gast {i}");
        var http = _app.CreateClient();

        var register = await http.PostAsJsonAsync("api/register", new RegisterRequest("Zu spät", null));
        var demo = await http.PostAsJsonAsync("api/demo", new { });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, register.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, demo.StatusCode);
    }
}
