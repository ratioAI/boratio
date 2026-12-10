using System.Net.Http.Json;
using Boratio.Core;
using Boratio.Server.Boards;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;

namespace Boratio.Tests;

/// <summary>A profile on its own "device": an HTTP client that keeps the session cookie.</summary>
public sealed record TestUser(HttpClient Http, MeDto Me, string Cookie)
{
    public Guid Id => Me.Id;

    public async Task<BoardInfo> CreateBoardAsync(string name = "Testboard", BoardFormat format = BoardFormat.Portrait)
    {
        var response = await Http.PostAsJsonAsync("api/boards", new CreateBoardRequest(name, format));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BoardInfo>())!;
    }

    public async Task<string> InviteCodeAsync(int boardId)
        => (await Http.GetFromJsonAsync<InviteDto>($"api/boards/{boardId}/invite"))!.Code;

    public Task<HttpResponseMessage> JoinBoardAsync(string code)
        => Http.PostAsJsonAsync("api/boards/join", new JoinBoardRequest(code));
}

/// <summary>Runs the real server in memory with its own temporary data directory.</summary>
public class BoratioApp : WebApplicationFactory<Program>
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "boratio-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TestUser? _owner;

    public const string HealthOrigin = "https://portfolio.example";

    protected virtual string? AccessCode => null;

    protected virtual bool Demo => false;

    public string DataDir => _dataDir;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Boratio:DataDir", _dataDir);
        builder.UseSetting("Boratio:AttemptsPerMinute", "1000000");
        builder.UseSetting("Boratio:AccessCode", AccessCode ?? "");
        builder.UseSetting("Boratio:Demo", Demo ? "true" : "false");
        builder.UseSetting("Boratio:HealthOrigin", HealthOrigin);
    }

    /// <summary>Creates a new profile.</summary>
    public async Task<TestUser> UserAsync(string name = "Test")
    {
        var http = CreateClient();
        var response = await http.PostAsJsonAsync("api/register", new RegisterRequest(name, AccessCode));
        response.EnsureSuccessStatusCode();
        return new TestUser(http, (await response.Content.ReadFromJsonAsync<MeDto>())!, SessionCookie(response));
    }

    public static string SessionCookie(HttpResponseMessage response)
        => response.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("boratio_session=")).Split(';')[0];

    /// <summary>The creator of the shared test board (board 1, "Unser Board").</summary>
    public async Task<TestUser> OwnerAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_owner is null)
            {
                var owner = await UserAsync("Besitzer");
                var board = await owner.CreateBoardAsync("Unser Board");
                Assert.Equal(1, board.Id);
                _owner = owner;
            }
            return _owner;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A new profile that is a member of the shared test board.</summary>
    public async Task<TestUser> MemberAsync(string name = "Mitglied")
    {
        var owner = await OwnerAsync();
        var user = await UserAsync(name);
        (await user.JoinBoardAsync(await owner.InviteCodeAsync(1))).EnsureSuccessStatusCode();
        return user;
    }

    public async Task<HubConnection> ConnectAsync(TestUser? user = null, string? cookie = null)
    {
        cookie ??= (user ?? await MemberAsync()).Cookie;
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(Server.BaseAddress, "hubs/board"), options =>
            {
                options.HttpMessageHandlerFactory = _ => Server.CreateHandler();
                if (cookie.Length > 0) options.Headers["Cookie"] = cookie;
            })
            .Build();
        await connection.StartAsync();
        return connection;
    }

    /// <summary>Connects (as a new member unless a user is given) and opens a board.</summary>
    public async Task<HubConnection> JoinAsync(TestUser? user = null, int boardId = 1)
    {
        var connection = await ConnectAsync(user);
        await connection.InvokeAsync<BoardState>("Join", boardId);
        return connection;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dataDir, recursive: true); } catch (IOException) { }
    }
}
