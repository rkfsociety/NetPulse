using System.Net;
using System.Runtime.InteropServices;
using NetPulse.Core;

namespace NetPulse.Helper;

internal static class ConnectionTable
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

    internal static unsafe IEnumerable<(FlowKey Key, uint Pid)> Read()
    {
        var result = new List<(FlowKey, uint)>();
        foreach (int family in new[] { 2, 23 })
        foreach (bool tcp in new[] { true, false })
        {
            int size = 0;
            uint Query(nint ptr, ref int len) => tcp
                ? GetExtendedTcpTable(ptr, ref len, false, family, 5, 0)
                : GetExtendedUdpTable(ptr, ref len, false, family, 1, 0);
            Query(0, ref size);
            if (size <= 0) continue;
            nint memory = Marshal.AllocHGlobal(size);
            try
            {
                if (Query(memory, ref size) != 0) continue;
                int count = Marshal.ReadInt32(memory);
                byte* row = (byte*)memory + 4;
                for (int i = 0; i < count; i++)
                {
                    if (family == 2 && tcp)
                    {
                        var r = *(Tcp4*)row; row += sizeof(Tcp4);
                        if (r.State != 2) result.Add((new(V4(r.Local), Port(r.LocalPort), V4(r.Remote), Port(r.RemotePort), 6), r.Pid));
                    }
                    else if (family == 2)
                    {
                        var r = *(Udp4*)row; row += sizeof(Udp4);
                        result.Add((new(V4(r.Local), Port(r.LocalPort), "0.0.0.0", 0, 17), r.Pid));
                    }
                    else if (tcp)
                    {
                        var r = *(Tcp6*)row; row += sizeof(Tcp6);
                        if (r.State != 2) result.Add((new(V6(r.Local), Port(r.LocalPort), V6(r.Remote), Port(r.RemotePort), 6), r.Pid));
                    }
                    else
                    {
                        var r = *(Udp6*)row; row += sizeof(Udp6);
                        result.Add((new(V6(r.Local), Port(r.Port), "::", 0, 17), r.Pid));
                    }
                }
            }
            finally { Marshal.FreeHGlobal(memory); }
        }
        return result;
    }
}
