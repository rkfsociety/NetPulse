using System.Net;
using System.Runtime.InteropServices;

namespace NetPulse.Core;

public static class WindowsConnectionTable
{
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(nint table, ref int size, bool order, int family, int tableClass, uint reserved);
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(nint table, ref int size, bool order, int family, int tableClass, uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct Tcp4 { public uint State, Local, LocalPort, Remote, RemotePort, Pid; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Udp4 { public uint Local, LocalPort, Pid; }
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Tcp6
    {
        public fixed byte Local[16];
        public uint LocalScope, LocalPort;
        public fixed byte Remote[16];
        public uint RemoteScope, RemotePort, State, Pid;
    }
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Udp6
    {
        public fixed byte Local[16];
        public uint Scope, Port, Pid;
    }

    private static ushort Port(uint port) => (ushort)IPAddress.NetworkToHostOrder(unchecked((short)port));
    private static string V4(uint value) => new IPAddress(BitConverter.GetBytes(value)).ToString();
    private static unsafe string V6(byte* bytes) => PacketParser.Address(new ReadOnlySpan<byte>(bytes, 16));

    public static string Endpoint(string address, ushort port) =>
        address.Contains(':') ? $"[{address}]:{port}" : $"{address}:{port}";

    private static string State(uint state) => state switch
    {
        1 => "Closed", 2 => "Listen", 3 => "SynSent", 4 => "SynReceived",
        5 => "Established", 6 => "FinWait1", 7 => "FinWait2", 8 => "CloseWait",
        9 => "Closing", 10 => "LastAck", 11 => "TimeWait", 12 => "DeleteTcb",
        _ => $"Unknown ({state})"
    };

    public static unsafe ConnectionInfo[] Read()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var result = new List<ConnectionInfo>();
        foreach (int family in new[] { 2, 23 })
        foreach (bool tcp in new[] { true, false })
        {
            int size = 0;
            uint Query(nint ptr, ref int len) => tcp
                ? GetExtendedTcpTable(ptr, ref len, false, family, 5, 0)
                : GetExtendedUdpTable(ptr, ref len, false, family, 1, 0);
            Query(0, ref size);
            for (int attempt = 0; size > 0 && attempt < 3; attempt++)
            {
                int capacity = size;
                nint memory = Marshal.AllocHGlobal(capacity);
                try
                {
                    uint status = Query(memory, ref size);
                    if (status == 122) continue;
                    if (status != 0) break;
                    int count = Marshal.ReadInt32(memory);
                    int stride = family == 2 ? (tcp ? sizeof(Tcp4) : sizeof(Udp4)) : (tcp ? sizeof(Tcp6) : sizeof(Udp6));
                    if (count < 0 || count > (capacity - 4) / stride) break;
                    byte* row = (byte*)memory + 4;
                    for (int i = 0; i < count; i++, row += stride)
                    {
                        string local, remote;
                        ushort lp, rp;
                        uint pid, state;
                        if (family == 2 && tcp)
                        {
                            var r = *(Tcp4*)row;
                            local = V4(r.Local); lp = Port(r.LocalPort); remote = V4(r.Remote); rp = Port(r.RemotePort); pid = r.Pid; state = r.State;
                        }
                        else if (family == 2)
                        {
                            var r = *(Udp4*)row;
                            local = V4(r.Local); lp = Port(r.LocalPort); remote = "0.0.0.0"; rp = 0; pid = r.Pid; state = 0;
                        }
                        else if (tcp)
                        {
                            var r = *(Tcp6*)row;
                            local = V6(r.Local); lp = Port(r.LocalPort); remote = V6(r.Remote); rp = Port(r.RemotePort); pid = r.Pid; state = r.State;
                        }
                        else
                        {
                            var r = *(Udp6*)row;
                            local = V6(r.Local); lp = Port(r.Port); remote = "::"; rp = 0; pid = r.Pid; state = 0;
                        }
                        result.Add(new(pid, tcp ? "TCP" : "UDP", Endpoint(local, lp),
                            rp == 0 ? "-" : Endpoint(remote, rp)) { State = tcp ? State(state) : "Bound" });
                    }
                    break;
                }
                finally { Marshal.FreeHGlobal(memory); }
            }
        }
        return result.ToArray();
    }
}
