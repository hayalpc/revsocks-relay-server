using System.Net.Sockets;

namespace RevSocksRelay.Protocol;

public static class SocketTuning
{
    /// <summary>
    /// Common settings for relay sockets. TCP keepalive prevents idle worker
    /// connections waiting in the pool from being dropped from NAT tables.
    /// </summary>
    public static void Apply(Socket socket)
    {
        try { socket.NoDelay = true; }
        catch { /* ignore */ }

        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 10);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 5);
        }
        catch
        {
            // TcpKeepAlive* isn't supported on some platforms; not critical.
        }
    }

    /// <summary>
    /// Checks whether an idle socket is still alive without consuming data.
    /// If it's readable but Available == 0, the other side has sent a FIN.
    /// </summary>
    public static bool IsAlive(Socket socket)
    {
        try { return !(socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0); }
        catch { return false; }
    }
}
