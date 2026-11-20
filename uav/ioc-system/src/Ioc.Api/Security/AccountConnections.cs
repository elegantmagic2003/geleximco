using System.Collections.Concurrent;

namespace Ioc.Api.Security;

// Revoke live connections along with HTTP sessions after logout/account changes.
public sealed class AccountConnections
{
    private readonly ConcurrentDictionary<string, (string Account, Action Abort)> _connections = new();
    public void Add(string connectionId, string account, Action abort) => _connections[connectionId] = (account, abort);
    public void Remove(string connectionId) => _connections.TryRemove(connectionId, out _);
    public void Revoke(Guid account)
    {
        foreach (var (id, connection) in _connections.Where(c => c.Value.Account == account.ToString()))
            if (_connections.TryRemove(id, out _)) connection.Abort();
    }
}
