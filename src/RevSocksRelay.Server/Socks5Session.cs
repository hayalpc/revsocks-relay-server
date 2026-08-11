using System.Net;
using System.Net.Sockets;
using System.Text;
using RevSocksRelay.Protocol;

namespace RevSocksRelay.Server;

/// <summary>
/// A single SOCKS5 client connection: handshake, authentication, CONNECT, and then
/// bidirectional transfer over the relevant agent's worker channel.
/// </summary>
public sealed class Socks5Session
{
    private readonly long _id;
    private readonly Socket _socket;
    private readonly ServerConfig _config;
    private readonly AgentRegistry _registry;

    public Socks5Session(long id, Socket socket, ServerConfig config, AgentRegistry registry)
    {
        _id = id;
        _socket = socket;
        _config = config;
        _registry = registry;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        string remote = _socket.RemoteEndPoint?.ToString() ?? "?";
        SocketTuning.Apply(_socket);

        PooledWorker? worker = null;
        NetworkStream? stream = null;

        try
        {
            stream = new NetworkStream(_socket, ownsSocket: false);

            using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshakeCts.CancelAfter(TimeSpan.FromMilliseconds(_config.HandshakeTimeoutMs));
            CancellationToken hct = handshakeCts.Token;

            // --- 1. Greeting -------------------------------------------------
            byte[] head = new byte[2];
            await stream.ReadExactlyAsync(head.AsMemory(0, 2), hct).ConfigureAwait(false);

            if (head[0] != Socks5.Version)
            {
                Log.Debug($"#{_id} {remote} non-SOCKS5 request (ver={head[0]}).");
                return;
            }

            byte[] methods = new byte[head[1]];
            if (methods.Length > 0)
                await stream.ReadExactlyAsync(methods.AsMemory(0, methods.Length), hct).ConfigureAwait(false);

            // Authentication is mandatory because routing depends on the username.
            if (!methods.Contains(Socks5.AuthUserPass))
            {
                await stream.WriteAsync(new byte[] { Socks5.Version, Socks5.AuthNoAcceptable }, hct).ConfigureAwait(false);
                Log.Debug($"#{_id} {remote} does not support username/password auth.");
                return;
            }

            await stream.WriteAsync(new byte[] { Socks5.Version, Socks5.AuthUserPass }, hct).ConfigureAwait(false);

            // --- 2. Username / password (RFC 1929) ---------------------------
            await stream.ReadExactlyAsync(head.AsMemory(0, 2), hct).ConfigureAwait(false);
            if (head[0] != Socks5.AuthSubVersion) return;

            byte[] userBytes = new byte[head[1]];
            if (userBytes.Length > 0)
                await stream.ReadExactlyAsync(userBytes.AsMemory(0, userBytes.Length), hct).ConfigureAwait(false);

            byte[] plen = new byte[1];
            await stream.ReadExactlyAsync(plen.AsMemory(0, 1), hct).ConfigureAwait(false);

            byte[] passBytes = new byte[plen[0]];
            if (passBytes.Length > 0)
                await stream.ReadExactlyAsync(passBytes.AsMemory(0, passBytes.Length), hct).ConfigureAwait(false);

            string username = Encoding.UTF8.GetString(userBytes);
            string password = Encoding.UTF8.GetString(passBytes);

            AgentSession? agent = _registry.Authenticate(username, password);
            if (agent is null)
            {
                await stream.WriteAsync(new byte[] { Socks5.AuthSubVersion, Socks5.AuthStatusFail }, hct).ConfigureAwait(false);
                Log.Warn($"#{_id} {remote} authentication failed (user='{username}').");
                return;
            }

            await stream.WriteAsync(new byte[] { Socks5.AuthSubVersion, Socks5.AuthStatusOk }, hct).ConfigureAwait(false);

            // --- 3. CONNECT istegi -------------------------------------------
            byte[] request = new byte[4];
            await stream.ReadExactlyAsync(request.AsMemory(0, 4), hct).ConfigureAwait(false);

            if (request[0] != Socks5.Version) return;

            if (request[1] != Socks5.CmdConnect)
            {
                await WriteReplyAsync(stream, Socks5.RepCommandNotSupported, null, 0, hct).ConfigureAwait(false);
                Log.Debug($"#{_id} {remote} unsupported command: {request[1]}");
                return;
            }

            (string? host, int port) = await ReadTargetAsync(stream, request[3], hct).ConfigureAwait(false);
            if (host is null)
            {
                await WriteReplyAsync(stream, Socks5.RepAddressTypeNotSupported, null, 0, hct).ConfigureAwait(false);
                return;
            }

            // --- 4. Acquire a worker from the agent --------------------------
            worker = await agent.AcquireWorkerAsync(ct).ConfigureAwait(false);
            if (worker is null)
            {
                await WriteReplyAsync(stream, Socks5.RepGeneralFailure, null, 0, ct).ConfigureAwait(false);
                Log.Warn($"#{_id} [{username}] no available worker, {host}:{port} rejected.");
                return;
            }

            // --- 5. Request to connect to the target -------------------------
            Frame response;
            try
            {
                response = await worker.AssignAsync(
                    new TaskRequest { Host = host, Port = port },
                    TimeSpan.FromMilliseconds(_config.TaskTimeoutMs),
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteReplyAsync(stream, Socks5.RepGeneralFailure, null, 0, ct).ConfigureAwait(false);
                Log.Warn($"#{_id} [{username}] {host}:{port} - worker error: {ex.Message}");
                return;
            }

            if (response.Type == FrameType.TaskFail)
            {
                var fail = response.Json<TaskFail>();
                byte code = fail?.SocksCode ?? Socks5.RepGeneralFailure;
                await WriteReplyAsync(stream, code, null, 0, ct).ConfigureAwait(false);
                Log.Info($"#{_id} [{username}] {host}:{port} failed - {fail?.Message ?? "unknown"} (code 0x{code:X2})");
                return;
            }

            if (response.Type != FrameType.TaskOk)
            {
                await WriteReplyAsync(stream, Socks5.RepGeneralFailure, null, 0, ct).ConfigureAwait(false);
                Log.Warn($"#{_id} [{username}] worker returned an unexpected frame: {response.Type}");
                return;
            }

            var ok = response.Json<TaskOk>();
            IPAddress? bound = IPAddress.TryParse(ok?.BndAddr ?? "", out var parsed) ? parsed : null;
            await WriteReplyAsync(stream, Socks5.RepSucceeded, bound, ok?.BndPort ?? 0, ct).ConfigureAwait(false);

            Log.Info($"#{_id} [{username}] {remote} -> {host}:{port} (exit {agent.ExitIp})");

            // --- 6. Raw transfer ---------------------------------------------
            await Relay.RunAsync(
                stream, _socket,
                worker.Connection.Stream, worker.Connection.Socket,
                ct).ConfigureAwait(false);

            Log.Debug($"#{_id} [{username}] {host}:{port} transfer finished.");
        }
        catch (OperationCanceledException) { }
        catch (EndOfStreamException) { }
        catch (IOException ex) { Log.Debug($"#{_id} {remote} IO: {ex.Message}"); }
        catch (SocketException ex) { Log.Debug($"#{_id} {remote} socket: {ex.SocketErrorCode}"); }
        catch (Exception ex) { Log.Warn($"#{_id} {remote} error: {ex.Message}"); }
        finally
        {
            worker?.Dispose();
            stream?.Dispose();
            try { _socket.Dispose(); } catch { /* ignore */ }
        }
    }

    private static async Task<(string? Host, int Port)> ReadTargetAsync(
        NetworkStream stream, byte addressType, CancellationToken ct)
    {
        string host;

        switch (addressType)
        {
            case Socks5.AtypIPv4:
            {
                byte[] raw = new byte[4];
                await stream.ReadExactlyAsync(raw.AsMemory(0, 4), ct).ConfigureAwait(false);
                host = new IPAddress(raw).ToString();
                break;
            }

            case Socks5.AtypIPv6:
            {
                byte[] raw = new byte[16];
                await stream.ReadExactlyAsync(raw.AsMemory(0, 16), ct).ConfigureAwait(false);
                host = new IPAddress(raw).ToString();
                break;
            }

            case Socks5.AtypDomain:
            {
                byte[] lenBuf = new byte[1];
                await stream.ReadExactlyAsync(lenBuf.AsMemory(0, 1), ct).ConfigureAwait(false);

                byte[] raw = new byte[lenBuf[0]];
                if (raw.Length > 0)
                    await stream.ReadExactlyAsync(raw.AsMemory(0, raw.Length), ct).ConfigureAwait(false);

                // DNS resolution is intentionally done on the agent side: the result seen
                // by the exit point is used, and there's no DNS leak on the server.
                host = Encoding.ASCII.GetString(raw);
                break;
            }

            default:
                return (null, 0);
        }

        byte[] portBuf = new byte[2];
        await stream.ReadExactlyAsync(portBuf.AsMemory(0, 2), ct).ConfigureAwait(false);
        int port = (portBuf[0] << 8) | portBuf[1];

        return (host, port);
    }

    private static async Task WriteReplyAsync(
        NetworkStream stream, byte code, IPAddress? bound, int port, CancellationToken ct)
    {
        bound ??= IPAddress.Any;
        byte[] address = bound.GetAddressBytes();
        byte atyp = bound.AddressFamily == AddressFamily.InterNetworkV6 ? Socks5.AtypIPv6 : Socks5.AtypIPv4;

        byte[] reply = new byte[4 + address.Length + 2];
        reply[0] = Socks5.Version;
        reply[1] = code;
        reply[2] = 0x00;
        reply[3] = atyp;
        address.CopyTo(reply, 4);
        reply[4 + address.Length] = (byte)(port >> 8);
        reply[5 + address.Length] = (byte)(port & 0xFF);

        await stream.WriteAsync(reply, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}
