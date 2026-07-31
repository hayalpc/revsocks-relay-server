using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using RevSocksRelay.Protocol;

namespace RevSocksRelay.Server;

/// <summary>
/// Agent baglantilarini karsilar. Ilk frame baglantinin rolunu belirler:
/// HelloControl -> kalici kontrol kanali, HelloWorker -> havuza park edilecek veri kanali.
/// </summary>
public sealed class RelayListener
{
    private readonly ServerConfig _config;
    private readonly AgentRegistry _registry;
    private readonly X509Certificate2? _certificate;

    public RelayListener(ServerConfig config, AgentRegistry registry, X509Certificate2? certificate)
    {
        _config = config;
        _registry = registry;
        _certificate = certificate;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Parse(_config.RelayListenIp), _config.RelayListenPort);
        listener.Start();
        Log.Info($"Agent dinleyicisi hazir: {_config.RelayListenIp}:{_config.RelayListenPort} (TLS: {(_config.UseTls ? "acik" : "kapali")})");

        using var registration = ct.Register(listener.Stop);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                Socket socket = await listener.AcceptSocketAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => AcceptAsync(socket, ct), CancellationToken.None);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) when (ct.IsCancellationRequested) { }
        finally
        {
            listener.Stop();
        }
    }

    private async Task AcceptAsync(Socket socket, CancellationToken ct)
    {
        string remote = socket.RemoteEndPoint?.ToString() ?? "?";
        SocketTuning.Apply(socket);

        FramedConnection? connection = null;
        bool handedOff = false;
        try
        {
            Stream stream = new NetworkStream(socket, ownsSocket: false);

            if (_config.UseTls)
            {
                var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsServerAsync(
                    new SslServerAuthenticationOptions
                    {
                        ServerCertificate = _certificate,
                        ClientCertificateRequired = false,
                    }, ct).ConfigureAwait(false);
                stream = ssl;
            }

            connection = new FramedConnection(stream, socket);

            Frame hello = await connection
                .ReceiveAsync(TimeSpan.FromMilliseconds(_config.HandshakeTimeoutMs), ct)
                .ConfigureAwait(false);

            switch (hello.Type)
            {
                case FrameType.HelloControl:
                    handedOff = true; // sahiplik AgentSession'a geciyor
                    await HandleControlAsync(connection, hello.JsonRequired<HelloControl>(), remote).ConfigureAwait(false);
                    break;

                case FrameType.HelloWorker:
                    handedOff = true; // sahiplik havuza geciyor
                    HandleWorker(connection, hello.JsonRequired<HelloWorker>(), remote);
                    break;

                default:
                    Log.Warn($"{remote} gecersiz ilk frame gonderdi: {hello.Type}");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"{remote} agent handshake hatasi: {ex.Message}");
        }
        finally
        {
            if (!handedOff)
            {
                if (connection is not null) connection.Dispose();
                else { try { socket.Dispose(); } catch { /* yoksay */ } }
            }
        }
    }

    private async Task HandleControlAsync(FramedConnection connection, HelloControl hello, string remote)
    {
        var session = new AgentSession(connection, hello, remote, _config);

        if (!_registry.TryRegister(session, out string? reason))
        {
            Log.Warn($"{remote} kaydi reddedildi (user='{hello.Username}'): {reason}");
            try { await connection.SendAsync(FrameType.Rejected, new Rejected { Reason = reason! }).ConfigureAwait(false); }
            catch { /* yoksay */ }
            session.Dispose();
            return;
        }

        try
        {
            await connection.SendAsync(FrameType.Accepted, new Accepted
            {
                PoolSize = _config.PoolSize,
                HeartbeatSeconds = _config.HeartbeatSeconds,
            }).ConfigureAwait(false);

            Log.Info($"[{session.Username}] Agent kaydoldu â€” {remote}, cikis IP {session.ExitIp}");

            await session.RunAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Debug($"[{session.Username}] Kontrol kanali kapandi: {ex.Message}");
        }
        finally
        {
            _registry.Remove(session);
            session.Dispose();
            Log.Info($"[{session.Username}] Agent baglantisi sonlandi ({remote}).");
        }
    }

    private void HandleWorker(FramedConnection connection, HelloWorker hello, string remote)
    {
        AgentSession? session = _registry.Authenticate(hello.Username, hello.Password);
        if (session is null)
        {
            Log.Warn($"{remote} worker kimlik dogrulamasi basarisiz (user='{hello.Username}').");
            connection.Dispose();
            return;
        }

        var worker = new PooledWorker(connection, remote);
        worker.StartMonitor();
        session.AddWorker(worker);

        Log.Debug($"[{session.Username}] Worker havuza eklendi ({remote}), havuz={session.PooledWorkerCount}");
    }
}
