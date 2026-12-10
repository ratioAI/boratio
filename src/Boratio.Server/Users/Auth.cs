using System.Security.Cryptography;
using System.Text;
using Boratio.Core;
using Boratio.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Boratio.Server.Users;

/// <summary>Who is calling: the signed-in user and the device (session) the call comes from.</summary>
public sealed record Caller(UserEntity User, int SessionId)
{
    public Guid Id => User.Id;
}

/// <summary>
/// There are no passwords. A device is signed in by a long random secret in an HttpOnly cookie;
/// the server only keeps its hash. A profile gets onto another device with its recovery code.
/// </summary>
public sealed class Auth(BoratioDb db, LiveSessions live)
{
    public const string CookieName = "boratio_session";
    private const string ItemKey = "boratio.caller";

    public static string Hash(string token)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>The caller of this request, or null if the device is not signed in.</summary>
    public async Task<Caller?> FindAsync(HttpContext http)
    {
        if (http.Items.TryGetValue(ItemKey, out var cached)) return cached as Caller;

        Caller? caller = null;
        if (http.Request.Cookies.TryGetValue(CookieName, out var token) && !string.IsNullOrEmpty(token) && token.Length <= 128)
        {
            var hash = Hash(token);
            var session = await db.Sessions.FirstOrDefaultAsync(s => s.TokenHash == hash);
            if (session is not null)
            {
                var user = await db.Users.FirstOrDefaultAsync(u => u.Id == session.UserId);
                if (user is not null)
                {
                    caller = new Caller(user, session.Id);
                    if (DateTime.UtcNow - session.LastSeenUtc > TimeSpan.FromHours(12))
                    {
                        session.LastSeenUtc = DateTime.UtcNow;
                        await db.SaveChangesAsync();
                        WriteCookie(http, token); // keeps the device signed in as long as it is used
                    }
                }
            }
        }
        http.Items[ItemKey] = caller;
        return caller;
    }

    /// <summary>Signs this device in as the given user.</summary>
    public async Task SignInAsync(HttpContext http, UserEntity user)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var session = new SessionEntity
        {
            UserId = user.Id,
            TokenHash = Hash(token),
            CreatedUtc = DateTime.UtcNow,
            LastSeenUtc = DateTime.UtcNow,
        };
        db.Sessions.Add(session);
        await db.SaveChangesAsync();
        WriteCookie(http, token);
        http.Items[ItemKey] = new Caller(user, session.Id);
    }

    public async Task SignOutAsync(HttpContext http, Caller caller)
    {
        await db.Sessions.Where(s => s.Id == caller.SessionId).ExecuteDeleteAsync();
        live.Cut([caller.SessionId]);
        http.Response.Cookies.Delete(CookieName);
        http.Items[ItemKey] = null;
    }

    public async Task<UserEntity> CreateUserAsync(string name)
    {
        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            Name = name,
            RecoveryCode = await NewRecoveryCodeAsync(),
            CreatedUtc = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    public Task<UserEntity?> FindByRecoveryCodeAsync(string? input)
    {
        var code = Codes.Normalize(input);
        return Codes.IsValid(code, Codes.RecoveryLength)
            ? db.Users.FirstOrDefaultAsync(u => u.RecoveryCode == code)
            : Task.FromResult<UserEntity?>(null);
    }

    /// <summary>Gives the user a new recovery code and signs out every device but the calling one.</summary>
    public async Task RenewRecoveryCodeAsync(Caller caller)
    {
        caller.User.RecoveryCode = await NewRecoveryCodeAsync();
        await db.SaveChangesAsync();
        var others = await db.Sessions.Where(s => s.UserId == caller.Id && s.Id != caller.SessionId).Select(s => s.Id).ToListAsync();
        await db.Sessions.Where(s => others.Contains(s.Id)).ExecuteDeleteAsync();
        live.Cut(others); // boards they have open right now close at once
    }

    private async Task<string> NewRecoveryCodeAsync()
    {
        for (;;)
        {
            var code = Codes.NewRecovery();
            if (!await db.Users.AnyAsync(u => u.RecoveryCode == code)) return code;
        }
    }

    private static void WriteCookie(HttpContext http, string token)
        => http.Response.Cookies.Append(CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = SameSiteMode.Lax,
            Secure = http.Request.IsHttps,
            Path = "/",
            MaxAge = TimeSpan.FromDays(400), // the longest browsers accept; renewed while in use
        });
}
