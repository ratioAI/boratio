using System.Net.Http.Json;
using Boratio.Core;
using Boratio.Server.Boards;
using Microsoft.AspNetCore.SignalR.Client;

namespace Boratio.Tests;

/// <summary>A device that is signed out loses its open board at once, not at the next reconnect.</summary>
public class SignedOutDeviceTests : IClassFixture<BoratioApp>
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private readonly BoratioApp _app;

    public SignedOutDeviceTests(BoratioApp app) => _app = app;

    private static Task ClosedAsync(HubConnection connection)
    {
        var closed = new TaskCompletionSource();
        connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        return closed.Task;
    }

    private async Task<(HttpClient Http, string Cookie)> SecondDeviceAsync(TestUser user)
    {
        var http = _app.CreateClient();
        var response = await http.PostAsJsonAsync("api/restore", new RestoreRequest(user.Me.RecoveryCode));
        response.EnsureSuccessStatusCode();
        return (http, BoratioApp.SessionCookie(response));
    }

    [Fact]
    public async Task A_new_recovery_code_closes_the_boards_open_on_the_other_devices()
    {
        var user = await _app.MemberAsync("Lena");
        var second = await SecondDeviceAsync(user);
        await using var stolen = await _app.JoinAsync(user);
        var closed = ClosedAsync(stolen);
        await using var mine = await _app.ConnectAsync(cookie: second.Cookie);
        await mine.InvokeAsync<BoardState>("Join", 1);

        (await second.Http.PostAsync("api/me/recovery-code", null)).EnsureSuccessStatusCode();

        await closed.WaitAsync(Wait);
        Assert.Equal(HubConnectionState.Connected, mine.State);
        await mine.InvokeAsync<BoardState>("Join", 1); // the device that asked for the new code goes on
    }

    [Fact]
    public async Task Signing_out_closes_the_board_open_on_this_device_only()
    {
        var user = await _app.MemberAsync("Mara");
        var second = await SecondDeviceAsync(user);
        await using var here = await _app.ConnectAsync(cookie: second.Cookie);
        await here.InvokeAsync<BoardState>("Join", 1);
        var closed = ClosedAsync(here);
        await using var other = await _app.JoinAsync(user);

        (await second.Http.PostAsync("api/logout", null)).EnsureSuccessStatusCode();

        await closed.WaitAsync(Wait);
        Assert.Equal(HubConnectionState.Connected, other.State);
        await other.InvokeAsync<BoardState>("Join", 1);
    }
}
