using System.Net;
using System.Net.Sockets;
using System.Reflection;
using RevSocksRelay.Protocol;

namespace RevSocksRelay.Agent;

public enum RunnerState
{
    Stopped,
    Connecting,
    Registered,
    Reconnecting,
    Rejected,
    Error,
}

/// <summary>
/// Runs a single profile (username + password + exit IP): a persistent control
/// connection, reconnection on drop, and feeding of the worker pool.
/// </summary>
public sealed class ProfileRunner
{
    private static readonly string Version =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0";

    private readonly AgentConfig _config;
    private readonly SemaphoreSlim _poolSignal = new(0, int.MaxValue);

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private int _idleWorkers;
    private int _poolTarget = 4;
    private long _sessionCount;

    public AgentProfile Profile { get; }
    public RunnerState State { get; private set; } = RunnerState.Stopped;
    public string StateDetail { get; private set; } = "";
    public int IdleWorkers => Volatile.Read(ref _idleWorkers);
    public long HandledSessions => Interlocked.Read(ref _sessionCount);

    public event Action<ProfileRunner>? StateChanged;
    public event Action<ProfileRunner, string>? Message;

    public ProfileRunner(AgentProfile profile, AgentConfig config)
    {
        Profile = profile;
        _config = config;
    }

    public void Start()
    {
        if (_loop is not null && !_loop.IsCompleted) return;

        _cts = new CancellationTokenSource();
        _idleWorkers = 0;
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts = _cts;
        Task? loop = _loop;

        if (cts is null) return;

        try { cts.Cancel(); } catch { /* ignore */ }

        if (loop is not null)
        {
            try { await loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch { /* forcing shutdown */ }
        }

        cts.Dispose();
        _cts = null;
        _loop = null;
        SetState(RunnerState.Stopped, "Stopped");
    }

    private async Task RunAsync(CancellationToken ct)
    {
        int attempt = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                SetState(RunnerState.Connecting, $"connecting to {_config.ServerHost}:{_config.ServerPort}...");
                await ConnectAndServeAsync(ct).ConfigureAwait(false);
                attempt = 0;
                if (!ct.IsCancellationRequested)
                    Emit("Control connection closed.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (RegistrationRejectedException ex)
            {
                SetState(RunnerState.Rejected, ex.Message);
                Emit($"Registration rejected: {ex.Message}");
                attempt = 5; // long wait; the problem won't fix itself
            }
            catch (Exception ex)
            {
                SetState(RunnerState.Error, ex.Message);
                Emit($"Error: {ex.Message}");
            }

            if (ct.IsCancellationRequested) break;

            attempt++;
            var delay = TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, Math.Min(attempt, 5))));
            SetState(RunnerState.Reconnecting, $"retrying in {delay.TotalSeconds:0} s");

            try { await Task.Delay(delay, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }

        SetState(RunnerState.Stopped, "Stopped");
    }

    private async Task ConnectAndServeAsync(CancellationToken ct)
    {
        using FramedConnection control = await ServerLink.ConnectAsync(_config, ct).ConfigureAwait(false);

        await control.SendAsync(FrameType.HelloControl, new HelloControl
        {
            Username = Profile.Username,
            Password = Profile.Password,
            ExitIp = Profile.ExitIp,
            AgentVersion = Version,
        }, ct).ConfigureAwait(false);

        Frame reply = await control.ReceiveAsync(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);

        if (reply.Type == FrameType.Rejected)
            throw new RegistrationRejectedException(reply.Json<Rejected>()?.Reason ?? "unknown reason");

        if (reply.Type != FrameType.Accepted)
            throw new InvalidDataException($"Unexpected frame during registration: {reply.Type}");

        var accepted = reply.JsonRequired<Accepted>();
        _poolTarget = Math.Max(1, accepted.PoolSize);
        int heartbeat = Math.Max(5, accepted.HeartbeatSeconds);

        SetState(RunnerState.Registered, $"Registered - exit {Profile.ExitIp}");
        Emit($"Registered. Pool target: {_poolTarget}, heartbeat: {heartbeat} s");

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task filler = Task.Run(() => PoolFillerAsync(sessionCts.Token));

        try
        {
            var readTimeout = TimeSpan.FromSeconds(heartbeat * 2.5);

            while (!sessionCts.IsCancellationRequested)
            {
                Frame frame = await control.ReceiveAsync(readTimeout, sessionCts.Token).ConfigureAwait(false);

                switch (frame.Type)
                {
                    case FrameType.Ping:
                        await control.SendAsync(FrameType.Pong, ct: sessionCts.Token).ConfigureAwait(false);
                        break;

                    case FrameType.Pong:
                        break;

                    case FrameType.Spawn:
                    {
                        int count = Math.Clamp(frame.Json<SpawnRequest>()?.Count ?? 1, 1, 16);
                        for (int i = 0; i < count; i++) SpawnWorker(sessionCts.Token);
                        break;
                    }

                    default:
                        throw new InvalidDataException($"Unexpected frame on control channel: {frame.Type}");
                }
            }
        }
        finally
        {
            sessionCts.Cancel();
            try { await filler.ConfigureAwait(false); } catch { /* ignore */ }
            Volatile.Write(ref _idleWorkers, 0);
        }
    }

    /// <summary>Keeps the pool at the <see cref="_poolTarget"/> level.</summary>
    private async Task PoolFillerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            int deficit = _poolTarget - Volatile.Read(ref _idleWorkers);
            for (int i = 0; i < deficit; i++) SpawnWorker(ct);

            try { await _poolSignal.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void SpawnWorker(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;

        Interlocked.Increment(ref _idleWorkers);
        _ = Task.Run(() => RunWorkerAsync(ct), CancellationToken.None);
    }

    private async Task RunWorkerAsync(CancellationToken ct)
    {
        FramedConnection? connection = null;
        bool countedIdle = true;

        try
        {
            connection = await ServerLink.ConnectAsync(_config, ct).ConfigureAwait(false);

            await connection.SendAsync(FrameType.HelloWorker, new HelloWorker
            {
                Username = Profile.Username,
                Password = Profile.Password,
            }, ct).ConfigureAwait(false);

            // Wait indefinitely until work arrives. The server keeps this channel in the pool.
            Frame frame = await connection.ReceiveAsync(ct).ConfigureAwait(false);

            // Left the pool; open a new one to replace it.
            Interlocked.Decrement(ref _idleWorkers);
            countedIdle = false;
            ReleasePoolSignal();

            if (frame.Type != FrameType.Task)
                throw new InvalidDataException($"Unexpected frame on worker channel: {frame.Type}");

            Interlocked.Increment(ref _sessionCount);
            await HandleTaskAsync(connection, frame.JsonRequired<TaskRequest>(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Emit($"Worker: {ex.Message}");

            // If the server is unreachable, avoid a tight retry loop.
            if (countedIdle)
            {
                try { await Task.Delay(1000, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
        }
        finally
        {
            if (countedIdle)
            {
                Interlocked.Decrement(ref _idleWorkers);
                ReleasePoolSignal();
            }

            connection?.Dispose();
            StateChanged?.Invoke(this);
        }
    }

    private void ReleasePoolSignal()
    {
        try { _poolSignal.Release(); } catch (SemaphoreFullException) { /* ignore */ }
    }

    private async Task HandleTaskAsync(FramedConnection connection, TaskRequest request, CancellationToken ct)
    {
        if (!IPAddress.TryParse(Profile.ExitIp, out IPAddress? exitIp))
        {
            await FailAsync(connection, Socks5.RepGeneralFailure, $"Invalid exit IP: {Profile.ExitIp}", ct).ConfigureAwait(false);
            return;
        }

        IPAddress[] targets;
        try
        {
            targets = await AddressResolver
                .ResolveAsync(request.Host, exitIp.AddressFamily, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await FailAsync(connection, Socks5.RepHostUnreachable, $"DNS: {ex.Message}", ct).ConfigureAwait(false);
            return;
        }

        if (targets.Length == 0)
        {
            string family = exitIp.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
            await FailAsync(connection, Socks5.RepHostUnreachable,
                $"No {family} address found for {request.Host}", ct).ConfigureAwait(false);
            return;
        }

        Socket? target = null;
        Exception? lastError = null;

        foreach (IPAddress address in targets)
        {
            var candidate = new Socket(exitIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                SocketTuning.Apply(candidate);
                candidate.Bind(new IPEndPoint(exitIp, 0));

                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(TimeSpan.FromSeconds(15));
                await candidate.ConnectAsync(address, request.Port, connectCts.Token).ConfigureAwait(false);

                target = candidate;
                lastError = null;
                break;
            }
            catch (Exception ex)
            {
                lastError = ex;
                candidate.Dispose();
            }
        }

        if (target is null)
        {
            await FailAsync(connection, MapSocksCode(lastError),
                $"{request.Host}:{request.Port} - {lastError?.Message ?? "could not connect"}", ct).ConfigureAwait(false);
            return;
        }

        try
        {
            var local = (IPEndPoint)target.LocalEndPoint!;

            await connection.SendAsync(FrameType.TaskOk, new TaskOk
            {
                BndAddr = local.Address.ToString(),
                BndPort = local.Port,
            }, ct).ConfigureAwait(false);

            Emit($"{request.Host}:{request.Port} -> connected ({local.Address})");

            using var targetStream = new NetworkStream(target, ownsSocket: false);
            await Relay.RunAsync(
                connection.Stream, connection.Socket,
                targetStream, target,
                ct).ConfigureAwait(false);
        }
        finally
        {
            target.Dispose();
        }
    }

    private static async Task FailAsync(FramedConnection connection, byte code, string message, CancellationToken ct)
    {
        try
        {
            await connection.SendAsync(FrameType.TaskFail, new TaskFail
            {
                SocksCode = code,
                Message = message,
            }, ct).ConfigureAwait(false);
        }
        catch { /* the connection may already be down */ }
    }

    private static byte MapSocksCode(Exception? error) => error switch
    {
        SocketException socket => socket.SocketErrorCode switch
        {
            SocketError.ConnectionRefused => Socks5.RepConnectionRefused,
            SocketError.NetworkUnreachable => Socks5.RepNetworkUnreachable,
            SocketError.HostUnreachable => Socks5.RepHostUnreachable,
            SocketError.HostNotFound or SocketError.NoData => Socks5.RepHostUnreachable,
            SocketError.TimedOut => Socks5.RepTtlExpired,
            _ => Socks5.RepGeneralFailure,
        },
        OperationCanceledException => Socks5.RepTtlExpired,
        _ => Socks5.RepGeneralFailure,
    };

    private void SetState(RunnerState state, string detail)
    {
        State = state;
        StateDetail = detail;
        StateChanged?.Invoke(this);
    }

    private void Emit(string message) => Message?.Invoke(this, message);
}

public sealed class RegistrationRejectedException : Exception
{
    public RegistrationRejectedException(string message) : base(message) { }
}
