using System.Net.Sockets;

namespace RevSocksRelay.Protocol;

public static class SocketTuning
{
    /// <summary>
    /// Relay soketleri icin ortak ayarlar. TCP keepalive, havuzda bosta bekleyen
    /// worker baglantilarinin NAT tablolarindan dusmesini engeller.
    /// </summary>
    public static void Apply(Socket socket)
    {
        try { socket.NoDelay = true; }
        catch { /* yoksay */ }

        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 10);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 5);
        }
        catch
        {
            // Bazi platformlarda TcpKeepAlive* desteklenmiyor; kritik degil.
        }
    }

    /// <summary>
    /// Bosta bekleyen bir soketin hala canli olup olmadigini veri tuketmeden kontrol eder.
    /// Okunabilir ama Available == 0 ise karsi taraf FIN gondermis demektir.
    /// </summary>
    public static bool IsAlive(Socket socket)
    {
        try { return !(socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0); }
        catch { return false; }
    }
}
