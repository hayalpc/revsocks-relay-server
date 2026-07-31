using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace RevSocksRelay.Protocol;

public readonly struct Frame
{
    public FrameType Type { get; }
    public byte[] Payload { get; }

    public Frame(FrameType type, byte[] payload)
    {
        Type = type;
        Payload = payload;
    }

    public T? Json<T>() where T : class
    {
        if (Payload.Length == 0) return null;

        var info = ProtocolJsonContext.Default.GetTypeInfo(typeof(T)) as JsonTypeInfo<T>
            ?? throw new InvalidOperationException($"{typeof(T).Name} ProtocolJsonContext'te tanimli degil.");

        return JsonSerializer.Deserialize(Payload, info);
    }

    public T JsonRequired<T>() where T : class
        => Json<T>() ?? throw new InvalidDataException($"{Type} frame payload'i bos ya da gecersiz.");
}

/// <summary>
/// Uzunluk onekli frame katmani: [1 bayt tip][4 bayt BE uzunluk][UTF8 JSON].
/// TaskOk/TaskFail sonrasi framing biter ve <see cref="Stream"/> uzerinden ham
/// bayt aktarimina gecilir.
/// </summary>
public sealed class FramedConnection : IDisposable
{
    public const int MaxPayload = 64 * 1024;

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly byte[] _header = new byte[5];
    private int _disposed;

    public Stream Stream { get; }
    public Socket Socket { get; }

    public FramedConnection(Stream stream, Socket socket)
    {
        Stream = stream;
        Socket = socket;
    }

    public bool IsAlive => _disposed == 0 && SocketTuning.IsAlive(Socket);

    public async Task SendAsync(FrameType type, object? payload = null, CancellationToken ct = default)
    {
        byte[] body;
        if (payload is null)
        {
            body = Array.Empty<byte>();
        }
        else
        {
            JsonTypeInfo info = ProtocolJsonContext.Default.GetTypeInfo(payload.GetType())
                ?? throw new InvalidOperationException($"{payload.GetType().Name} ProtocolJsonContext'te tanimli degil.");

            body = JsonSerializer.SerializeToUtf8Bytes(payload, info);
        }

        if (body.Length > MaxPayload)
            throw new InvalidOperationException($"Frame payload'i cok buyuk: {body.Length}");

        byte[] buffer = new byte[5 + body.Length];
        buffer[0] = (byte)type;
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(1, 4), (uint)body.Length);
        body.CopyTo(buffer.AsSpan(5));

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Stream.WriteAsync(buffer, ct).ConfigureAwait(false);
            await Stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<Frame> ReceiveAsync(CancellationToken ct = default)
    {
        await Stream.ReadExactlyAsync(_header.AsMemory(0, 5), ct).ConfigureAwait(false);

        var type = (FrameType)_header[0];
        uint length = BinaryPrimitives.ReadUInt32BigEndian(_header.AsSpan(1, 4));

        if (length > MaxPayload)
            throw new InvalidDataException($"Frame uzunlugu sinir disi: {length}");

        if (length == 0)
            return new Frame(type, Array.Empty<byte>());

        byte[] payload = new byte[length];
        await Stream.ReadExactlyAsync(payload.AsMemory(0, (int)length), ct).ConfigureAwait(false);
        return new Frame(type, payload);
    }

    /// <summary>Belirtilen sure icinde frame gelmezse TimeoutException firlatir.</summary>
    public async Task<Frame> ReceiveAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            return await ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Frame {timeout.TotalSeconds:0.#} sn icinde gelmedi.");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try { Stream.Dispose(); } catch { /* yoksay */ }
        try { Socket.Dispose(); } catch { /* yoksay */ }
        _writeLock.Dispose();
    }
}
