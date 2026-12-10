using System.Security.Cryptography;
using System.Text;
using Boratio.Core;
using Boratio.Server.Boards;
using Boratio.Server.Demo;
using Boratio.Server.Storage;
using Boratio.Server.Users;
using Microsoft.EntityFrameworkCore;
using QRCoder;

namespace Boratio.Server;

/// <summary>The web API of the app: profile, boards, members. Drawing itself goes through the hub.</summary>
public static class Api
{
    public const string AttemptsPolicy = "attempts";
    public const string HealthCors = "health";
    private const string DemoFull = "Die Demo ist gerade voll. Bitte versuch es später noch einmal.";
    private const string NoPicturesInDemo = "In der Demo sind Bilder abgeschaltet.";
    private const int MaxAvatarBytes = 400 * 1024;
    private const int MaxThumbnailBytes = 400 * 1024;

    private static IResult Error(string message, int status = 400) => Results.Json(new ErrorDto(message), statusCode: status);

    private static MeDto Me(UserEntity u) => new(u.Id, u.Name, u.AvatarVersion, Codes.Format(u.RecoveryCode));

    private static Caller Caller(this HttpContext http) => (Caller)http.Items[CallerKey]!;

    private const string CallerKey = "boratio.api.caller";

    public static void MapBoratioApi(this WebApplication app)
    {
        var api = app.MapGroup("/api").AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (BoardException e)
            {
                return Error(e.Message);
            }
        });

        // ------------------------------------------------------------ without a profile

        api.MapGet("/server", (IConfiguration config, DemoMode demo)
            => new ServerInfo(!string.IsNullOrWhiteSpace(config["Boratio:AccessCode"]), demo.Enabled));

        // Tells whether the server is up. A page on another site may ask too (see "Boratio:HealthOrigin").
        api.MapGet("/health", () => new HealthDto("ok")).RequireCors(HealthCors);

        api.MapPost("/demo", async (DemoMode demo, DemoStarter starter, BoratioDb db, HttpContext http) =>
        {
            if (!demo.Enabled) return Results.NotFound();
            if (await IsDemoFullAsync(demo, db)) return Error(DemoFull, 503);
            var (guest, boardId) = await starter.StartAsync(http);
            return Results.Ok(new DemoStart(Me(guest), boardId));
        }).RequireRateLimiting(AttemptsPolicy);

        api.MapPost("/register", async (RegisterRequest request, Auth auth, IConfiguration config, DemoMode demo, BoratioDb db, HttpContext http) =>
        {
            var required = config["Boratio:AccessCode"]?.Trim();
            if (!string.IsNullOrEmpty(required) && !SameText(required, request.AccessCode?.Trim() ?? ""))
                return Error("Der Zugangscode stimmt nicht.", 403);
            if (await IsDemoFullAsync(demo, db)) return Error(DemoFull, 503);
            var name = Names.Clean(request.Name, Names.MaxUser);
            if (name is null) return Error("Bitte gib einen Namen ein (höchstens 24 Zeichen).");

            var user = await auth.CreateUserAsync(name);
            await auth.SignInAsync(http, user);
            return Results.Ok(Me(user));
        }).RequireRateLimiting(AttemptsPolicy);

        api.MapPost("/restore", async (RestoreRequest request, Auth auth, HttpContext http) =>
        {
            var user = await auth.FindByRecoveryCodeAsync(request.Code);
            if (user is null) return Error("Diesen Wiederherstellungscode gibt es nicht.", 404);
            await auth.SignInAsync(http, user);
            return Results.Ok(Me(user));
        }).RequireRateLimiting(AttemptsPolicy);

        // ------------------------------------------------------------ signed in

        var my = api.MapGroup("").AddEndpointFilter(async (context, next) =>
        {
            var auth = context.HttpContext.RequestServices.GetRequiredService<Auth>();
            var caller = await auth.FindAsync(context.HttpContext);
            if (caller is null) return Error("Nicht angemeldet.", 401);
            context.HttpContext.Items[CallerKey] = caller;
            return await next(context);
        });

        my.MapGet("/me", (HttpContext http) => Me(http.Caller().User));

        my.MapPut("/me", async (NameRequest request, HttpContext http, BoratioDb db, BoardDirectory directory, BoardNotifier notifier, Presence presence) =>
        {
            var caller = http.Caller();
            var name = Names.Clean(request.Name, Names.MaxUser);
            if (name is null) return Error("Bitte gib einen Namen ein (höchstens 24 Zeichen).");
            caller.User.Name = name;
            await db.SaveChangesAsync();
            await TellBoardsAsync(caller.Id, directory, notifier, presence);
            return Results.Ok(Me(caller.User));
        });

        my.MapPut("/me/avatar", async (HttpContext http, BoratioDb db, DataPaths paths, BoardDirectory directory, BoardNotifier notifier, Presence presence, DemoMode demo) =>
        {
            if (demo.Enabled) return Error(NoPicturesInDemo, 403);
            var caller = http.Caller();
            var bytes = await ReadBodyAsync(http, MaxAvatarBytes);
            if (bytes is null || !IsJpeg(bytes)) return Error("Das Bild konnte nicht übernommen werden.");
            await File.WriteAllBytesAsync(paths.Avatar(caller.Id), bytes);
            caller.User.AvatarVersion++;
            await db.SaveChangesAsync();
            await TellBoardsAsync(caller.Id, directory, notifier, presence);
            return Results.Ok(Me(caller.User));
        });

        my.MapDelete("/me/avatar", async (HttpContext http, BoratioDb db, DataPaths paths, BoardDirectory directory, BoardNotifier notifier, Presence presence) =>
        {
            var caller = http.Caller();
            try { File.Delete(paths.Avatar(caller.Id)); } catch (IOException) { }
            caller.User.AvatarVersion = 0;
            await db.SaveChangesAsync();
            await TellBoardsAsync(caller.Id, directory, notifier, presence);
            return Results.Ok(Me(caller.User));
        });

        my.MapPost("/me/recovery-code", async (HttpContext http, Auth auth) =>
        {
            var caller = http.Caller();
            await auth.RenewRecoveryCodeAsync(caller);
            return Me(caller.User);
        });

        // A QR code with a link to this server that carries the recovery code behind the "#",
        // which browsers never send to a server.
        my.MapGet("/me/recovery-qr", (HttpContext http) =>
        {
            var link = $"{http.Request.Scheme}://{http.Request.Host}/willkommen#{Codes.Format(http.Caller().User.RecoveryCode)}";
            http.Response.Headers.CacheControl = "no-store";
            return Results.Text(QrSvg(link), "image/svg+xml");
        });

        my.MapPost("/logout", async (HttpContext http, Auth auth) =>
        {
            await auth.SignOutAsync(http, http.Caller());
            return Results.NoContent();
        });

        my.MapGet("/avatars/{userId:guid}", (Guid userId, DataPaths paths, HttpContext http) =>
        {
            var file = paths.Avatar(userId);
            if (!File.Exists(file)) return Results.NotFound();
            // The address contains the picture's version, so a copy may be kept forever.
            http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            return Results.File(file, "image/jpeg");
        });

        // ------------------------------------------------------------ boards

        my.MapGet("/boards", (HttpContext http, BoardDirectory directory) => directory.ListAsync(http.Caller().Id));

        my.MapPost("/boards", async (CreateBoardRequest request, HttpContext http, BoardDirectory directory, DemoMode demo) =>
        {
            var user = http.Caller().Id;
            if (demo.Enabled && await directory.CountBoardsCreatedByAsync(user) >= DemoMode.MaxBoardsPerUser)
                return Error($"In der Demo sind höchstens {DemoMode.MaxBoardsPerUser} Boards möglich.", 403);
            var board = await directory.CreateAsync(user, request.Name, request.Format);
            return Results.Ok(await directory.InfoAsync(board.Id));
        });

        my.MapPost("/boards/join", async (JoinBoardRequest request, HttpContext http, BoardDirectory directory, BoardNotifier notifier) =>
        {
            var board = await directory.JoinAsync(http.Caller().Id, request.Code);
            if (board is null) return Error("Diesen Einladungscode gibt es nicht.", 404);
            var info = await directory.InfoAsync(board.Id);
            await notifier.InfoAsync(info);
            return Results.Ok(info);
        }).RequireRateLimiting(AttemptsPolicy);

        my.MapGet("/boards/{boardId:int}", async (int boardId, HttpContext http, BoardDirectory directory) =>
        {
            await directory.RequireAsync(boardId, http.Caller().Id, BoardOperation.Use);
            return await directory.InfoAsync(boardId);
        });

        my.MapPut("/boards/{boardId:int}", async (int boardId, NameRequest request, HttpContext http, BoardDirectory directory, BoardNotifier notifier) =>
        {
            await directory.RenameAsync(boardId, http.Caller().Id, request.Name);
            var info = await directory.InfoAsync(boardId);
            await notifier.InfoAsync(info);
            return info;
        });

        my.MapDelete("/boards/{boardId:int}", async (int boardId, HttpContext http, BoardDirectory directory, BoardNotifier notifier, BoardLocks locks) =>
        {
            using (await locks.EnterAsync(boardId))
            {
                await directory.DeleteAsync(boardId, http.Caller().Id);
                await notifier.CloseAsync(boardId, null, "Das Board wurde gelöscht.");
            }
            return Results.NoContent();
        });

        my.MapGet("/boards/{boardId:int}/invite", async (int boardId, HttpContext http, BoardDirectory directory) =>
        {
            var board = await directory.RequireAsync(boardId, http.Caller().Id, BoardOperation.Use);
            return new InviteDto(Codes.Format(board.InviteCode));
        });

        my.MapPost("/boards/{boardId:int}/invite", async (int boardId, HttpContext http, BoardDirectory directory)
            => new InviteDto(Codes.Format(await directory.RenewInviteAsync(boardId, http.Caller().Id))));

        my.MapDelete("/boards/{boardId:int}/members/{userId:guid}", async (int boardId, Guid userId, HttpContext http, BoardDirectory directory, BoardNotifier notifier, BoardLocks locks) =>
        {
            var actor = http.Caller().Id;
            using (await locks.EnterAsync(boardId))
            {
                await directory.RemoveMemberAsync(boardId, actor, userId);
                await notifier.CloseAsync(boardId, userId,
                    userId == actor ? "Du hast das Board verlassen." : "Du wurdest aus dem Board entfernt.");
            }
            await notifier.InfoAsync(await directory.InfoAsync(boardId));
            return Results.NoContent();
        });

        my.MapPost("/boards/{boardId:int}/creator", async (int boardId, UserRequest request, HttpContext http, BoardDirectory directory, BoardNotifier notifier) =>
        {
            await directory.HandOverAsync(boardId, http.Caller().Id, request.UserId);
            var info = await directory.InfoAsync(boardId);
            await notifier.InfoAsync(info);
            return info;
        });

        my.MapPut("/boards/{boardId:int}/thumbnail", async (int boardId, HttpContext http, BoardDirectory directory) =>
        {
            var bytes = await ReadBodyAsync(http, MaxThumbnailBytes);
            if (bytes is null || !IsPng(bytes)) return Error("Das Vorschaubild konnte nicht übernommen werden.");
            await directory.SetThumbnailAsync(boardId, http.Caller().Id, bytes);
            return Results.NoContent();
        });

        my.MapGet("/boards/{boardId:int}/thumbnail", async (int boardId, HttpContext http, BoardDirectory directory, DataPaths paths) =>
        {
            await directory.RequireAsync(boardId, http.Caller().Id, BoardOperation.Use);
            var file = paths.Thumbnail(boardId);
            if (!File.Exists(file)) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            return Results.File(file, "image/png");
        });

        // A picture is uploaded first; the answer's id is then placed on the board with an action.
        my.MapPost("/boards/{boardId:int}/images", async (int boardId, HttpContext http, BoardDirectory directory, ImageStore images, DemoMode demo) =>
        {
            if (demo.Enabled) return Error(NoPicturesInDemo, 403);
            await directory.RequireAsync(boardId, http.Caller().Id, BoardOperation.Use);
            var bytes = await ReadBodyAsync(http, ImageRules.MaxFileBytes);
            if (bytes is null || !IsJpeg(bytes)) return Error("Das Bild konnte nicht übernommen werden.");
            return Results.Ok(new ImageDto(await images.SaveAsync(boardId, http.Caller().Id, bytes)));
        });

        // A picture never changes either.
        my.MapGet("/boards/{boardId:int}/images/{imageId:guid}", async (int boardId, Guid imageId, HttpContext http, BoardDirectory directory, ImageStore images) =>
        {
            await directory.RequireAsync(boardId, http.Caller().Id, BoardOperation.Use);
            var file = await images.FileAsync(boardId, imageId);
            if (file is null) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(file, "image/jpeg");
        });

        // A chunk never changes (its number is never reused), so browsers may keep it forever.
        my.MapGet("/boards/{boardId:int}/chunks/{number:int}", async (int boardId, int number, HttpContext http, BoardDirectory directory, BoardService boards) =>
        {
            await directory.RequireAsync(boardId, http.Caller().Id, BoardOperation.Use);
            var data = await boards.GetChunkAsync(boardId, number);
            if (data is null) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            return Results.Bytes(data, "application/octet-stream");
        });

        api.MapFallback(() => Results.NotFound());
    }

    /// <summary>Name or picture changed: the boards the user has open show it at once.</summary>
    private static async Task TellBoardsAsync(Guid user, BoardDirectory directory, BoardNotifier notifier, Presence presence)
    {
        foreach (var boardId in presence.BoardsOf(user))
            await notifier.InfoAsync(await directory.InfoAsync(boardId));
    }

    private static async Task<bool> IsDemoFullAsync(DemoMode demo, BoratioDb db)
        => demo.Enabled && await db.Users.CountAsync() >= DemoMode.MaxUsers;

    private static bool SameText(string a, string b)
        => CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    private static async Task<byte[]?> ReadBodyAsync(HttpContext http, int max)
    {
        if (http.Request.ContentLength > max) return null;
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + read > max) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.Length == 0 ? null : buffer.ToArray();
    }

    private static bool IsJpeg(byte[] b) => b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;

    private static bool IsPng(byte[] b)
        => b.Length > 8 && b.AsSpan(0, 8).SequenceEqual<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

    private static string QrSvg(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var size = data.ModuleMatrix.Count;
        var path = new StringBuilder();
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                if (data.ModuleMatrix[y][x]) path.Append($"M{x} {y}h1v1h-1z");
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {size} {size}\" shape-rendering=\"crispEdges\">"
             + $"<rect width=\"{size}\" height=\"{size}\" fill=\"#fff\"/><path d=\"{path}\" fill=\"#17161f\"/></svg>";
    }
}
