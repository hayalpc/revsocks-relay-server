using System.Buffers;
using System.Net.Sockets;

namespace RevSocksRelay.Protocol;

public static class Relay
{
    private const int BufferSize = 32 * 1024;

    /// <summary>
    /// Iki akis arasinda cift yonlu aktarim. Bir yon EOF verdiginde karsi soketin
    /// gonderme tarafi kapatilir (half-close), boylece diger yon verisini bitirebilir.
    /// </summary>
    public static async Task RunAsync(
        Stream a, Socket socketA,
        Stream b, Socket socketB,
        CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var toB = PumpAsync(a, b, socketB, cts.Token);
        var toA = PumpAsync(b, a, socketA, cts.Token);

        await Task.WhenAll(toB, toA).ConfigureAwait(false);
    }

    private static async Task PumpAsync(Stream from, Stream to, Socket toSocket, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (true)
            {
                int read = await from.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false);
                if (read == 0) break;

                await to.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                await to.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            try { toSocket.Shutdown(SocketShutdown.Send); } catch { /* zaten kapali */ }
        }
    }
}
