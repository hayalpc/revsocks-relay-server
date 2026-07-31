using System.Net;
using System.Net.Sockets;

namespace RevSocksRelay.Agent;

internal static class AddressResolver
{
    /// <summary>
    /// Host adini cozer ve sonuclari verilen adres ailesine gore filtreler.
    /// Belirli bir yerel IP'ye bind edilmis soket, farkli bir adres ailesindeki
    /// hedefe baglanamaz; bu yuzden filtreleme sart.
    /// </summary>
    public static async Task<IPAddress[]> ResolveAsync(string host, AddressFamily family, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out IPAddress? literal))
            return literal.AddressFamily == family ? new[] { literal } : Array.Empty<IPAddress>();

        IPAddress[] all = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        return all.Where(a => a.AddressFamily == family).ToArray();
    }
}
