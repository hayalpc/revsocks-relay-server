using System.Threading.Channels;
using RevSocksRelay.Protocol;

namespace RevSocksRelay.Server;

/// <summary>
/// Kayitli bir agent: kalici kontrol kanali + o agent'a ait worker havuzu.
/// </summary>
public sealed class AgentSession : IDisposable
{
    private readonly ServerConfig _config;
    private readonly CancellationTokenSource _shutdown = new();

    private readonly Channel<PooledWorker> _pool =
        Channel.CreateUnbounded<PooledWorker>(new UnboundedChannelOptions { SingleReader = false, SingleWriter = false });

    private int _pooled;
    private int _disposed;
    private long _sessionCounter;

    public string Username { get; }
    public string Password { get; }
    public string ExitIp { get; }
    public string RemoteEndPoint { get; }
    public DateTimeOffset ConnectedAt { get; } = DateTimeOffset.Now;
    public FramedConnection Control { get; }

    public int PooledWorkerCount => Volatile.Read(ref _pooled);
    public bool IsClosed => _disposed != 0;
    public CancellationToken ShutdownToken => _shutdown.Token;

    public AgentSession(
        FramedConnection control, HelloControl hello, string remoteEndPoint, ServerConfig config)
    {
        Control = control;
        Username = hello.Username;
        Password = hello.Password;
        ExitIp = hello.ExitIp;
        RemoteEndPoint = remoteEndPoint;
        _config = config;
    }

    public long NextSessionId() => Interlocked.Increment(ref _sessionCounter);

    /// <summary>
    /// Kontrol kanalini isletir: heartbeat gonderir, PING'lere yanit verir.
    /// Agent olduysa okuma zaman asimina duser ve metot doner.
    /// </summary>
    public async Task RunAsync()
    {
        var heartbeat = TimeSpan.FromSeconds(Math.Max(5, _config.HeartbeatSeconds));
        var readTimeout = heartbeat * 2.5;

        using var pinger = new Timer(_ =>
        {
            _ = SafePingAsync();
        }, null, heartbeat, heartbeat);

        while (!_shutdown.IsCancellationRequested)
        {
            Frame frame = await Control.ReceiveAsync(readTimeout, _shutdown.Token).ConfigureAwait(false);

            switch (frame.Type)
            {
                case FrameType.Ping:
                    await Control.SendAsync(FrameType.Pong, ct: _shutdown.Token).ConfigureAwait(false);
                    break;

                case FrameType.Pong:
                    break;

                default:
                    throw new InvalidDataException($"Kontrol kanalinda beklenmeyen frame: {frame.Type}");
            }
        }
    }

    private async Task SafePingAsync()
    {
        try { await Control.SendAsync(FrameType.Ping, ct: _shutdown.Token).ConfigureAwait(false); }
        catch { /* okuma dongusu zaten hatayi yakalar */ }
    }

    public void AddWorker(PooledWorker worker)
    {
        if (IsClosed)
        {
            worker.Dispose();
            return;
        }

        Interlocked.Increment(ref _pooled);
        if (!_pool.Writer.TryWrite(worker))
        {
            Interlocked.Decrement(ref _pooled);
            worker.Dispose();
        }
    }

    /// <summary>
    /// Havuzdan canli bir worker alir. Havuz bossa agent'tan yeni worker ister
    /// ve <see cref="ServerConfig.WorkerWaitMs"/> kadar bekler.
    /// </summary>
    public async Task<PooledWorker?> AcquireWorkerAsync(CancellationToken ct)
    {
        if (TryTakeAlive(out var ready)) return ready;

        try { await Control.SendAsync(FrameType.Spawn, new SpawnRequest { Count = 1 }, ct).ConfigureAwait(false); }
        catch (Exception ex)
        {
            Log.Debug($"[{Username}] SPAWN gonderilemedi: {ex.Message}");
            return null;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        cts.CancelAfter(TimeSpan.FromMilliseconds(_config.WorkerWaitMs));

        try
        {
            while (await _pool.Reader.WaitToReadAsync(cts.Token).ConfigureAwait(false))
            {
                if (TryTakeAlive(out var spawned)) return spawned;
            }
        }
        catch (OperationCanceledException) { }
        catch (ChannelClosedException) { }

        return null;
    }

    private bool TryTakeAlive(out PooledWorker worker)
    {
        while (_pool.Reader.TryRead(out var candidate))
        {
            Interlocked.Decrement(ref _pooled);
            if (!candidate.IsDead)
            {
                worker = candidate;
                return true;
            }

            Log.Debug($"[{Username}] Havuzdaki olu worker atildi ({candidate.RemoteEndPoint}).");
            candidate.Dispose();
        }

        worker = null!;
        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try { _shutdown.Cancel(); } catch { /* yoksay */ }
        _pool.Writer.TryComplete();

        while (_pool.Reader.TryRead(out var worker))
            worker.Dispose();

        Control.Dispose();
        _shutdown.Dispose();
    }
}
