using System.Runtime.InteropServices;
using System.Text;
using NetPulse.Core;

namespace NetPulse.Helper;

// Layout from WinDivert 2.2 windivert.h, including the 64-byte union.
[StructLayout(LayoutKind.Explicit, Size = 80)]
internal unsafe struct DivertAddress
{
    [FieldOffset(8)] public uint Flags;
    [FieldOffset(16)] public ulong Endpoint;
    [FieldOffset(32)] public uint Pid;
    [FieldOffset(36)] public fixed uint Local[4];
    [FieldOffset(52)] public fixed uint Remote[4];
    [FieldOffset(68)] public ushort LocalPort;
    [FieldOffset(70)] public ushort RemotePort;
    [FieldOffset(72)] public byte Protocol;
    public readonly bool Outbound => (Flags & (1u << 17)) != 0;
    public readonly byte Event => (byte)(Flags >> 8);

    public FlowKey GetKey()
    {
        fixed (uint* local = Local, remote = Remote)
        {
            var a = new StringBuilder(64);
            var b = new StringBuilder(64);
            if (!WinDivert.WinDivertHelperFormatIPv6Address(local, a, 64) ||
                !WinDivert.WinDivertHelperFormatIPv6Address(remote, b, 64))
                throw new InvalidDataException("Некорректный адрес WinDivert.");
            return new(PacketParser.Address(System.Net.IPAddress.Parse(a.ToString()).GetAddressBytes()),
                LocalPort, PacketParser.Address(System.Net.IPAddress.Parse(b.ToString()).GetAddressBytes()),
                RemotePort, Protocol);
        }
    }
}

internal static unsafe class WinDivert
{
    private const string Library = "WinDivert.dll";
    [DllImport(Library, CharSet = CharSet.Ansi, SetLastError = true)]
    internal static extern nint WinDivertOpen(string filter, int layer, short priority, ulong flags);
    [DllImport(Library, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinDivertRecv(nint handle, byte* packet, uint size, uint* received, DivertAddress* address);
    [DllImport(Library, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinDivertSend(nint handle, byte* packet, uint size, uint* sent, DivertAddress* address);
    [DllImport(Library, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinDivertHelperCalcChecksums(byte* packet, uint size, DivertAddress* address, ulong flags);
    [DllImport(Library, CharSet = CharSet.Ansi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinDivertHelperFormatIPv6Address(uint* address, StringBuilder buffer, uint size);
    [DllImport(Library, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinDivertShutdown(nint handle, int how);
    [DllImport(Library, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinDivertClose(nint handle);

    internal static nint Open(string filter, int layer, short priority, ulong flags)
    {
        var handle = WinDivertOpen(filter, layer, priority, flags);
        if (handle == -1)
        {
            int code = Marshal.GetLastWin32Error();
            throw new System.ComponentModel.Win32Exception(code, $"WinDivertOpen (слой {layer}, код {code}): {DescribeError(code)}");
        }
        return handle;
    }

    internal static string DescribeError(int code) => code switch
    {
        2 => "Проверьте наличие WinDivert64.sys рядом с помощником.",
        5 => "Подтвердите запрос UAC для помощника.",
        87 => "Проверьте версию WinDivert и параметры фильтра.",
        577 or 1275 => "Драйвер отклонён Windows. Проверьте журнал безопасности и обратитесь к администратору. Не отключайте защиту Windows.",
        654 => "Закройте другие программы, использующие несовместимую версию WinDivert.",
        1753 => "Проверьте состояние службы Base Filtering Engine с администратором.",
        _ => new System.ComponentModel.Win32Exception(code).Message
    };
}
