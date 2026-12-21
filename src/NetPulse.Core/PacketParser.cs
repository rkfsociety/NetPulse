using System.Buffers.Binary;
using System.Net;

namespace NetPulse.Core;

public readonly record struct FlowKey(string LocalAddress, ushort LocalPort, string RemoteAddress,
    ushort RemotePort, byte Protocol);

public static class PacketParser
{
    public static string Address(ReadOnlySpan<byte> bytes)
    {
        var address = new IPAddress(bytes);
        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }

    public static bool TryParse(ReadOnlySpan<byte> packet, bool outbound, out FlowKey key)
    {
        key = default;
        if (packet.Length < 20) return false;
        int offset;
        byte protocol;
        string source, destination;
        if ((packet[0] >> 4) == 4)
        {
            offset = (packet[0] & 15) * 4;
            if (offset < 20 || offset > packet.Length || (packet[6] & 0x1f) != 0 || packet[7] != 0) return false;
            protocol = packet[9];
            source = Address(packet.Slice(12, 4));
            destination = Address(packet.Slice(16, 4));
        }
        else if ((packet[0] >> 4) == 6 && packet.Length >= 40)
        {
            source = Address(packet.Slice(8, 16));
            destination = Address(packet.Slice(24, 16));
            protocol = packet[6];
            offset = 40;
            for (int i = 0; i < 8 && protocol is 0 or 43 or 60 or 44; i++)
            {
                if (offset + 8 > packet.Length) return false;
                byte next = packet[offset];
                if (protocol == 44 && (packet[offset + 2] != 0 || (packet[offset + 3] & 0xf8) != 0)) return false;
                int length = protocol == 44 ? 8 : (packet[offset + 1] + 1) * 8;
                offset += length;
                protocol = next;
            }
        }
        else return false;
        if (protocol is not (6 or 17) || offset + 4 > packet.Length) return false;
        ushort src = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(offset, 2));
        ushort dst = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(offset + 2, 2));
        key = outbound ? new(source, src, destination, dst, protocol) : new(destination, dst, source, src, protocol);
        return true;
    }
}
