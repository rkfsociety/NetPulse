using System.Net;

namespace NetPulse.Core;

public sealed record ConnectionEndpoint(string Address, int Port)
{
    public static ConnectionEndpoint Parse(string value)
    {
        int colon = value.LastIndexOf(':');
        if (colon < 0 || !int.TryParse(value[(colon + 1)..], out int port) || port is < 0 or > 65535)
            return new(value, 0);
        return new(value[..colon].Trim('[', ']'), port);
    }
}

public static class ConnectionDisplay
{
    public static void Reconcile<T>(IList<T> current, IReadOnlyList<T> desired, Action<int, int> move) where T : notnull
    {
        var wanted = desired.ToHashSet();
        for (int i = current.Count - 1; i >= 0; i--)
            if (!wanted.Contains(current[i])) current.RemoveAt(i);
        for (int i = 0; i < desired.Count; i++)
        {
            if (i < current.Count && EqualityComparer<T>.Default.Equals(current[i], desired[i])) continue;
            int existing = -1;
            for (int j = i + 1; j < current.Count; j++)
                if (EqualityComparer<T>.Default.Equals(current[j], desired[i])) { existing = j; break; }
            if (existing >= 0) move(existing, i);
            else current.Insert(i, desired[i]);
        }
        while (current.Count > desired.Count) current.RemoveAt(current.Count - 1);
    }

    public static bool IsLocal(ConnectionEndpoint remote, IReadOnlySet<string> localAddresses)
        => remote.Port != 0 && (IPAddress.TryParse(remote.Address, out var ip) && IPAddress.IsLoopback(ip)
            || localAddresses.Contains(remote.Address));

    public static bool Matches(ConnectionInfo connection, string query)
        => string.IsNullOrWhiteSpace(query) || string.Join(" ", connection.Application, connection.Path,
            connection.Pid, connection.Protocol, connection.Local, connection.Remote, connection.State)
            .Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);
}
