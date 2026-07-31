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
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(config.ServerHost, config.ServerPort, ct).ConfigureAwait(false);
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
