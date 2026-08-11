using System.Text.Json.Serialization;

namespace RevSocksRelay.Protocol;

/// <summary>Agent -> Server. Opens the persistent control channel and registers.</summary>
public sealed class HelloControl
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>The local IP on the agent machine to bind to when connecting to the target.</summary>
    public string ExitIp { get; set; } = "";

    public string? AgentVersion { get; set; }
}

/// <summary>Agent -> Server. Opens a data channel to be parked in the pool.</summary>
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

/// <summary>Server -> Agent (worker channel). Connect to the target.</summary>
public sealed class TaskRequest
{
    /// <summary>Host name or IP. DNS resolution is done on the agent side.</summary>
    public string Host { get; set; } = "";
    public int Port { get; set; }
}

public sealed class TaskOk
{
    /// <summary>The local address the agent used to connect to the target (SOCKS5 BND.ADDR).</summary>
    public string BndAddr { get; set; } = "0.0.0.0";
    public int BndPort { get; set; }
}

public sealed class TaskFail
{
    /// <summary>The SOCKS5 reply code to return to the client.</summary>
    public byte SocksCode { get; set; } = Socks5.RepGeneralFailure;
    public string? Message { get; set; }
}

/// <summary>
/// Source-generated serializer. Because no reflection is used, the server can be
/// shrunk with PublishTrimmed.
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
