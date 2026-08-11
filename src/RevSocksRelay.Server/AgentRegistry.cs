using System.Security.Cryptography;
using System.Text;

namespace RevSocksRelay.Server;

/// <summary>
/// username -> active agent mapping. The server has no predefined user list;
/// the credential is set by the agent at registration time. A SOCKS5 client
/// arriving with an unregistered username is rejected.
/// </summary>
public sealed class AgentRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, AgentSession> _sessions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Registers the session. If the same username is already registered: if the password
    /// matches, the old session is evicted and the new one takes over (reconnect after a
    /// dropped connection); if the password differs, registration is rejected.
    /// </summary>
    public bool TryRegister(AgentSession session, out string? reason)
    {
        if (string.IsNullOrWhiteSpace(session.Username))
        {
            reason = "Username cannot be empty.";
            return false;
        }

        if (string.IsNullOrEmpty(session.Password))
        {
            reason = "Password cannot be empty.";
            return false;
        }

        AgentSession? evicted = null;

        lock (_gate)
        {
            if (_sessions.TryGetValue(session.Username, out var existing))
            {
                if (!SecureEquals(existing.Password, session.Password))
                {
                    reason = "This username is registered with a different password.";
                    return false;
                }

                evicted = existing;
            }

            _sessions[session.Username] = session;
        }

        if (evicted is not null)
        {
            Log.Warn($"[{session.Username}] Previous session evicted ({evicted.RemoteEndPoint}), replaced by {session.RemoteEndPoint}.");
            evicted.Dispose();
        }

        reason = null;
        return true;
    }

    /// <summary>SOCKS5 client authentication.</summary>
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
