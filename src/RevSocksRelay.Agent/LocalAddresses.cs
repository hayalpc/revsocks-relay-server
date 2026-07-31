using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace RevSocksRelay.Agent;

public readonly record struct LocalAddress(string Address, string InterfaceName)
{
    public override string ToString() => Address;
}

public static class LocalAddresses
{
    /// <summary>Cikis IP'si olarak secilebilecek yerel adresleri listeler.</summary>
    public static List<LocalAddress> List()
    {
        var result = new List<LocalAddress>();

        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            foreach (UnicastIPAddressInformation info in nic.GetIPProperties().UnicastAddresses)
            {
                IPAddress ip = info.Address;

                if (IPAddress.IsLoopback(ip)) continue;
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) continue;

                // APIPA adresleri kullanilabilir bir cikis noktasi degil.
                if (ip.AddressFamily == AddressFamily.InterNetwork &&
                    ip.GetAddressBytes() is [169, 254, _, _]) continue;

                result.Add(new LocalAddress(ip.ToString(), nic.Name));
            }
        }

        return result
            .OrderBy(a => a.Address.Contains(':'))   // once IPv4
            .ThenBy(a => a.Address, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
