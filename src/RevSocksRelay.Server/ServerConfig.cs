using System.Text.Json;
using System.Text.Json.Serialization;

namespace RevSocksRelay.Server;

public sealed class ServerConfig
{
    /// <summary>Agent'larin (control + worker) baglandigi port.</summary>
    public string RelayListenIp { get; set; } = "0.0.0.0";
    public int RelayListenPort { get; set; } = 7000;

    /// <summary>SOCKS5 client'larin baglandigi port.</summary>
    public string Socks5ListenIp { get; set; } = "0.0.0.0";
    public int Socks5ListenPort { get; set; } = 1080;

    /// <summary>Agent basina hazirda bekletilecek worker baglantisi sayisi.</summary>
    public int PoolSize { get; set; } = 4;

    public int HeartbeatSeconds { get; set; } = 20;

    /// <summary>Havuz bosken worker'in gelmesi icin beklenecek sure (ms).</summary>
    public int WorkerWaitMs { get; set; } = 15000;

    /// <summary>Agent'in hedefe baglanmasi icin taninan sure (ms).</summary>
    public int TaskTimeoutMs { get; set; } = 30000;

    /// <summary>Ilk frame'in gelmesi icin taninan sure (ms).</summary>
    public int HandshakeTimeoutMs { get; set; } = 15000;

    /// <summary>
    /// Agent baglantilarini TLS ile sar. Varsayilan kapali - duz TCP calisir.
    /// Acarsan CertificatePath bos birakilirsa yaninda self-signed uretilir.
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
            Log.Warn($"Config okunamadi, varsayilanlar kullaniliyor: {path}");
        }

        var config = new ServerConfig();
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(config, ServerConfigJsonContext.Default.ServerConfig));
            Log.Info($"Varsayilan config olusturuldu: {path}");
        }
        catch (Exception ex)
        {
            Log.Warn($"Config yazilamadi ({ex.Message}); bellekteki varsayilanlarla devam ediliyor.");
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
