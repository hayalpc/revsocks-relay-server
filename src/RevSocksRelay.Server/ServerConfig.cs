using System.Text.Json;
using System.Text.Json.Serialization;

namespace RevSocksRelay.Server;

public sealed class ServerConfig
{
    /// <summary>The port that agents (control + worker) connect to.</summary>
    public string RelayListenIp { get; set; } = "0.0.0.0";
    public int RelayListenPort { get; set; } = 7000;

    /// <summary>The port that SOCKS5 clients connect to.</summary>
    public string Socks5ListenIp { get; set; } = "0.0.0.0";
    public int Socks5ListenPort { get; set; } = 1080;

    /// <summary>Number of worker connections kept ready per agent.</summary>
    public int PoolSize { get; set; } = 4;

    public int HeartbeatSeconds { get; set; } = 20;

    /// <summary>How long to wait (ms) for a worker to arrive when the pool is empty.</summary>
    public int WorkerWaitMs { get; set; } = 15000;

    /// <summary>Time allowed (ms) for the agent to connect to the target.</summary>
    public int TaskTimeoutMs { get; set; } = 30000;

    /// <summary>Time allowed (ms) for the first frame to arrive.</summary>
    public int HandshakeTimeoutMs { get; set; } = 15000;

    /// <summary>
    /// Wrap agent connections in TLS. Off by default - plain TCP is used.
    /// If enabled and CertificatePath is left empty, a self-signed one is generated next to it.
    /// </summary>
    public bool UseTls { get; set; }

    public string? CertificatePath { get; set; }
    public string? CertificatePassword { get; set; }

    public bool Verbose { get; set; }

    public static ServerConfig LoadOrCreate(string path)
    {
        if (File.Exists(path))
        {
            string json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize(json, ServerConfigJsonContext.Default.ServerConfig);
            if (loaded is not null) return loaded;
            Log.Warn($"Could not read config, using defaults: {path}");
        }

        var config = new ServerConfig();
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(config, ServerConfigJsonContext.Default.ServerConfig));
            Log.Info($"Default config created: {path}");
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not write config ({ex.Message}); continuing with in-memory defaults.");
        }
        return config;
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ServerConfig))]
internal sealed partial class ServerConfigJsonContext : JsonSerializerContext;
