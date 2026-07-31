using System.Threading.Channels;
using RevSocksRelay.Protocol;

namespace RevSocksRelay.Server;

/// <summary>
/// Havuzda bekleyen bir agent veri kanali.
///
/// Park halindeyken tek sahip <see cref="MonitorLoopAsync"/>'dir; bu dongu okuma
/// yaparak baglantinin oldugunu (EOF) anlar. Is atandiginda gelen ilk frame
/// kanala yazilir ve dongu okumayi birakir, boylece ham relay ile yaris olmaz.
/// </summary>
public sealed class PooledWorker : IDisposable
{
    private readonly Channel<Frame> _inbound =
        Channel.CreateUnbounded<Frame>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    private Task _monitor = Task.CompletedTask;
    private int _assigned;
    private volatile bool _dead;
    private int _disposed;

    public FramedConnection Connection { get; }
    public string RemoteEndPoint { get; }

    public PooledWorker(FramedConnection connection, string remoteEndPoint)
    {
        Connection = connection;
        RemoteEndPoint = remoteEndPoint;
    }

    public bool IsDead => _dead || _disposed != 0 || !Connection.IsAlive;

    public void StartMonitor() => _monitor = Task.Run(MonitorLoopAsync);

    private async Task MonitorLoopAsync()
    {
        try
        {
            Frame frame = await Connection.ReceiveAsync().ConfigureAwait(false);

            if (Volatile.Read(ref _assigned) == 1)
            {
                // Is atamasina verilen yanit. Yaz ve okumayi birak.
                _inbound.Writer.TryWrite(frame);
            }
            else
            {
                // Park halindeki bir worker veri gondermemeli.
                _dead = true;
            }
        }
        catch
        {
            _dead = true;
        }
        finally
        {
            _inbound.Writer.TryComplete();
        }
    }

    /// <summary>
    /// Worker'a is verir ve TaskOk/TaskFail yanitini dondurur. Donusten sonra
    /// <see cref="FramedConnection.Stream"/> ham aktarim icin kullanilabilir.
    /// </summary>
    public async Task<Frame> AssignAsync(TaskRequest request, TimeSpan timeout, CancellationToken ct)
    {
        Volatile.Write(ref _assigned, 1);
        await Connection.SendAsync(FrameType.Task, request, ct).ConfigureAwait(false);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        Frame frame;
        try
        {
            frame = await _inbound.Reader.ReadAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            _dead = true;
            throw new IOException("Worker baglantisi is atamasi sirasinda kapandi.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _dead = true;
            throw new TimeoutException("Agent is atamasina zamaninda yanit vermedi.");
        }

        // Monitor dongusu frame'i yazdiktan hemen sonra cikar; stream artik cagirana ait.
        await _monitor.ConfigureAwait(false);
        return frame;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _dead = true;
        Connection.Dispose();
    }
}
