using System.Threading.Channels;
using RevSocksRelay.Protocol;

namespace RevSocksRelay.Server;

/// <summary>
/// An agent data channel waiting in the pool.
///
/// While parked, its sole owner is <see cref="MonitorLoopAsync"/>; that loop reads
/// to detect that the connection has died (EOF). When work is assigned, the first
/// incoming frame is written to the channel and the loop stops reading, so there's no
/// race with the raw relay.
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
                // The reply to a work assignment. Write it and stop reading.
                _inbound.Writer.TryWrite(frame);
            }
            else
            {
                // A parked worker shouldn't be sending data.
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
    /// Assigns work to the worker and returns the TaskOk/TaskFail reply. After returning,
    /// <see cref="FramedConnection.Stream"/> can be used for raw transfer.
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
            throw new IOException("The worker connection closed during work assignment.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _dead = true;
            throw new TimeoutException("The agent did not respond to the work assignment in time.");
        }

        // The monitor loop exits right after writing the frame; the stream now belongs to the caller.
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
