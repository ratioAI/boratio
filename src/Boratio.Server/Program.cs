using System.Threading.RateLimiting;
using Boratio.Server;
using Boratio.Server.Boards;
using Boratio.Server.Demo;
using Boratio.Server.Hubs;
using Boratio.Server.Storage;
using Boratio.Server.Users;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<DataPaths>();
builder.Services.AddDbContext<BoratioDb>((sp, options) =>
    options.UseSqlite($"Data Source={sp.GetRequiredService<DataPaths>().Database}"));
builder.Services.AddSingleton<BoardLocks>();
builder.Services.AddSingleton<Presence>();
builder.Services.AddSingleton<LiveSessions>();
builder.Services.AddSingleton<BoardNotifier>();
builder.Services.AddScoped<ImageStore>();
builder.Services.AddScoped<BoardService>();
builder.Services.AddScoped<BoardDirectory>();
builder.Services.AddScoped<Auth>();
builder.Services.AddSingleton<DemoMode>();
builder.Services.AddScoped<DemoStarter>();

// One other site may read the status address from a browser: the page that links to the demo
// and wakes it ("Boratio:HealthOrigin"). Everything else stays closed to other sites.
builder.Services.AddCors();
builder.Services.AddOptions<CorsOptions>().Configure<IConfiguration>((options, config) =>
    options.AddPolicy(Api.HealthCors, policy =>
    {
        var origin = config["Boratio:HealthOrigin"]?.Trim();
        if (!string.IsNullOrEmpty(origin)) policy.WithOrigins(origin).WithMethods("GET");
    }));

builder.Services.AddSignalR(options =>
{
    // A full stroke (5000 points, base64) must fit into one message.
    options.MaximumReceiveMessageSize = 256 * 1024;
});

// Frozen chunks are binary and compress well.
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Append("application/octet-stream");
});

// Codes (access, recovery, invite) cannot be guessed by trying: only a few attempts per minute
// and address. "Boratio:AttemptsPerMinute" changes the number.
var attempts = builder.Configuration.GetValue("Boratio:AttemptsPerMinute", 20);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(Api.AttemptsPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = attempts, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BoratioDb>();
    db.Database.Migrate();
    db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    // Pictures that were uploaded but never placed.
    await scope.ServiceProvider.GetRequiredService<ImageStore>().SweepAsync(DateTime.UtcNow);
}

// Behind a proxy that does HTTPS (Docker setup), every request arrives from the proxy by plain
// HTTP. "Boratio:BehindProxy" makes the server believe what the proxy says about the visitor:
// the address (attempts are counted per visitor) and that HTTPS was used (secure cookie).
// Only for setups where the server cannot be reached past the proxy – anybody can send these headers.
if (app.Configuration.GetValue("Boratio:BehindProxy", false))
{
    var forwarded = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    };
    // The proxy's address inside the Docker network is not known in advance.
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
    app.UseForwardedHeaders(forwarded);
}

// With HTTPS set up, "Boratio:RedirectToHttps" sends everybody who comes by plain HTTP there.
if (app.Configuration.GetValue("Boratio:RedirectToHttps", false)) app.UseHttpsRedirection();

app.UseResponseCompression();
app.UseCors();
app.UseRateLimiter();

// Serves the Blazor app, its framework files and everything in wwwroot (fingerprinted, compressed).
app.MapStaticAssets();

app.MapHub<BoardHub>("/hubs/board");
app.MapBoratioApi();

app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;
