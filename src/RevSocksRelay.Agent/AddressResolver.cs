using System.Net;
using System.Net.Sockets;

namespace RevSocksRelay.Agent;

internal static class AddressResolver
{
    /// <summary>
    /// Resolves the host name and filters the results by the given address family.
    /// A socket bound to a specific local IP cannot connect to a target in a different
    /// address family, so filtering is mandatory.
    /// </summary>
    public static async Task<IPAddress[]> ResolveAsync(string host, AddressFamily family, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out IPAddress? literal))
            return literal.AddressFamily == family ? new[] { literal } : Array.Empty<IPAddress>();

        IPAddress[] all = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        return all.Where(a => a.AddressFamily == family).ToArray();
    }
}
