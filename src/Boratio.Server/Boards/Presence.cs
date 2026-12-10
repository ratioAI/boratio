namespace Boratio.Server.Boards;

/// <summary>Knows which connection has which board open, and thereby who is in a board right now.</summary>
public sealed class Presence
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (Guid User, int Board)> _connections = new();

    public void Enter(string connectionId, Guid user, int boardId)
    {
        lock (_gate) _connections[connectionId] = (user, boardId);
    }

    /// <returns>the board the connection had open, if any</returns>
    public int? Leave(string connectionId)
    {
        lock (_gate)
            return _connections.Remove(connectionId, out var entry) ? entry.Board : null;
    }

    public bool IsIn(string connectionId, int boardId)
    {
        lock (_gate) return _connections.TryGetValue(connectionId, out var entry) && entry.Board == boardId;
    }

    /// <summary>The users who have the board open right now.</summary>
    public List<Guid> Online(int boardId)
    {
        lock (_gate)
            return _connections.Values.Where(e => e.Board == boardId).Select(e => e.User).Distinct().ToList();
    }

    /// <summary>Connections that have the board open; of one user, or of everybody.</summary>
    public List<string> Connections(int boardId, Guid? user = null)
    {
        lock (_gate)
            return _connections.Where(e => e.Value.Board == boardId && (user is null || e.Value.User == user))
                .Select(e => e.Key).ToList();
    }

    /// <summary>The boards the user has open on any device right now.</summary>
    public List<int> BoardsOf(Guid user)
    {
        lock (_gate)
            return _connections.Values.Where(e => e.User == user).Select(e => e.Board).Distinct().ToList();
    }
}
