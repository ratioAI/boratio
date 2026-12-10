using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace Boratio.Server.Users;

/// <summary>
/// Knows the realtime connections of every signed-in device. A connection proves who it is only
/// once, when it is opened; so when a device is signed out, its connections are cut here.
/// </summary>
public sealed class LiveSessions
{
    private readonly ConcurrentDictionary<string, (int Session, HubCallerContext Connection)> _connections = new();

    public void Add(int sessionId, HubCallerContext connection)
        => _connections[connection.ConnectionId] = (sessionId, connection);

    public void Remove(string connectionId) => _connections.TryRemove(connectionId, out _);

    /// <summary>Closes every connection of the given devices.</summary>
    public void Cut(IReadOnlyCollection<int> sessionIds)
    {
        foreach (var (_, entry) in _connections)
            if (sessionIds.Contains(entry.Session))
                entry.Connection.Abort();
    }
}
