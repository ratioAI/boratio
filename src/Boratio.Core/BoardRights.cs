namespace Boratio.Core;

public enum BoardOperation
{
    /// <summary>Open the board, draw, wipe, clear, see members and the invite code.</summary>
    Use,
    Rename,
    Delete,
    RenewInvite,
    /// <summary>Take a member out of the board. The target may be the actor (leaving).</summary>
    RemoveMember,
    /// <summary>Make another member the creator.</summary>
    HandOver,
}

/// <summary>
/// Who may do what in a board. The creator manages the board; everybody else is a plain member.
/// The creator cannot leave: the role is handed over first, or the board is deleted.
/// </summary>
public static class BoardRights
{
    /// <returns>null if allowed, otherwise the reason (shown to the user).</returns>
    public static string? Check(
        BoardOperation operation, bool actorIsMember, bool actorIsCreator,
        bool targetIsActor = false, bool targetIsMember = true)
    {
        if (!actorIsMember) return "Du bist kein Mitglied dieses Boards.";

        switch (operation)
        {
            case BoardOperation.Use:
                return null;

            case BoardOperation.Rename:
            case BoardOperation.Delete:
            case BoardOperation.RenewInvite:
                return actorIsCreator ? null : "Das darf nur, wer das Board erstellt hat.";

            case BoardOperation.RemoveMember:
                if (targetIsActor)
                    return actorIsCreator
                        ? "Gib das Board zuerst an jemand anderen ab oder lösche es."
                        : null;
                if (!actorIsCreator) return "Das darf nur, wer das Board erstellt hat.";
                return targetIsMember ? null : "Diese Person ist kein Mitglied des Boards.";

            case BoardOperation.HandOver:
                if (!actorIsCreator) return "Das darf nur, wer das Board erstellt hat.";
                if (targetIsActor) return "Das Board gehört dir bereits.";
                return targetIsMember ? null : "Diese Person ist kein Mitglied des Boards.";

            default:
                throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }
}
