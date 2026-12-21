using NetPulse.Core;

namespace NetPulse.Helper;

internal static class ConnectionTable
{
    internal static IEnumerable<(FlowKey Key, uint Pid)> Read()
        => Convert(WindowsConnectionTable.Read());

    internal static IEnumerable<(FlowKey Key, uint Pid)> Convert(IEnumerable<ConnectionInfo> rows)
    {
        foreach (var row in rows)
        {
            if (row.State == "Listen") continue;
            static (string Address, ushort Port) Parse(string endpoint)
            {
                int separator = endpoint.LastIndexOf(':');
                return (endpoint[..separator].Trim('[', ']'), ushort.Parse(endpoint[(separator + 1)..], System.Globalization.CultureInfo.InvariantCulture));
            }
            var local = Parse(row.Local);
            var remote = row.Remote == "-" ? (row.Local.StartsWith('[') ? "::" : "0.0.0.0", (ushort)0) : Parse(row.Remote);
            yield return (new(local.Address, local.Port, remote.Item1, remote.Item2, row.Protocol == "TCP" ? (byte)6 : (byte)17), row.Pid);
        }
    }
}
