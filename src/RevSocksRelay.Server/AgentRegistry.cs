using System.Security.Cryptography;
using System.Text;

namespace RevSocksRelay.Server;

/// <summary>
/// username -> aktif agent eslesmesi. Sunucuda onceden tanimli kullanici listesi
/// yoktur; kimlik bilgisini agent kayit sirasinda belirler. Kayitli olmayan bir
/// username ile gelen SOCKS5 client reddedilir.
/// </summary>
public sealed class AgentRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, AgentSession> _sessions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Kaydi olusturur. Ayni username zaten kayitliysa: parola ayni ise eski oturum
    /// dusurulup yenisi gecerli olur (kopan baglantidan sonra reconnect senaryosu),
    /// parola farkli ise kayit reddedilir.
    /// </summary>
    public bool TryRegister(AgentSession session, out string? reason)
    {
        if (string.IsNullOrWhiteSpace(session.Username))
        {
            reason = "Kullanici adi bos olamaz.";
            return false;
        }

        if (string.IsNullOrEmpty(session.Password))
        {
            reason = "Parola bos olamaz.";
            return false;
        }

        AgentSession? evicted = null;

        lock (_gate)
        {
            if (_sessions.TryGetValue(session.Username, out var existing))
            {
                if (!SecureEquals(existing.Password, session.Password))
                {
                    reason = "Bu kullanici adi baska bir parola ile kayitli.";
                    return false;
                }

                evicted = existing;
            }

            _sessions[session.Username] = session;
        }

        if (evicted is not null)
        {
            Log.Warn($"[{session.Username}] Onceki oturum dusuruldu ({evicted.RemoteEndPoint}), yerini {session.RemoteEndPoint} aldi.");
            evicted.Dispose();
        }

        reason = null;
        return true;
    }

    /// <summary>SOCKS5 client kimlik dogrulamasi.</summary>
    public AgentSession? Authenticate(string username, string password)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(username, out var session)) return null;
            if (session.IsClosed) return null;
            return SecureEquals(session.Password, password) ? session : null;
        }
    }

    public void Remove(AgentSession session)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(session.Username, out var current) && ReferenceEquals(current, session))
                _sessions.Remove(session.Username);
        }
    }

    public IReadOnlyList<AgentSession> Snapshot()
    {
        lock (_gate) return _sessions.Values.ToList();
    }

    private static bool SecureEquals(string a, string b)
    {
        byte[] ha = SHA256.HashData(Encoding.UTF8.GetBytes(a));
        byte[] hb = SHA256.HashData(Encoding.UTF8.GetBytes(b));
        return CryptographicOperations.FixedTimeEquals(ha, hb);
    }
}
