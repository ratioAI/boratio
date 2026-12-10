using System.Security.Cryptography;
using Boratio.Core;
using Boratio.Server.Boards;
using Boratio.Server.Storage;
using Boratio.Server.Users;

namespace Boratio.Server.Demo;

/// <summary>Lets a visitor into the demo with one tap: a guest profile and a board that is not empty.</summary>
public sealed class DemoStarter(Auth auth, BoardDirectory directory, BoardService boards)
{
    public const string BoardName = "Probe-Board";

    /// <summary>Creates the guest, signs this device in and returns the guest with the id of the new board.</summary>
    public async Task<(UserEntity Guest, int BoardId)> StartAsync(HttpContext http)
    {
        var guest = await auth.CreateUserAsync($"Gast {RandomNumberGenerator.GetInt32(1000, 10000)}");
        await auth.SignInAsync(http, guest);

        var board = await directory.CreateAsync(guest.Id, BoardName, BoardFormat.Portrait);
        foreach (var points in WelcomeDrawing.Strokes(board.Format))
        {
            var stroke = new ActionInput(
                Guid.NewGuid(), (int)ActionType.Stroke, WelcomeDrawing.Color, WelcomeDrawing.Width, PointCodec.Encode(points));
            await boards.CommitAsync(board.Id, board.Format, guest.Id, stroke);
        }
        return (guest, board.Id);
    }
}
