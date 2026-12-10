using System.Net;
using System.Net.Http.Json;
using Boratio.Core;
using Microsoft.AspNetCore.Hosting;

namespace Boratio.Tests;

/// <summary>The server as it runs on the home server: behind a proxy that does HTTPS.</summary>
public sealed class ProxiedApp : BoratioApp
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Boratio:BehindProxy", "true");
        builder.UseSetting("Boratio:AttemptsPerMinute", "2");
    }
}

public sealed class StrictApp : BoratioApp
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Boratio:AttemptsPerMinute", "2");
    }
}

public class BehindProxyTests : IClassFixture<ProxiedApp>
{
    private readonly ProxiedApp _app;

    public BehindProxyTests(ProxiedApp app) => _app = app;

    [Fact]
    public async Task The_session_cookie_is_secure_when_the_proxy_received_the_request_by_https()
    {
        var response = await RegisterAsync(_app, "203.0.113.10", "https");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("secure", SessionCookieLine(response), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Attempts_are_counted_per_address_of_the_visitor_not_of_the_proxy()
    {
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(_app, "203.0.113.20", "https")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(_app, "203.0.113.20", "https")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await RegisterAsync(_app, "203.0.113.20", "https")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(_app, "203.0.113.21", "https")).StatusCode);
    }

    internal static async Task<HttpResponseMessage> RegisterAsync(BoratioApp app, string address, string scheme)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "api/register")
        {
            Content = JsonContent.Create(new RegisterRequest("Gast", null)),
        };
        request.Headers.Add("X-Forwarded-For", address);
        request.Headers.Add("X-Forwarded-Proto", scheme);
        return await app.CreateClient().SendAsync(request);
    }

    internal static string SessionCookieLine(HttpResponseMessage response)
        => response.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("boratio_session="));
}

public class WithoutProxyTests : IClassFixture<StrictApp>
{
    private readonly StrictApp _app;

    public WithoutProxyTests(StrictApp app) => _app = app;

    [Fact]
    public async Task Forwarded_headers_are_ignored_unless_the_server_is_told_it_runs_behind_a_proxy()
    {
        // Anybody can send these headers. Without a proxy they must change neither the address
        // attempts are counted for nor what counts as HTTPS.
        var first = await BehindProxyTests.RegisterAsync(_app, "203.0.113.30", "https");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.DoesNotContain("secure", BehindProxyTests.SessionCookieLine(first), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.OK, (await BehindProxyTests.RegisterAsync(_app, "203.0.113.31", "https")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await BehindProxyTests.RegisterAsync(_app, "203.0.113.32", "https")).StatusCode);
    }
}
