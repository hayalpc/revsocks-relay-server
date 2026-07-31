using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RevSocksRelay.Protocol;

namespace RevSocksRelay.Agent;

/// <summary>Main server'a giden baglantiyi kurar (opsiyonel TLS ile).</summary>
public static class ServerLink
{
    public static async Task<FramedConnection> ConnectAsync(AgentConfig config, CancellationToken ct)
    {
        Socket socket = await OpenSocketAsync(config, ct).ConfigureAwait(false);
        try
        {
            SocketTuning.Apply(socket);

            Stream stream = new NetworkStream(socket, ownsSocket: false);

            if (config.UseTls)
            {
                var ssl = new SslStream(stream, leaveInnerStreamOpen: false,
                    (_, certificate, _, errors) => ValidateCertificate(config, certificate, errors));

                await ssl.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions { TargetHost = config.ServerHost }, ct).ConfigureAwait(false);

                stream = ssl;
            }

            return new FramedConnection(stream, socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Uplink IP secilmisse o yerel adrese bind ederek baglanir, aksi halde isletim
    /// sisteminin yonlendirme tablosuna birakir.
    /// </summary>
    private static async Task<Socket> OpenSocketAsync(AgentConfig config, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(config.UplinkIp))
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(config.ServerHost, config.ServerPort, ct).ConfigureAwait(false);
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        if (!IPAddress.TryParse(config.UplinkIp, out IPAddress? uplink))
            throw new InvalidOperationException($"Gecersiz baglanti arayuzu IP'si: {config.UplinkIp}");

        IPAddress[] targets = await AddressResolver
            .ResolveAsync(config.ServerHost, uplink.AddressFamily, ct)
            .ConfigureAwait(false);

        if (targets.Length == 0)
        {
            string family = uplink.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
            throw new InvalidOperationException(
                $"{config.ServerHost} icin {family} adresi bulunamadi (baglanti arayuzu {uplink}).");
        }

        Exception? lastError = null;

        foreach (IPAddress target in targets)
        {
            // Basarisiz bir connect denemesinden sonra ayni soket yeniden kullanilamaz;
            // her aday adres icin yeni soket aciliyor.
            var socket = new Socket(uplink.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                socket.Bind(new IPEndPoint(uplink, 0));
                await socket.ConnectAsync(target, config.ServerPort, ct).ConfigureAwait(false);
                return socket;
            }
            catch (Exception ex)
            {
                lastError = ex;
                socket.Dispose();
            }
        }

        throw lastError ?? new SocketException((int)SocketError.HostUnreachable);
    }

    private static bool ValidateCertificate(AgentConfig config, X509Certificate? certificate, SslPolicyErrors errors)
    {
        if (!string.IsNullOrWhiteSpace(config.PinnedThumbprint))
        {
            if (certificate is null) return false;
            using var cert = new X509Certificate2(certificate);
            string actual = cert.GetCertHashString(HashAlgorithmName.SHA256);
            return string.Equals(actual, config.PinnedThumbprint.Replace(":", "").Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        if (config.SkipCertificateValidation) return true;
        return errors == SslPolicyErrors.None;
    }
}
