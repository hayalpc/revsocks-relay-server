using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RevSocksRelay.Protocol;

namespace RevSocksRelay.Agent;

/// <summary>Establishes the connection to the main server (optionally with TLS).</summary>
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
    /// If an uplink IP is selected, binds to that local address before connecting;
    /// otherwise leaves it to the operating system's routing table.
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
            throw new InvalidOperationException($"Invalid network interface IP: {config.UplinkIp}");

        IPAddress[] targets = await AddressResolver
            .ResolveAsync(config.ServerHost, uplink.AddressFamily, ct)
            .ConfigureAwait(false);

        if (targets.Length == 0)
        {
            string family = uplink.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
            throw new InvalidOperationException(
                $"No {family} address found for {config.ServerHost} (network interface {uplink}).");
        }

        Exception? lastError = null;

        foreach (IPAddress target in targets)
        {
            // After a failed connect attempt the same socket can't be reused;
            // a new socket is opened for each candidate address.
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
