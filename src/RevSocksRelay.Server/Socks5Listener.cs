using System.Net;
using System.Net.Sockets;
using RevSocksRelay.Protocol;

namespace RevSocksRelay.Server;

/// <summary>SOCKS5 client'lari karsilar; her baglanti icin bir <see cref="Socks5Session"/> calistirir.</summary>
public sealed class Socks5Listener
{
    private readonly ServerConfig _config;
    private readonly AgentRegistry _registry;
    private long _counter;

    public Socks5Listener(ServerConfig config, AgentRegistry registry)
    {
        _config = config;
        _registry = registry;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Parse(_config.Socks5ListenIp), _config.Socks5ListenPort);
        listener.Start();
        Log.Info($"SOCKS5 dinleyicisi hazir: {_config.Socks5ListenIp}:{_config.Socks5ListenPort}");

        using var registration = ct.Register(listener.Stop);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                Socket socket = await listener.AcceptSocketAsync(ct).ConfigureAwait(false);
                long id = Interlocked.Increment(ref _counter);
                var session = new Socks5Session(id, socket, _config, _registry);
                _ = Task.Run(() => session.RunAsync(ct), CancellationToken.None);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) when (ct.IsCancellationRequested) { }
        finally
        {
            listener.Stop();
        }
    }
}
