using System.Net.NetworkInformation;

namespace NetPulse.Core;

public static class NetworkAdapters
{
    public static AdapterInfo[] Read()
    {
        return NetworkInterface.GetAllNetworkInterfaces().Select(n =>
        {
            int index = 0;
            string? diagnostic = null;
            try
            {
                var props = n.GetIPProperties();
                if (n.Supports(NetworkInterfaceComponent.IPv4)) index = props.GetIPv4Properties()?.Index ?? 0;
                if (index == 0 && n.Supports(NetworkInterfaceComponent.IPv6)) index = props.GetIPv6Properties()?.Index ?? 0;
            }
            catch (NetworkInformationException ex) { diagnostic = Diagnostics.Describe("Чтение свойств адаптера", ex); }
            return new AdapterInfo(n.Name, n.Description, index, n.OperationalStatus == OperationalStatus.Up) { Diagnostic = diagnostic };
        }).ToArray();
    }

    public static string? FindGateway()
    {
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up) continue;
            try
            {
                var gateway = adapter.GetIPProperties().GatewayAddresses.FirstOrDefault();
                if (gateway is not null) return gateway.Address.ToString();
            }
            catch (NetworkInformationException) { }
        }
        return null;
    }
}
