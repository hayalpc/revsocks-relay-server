using System.Text.Json.Serialization;

namespace RevSocksRelay.Protocol;

/// <summary>Agent -> Server. Kalici kontrol kanalini acar ve kaydi olusturur.</summary>
public sealed class HelloControl
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>Agent makinesinde hedefe baglanirken bind edilecek yerel IP.</summary>
    public string ExitIp { get; set; } = "";

    public string? AgentVersion { get; set; }
}

/// <summary>Agent -> Server. Havuza park edilecek bir veri kanali acar.</summary>
public sealed class HelloWorker
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
}

public sealed class Accepted
{
    public int PoolSize { get; set; }
    public int HeartbeatSeconds { get; set; }
}

public sealed class Rejected
{
    public string Reason { get; set; } = "";
}

public sealed class SpawnRequest
{
    public int Count { get; set; }
}

/// <summary>Server -> Agent (worker kanali). Hedefe baglan.</summary>
public sealed class TaskRequest
{
    /// <summary>Host adi ya da IP. DNS cozumlemesi agent tarafinda yapilir.</summary>
    public string Host { get; set; } = "";
    public int Port { get; set; }
}

public sealed class TaskOk
{
    /// <summary>Agent'in hedefe baglanirken kullandigi yerel adres (SOCKS5 BND.ADDR).</summary>
    public string BndAddr { get; set; } = "0.0.0.0";
    public int BndPort { get; set; }
}

public sealed class TaskFail
{
    /// <summary>Client'a dondurulecek SOCKS5 reply kodu.</summary>
    public byte SocksCode { get; set; } = Socks5.RepGeneralFailure;
    public string? Message { get; set; }
}

/// <summary>
/// Source-generated serializer. Reflection kullanilmadigi icin sunucu
/// PublishTrimmed ile kucultulebiliyor.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HelloControl))]
[JsonSerializable(typeof(HelloWorker))]
[JsonSerializable(typeof(Accepted))]
[JsonSerializable(typeof(Rejected))]
[JsonSerializable(typeof(SpawnRequest))]
[JsonSerializable(typeof(TaskRequest))]
[JsonSerializable(typeof(TaskOk))]
[JsonSerializable(typeof(TaskFail))]
public sealed partial class ProtocolJsonContext : JsonSerializerContext;
