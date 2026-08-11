using System.Text.Json;
using System.Text.Json.Serialization;

namespace RevSocksRelay.Agent;

public sealed class AgentProfile
{
    public bool Enabled { get; set; } = true;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>The local IP to bind to when connecting to the target (exit IP).</summary>
    public string ExitIp { get; set; } = "";
}

public sealed class AgentConfig
{
    public string ServerHost { get; set; } = "";
    public int ServerPort { get; set; } = 7000;

    /// <summary>
    /// The local IP to bind to when connecting to the main server. If left empty, the
    /// operating system's routing table decides.
    ///
    /// All tunnel traffic goes out through this interface; on a machine with multiple
    /// internet connections it can be selected explicitly to avoid falling back to a
    /// metered link. Independent of the exit IP in the profiles.
    /// </summary>
    public string? UplinkIp { get; set; }

    /// <summary>Must match the UseTls setting on the server.</summary>
    public bool UseTls { get; set; }

    public bool SkipCertificateValidation { get; set; } = true;

    /// <summary>If set, the server certificate's SHA256 thumbprint must match this.</summary>
    public string? PinnedThumbprint { get; set; }

    public List<AgentProfile> Profiles { get; set; } = new();

    /// <summary>
    /// In a single-file publish, AppContext.BaseDirectory points to the folder where the
    /// exe lives, not the temporary extraction folder; settings sit next to the exe.
    /// </summary>
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "agent.json");

    public static AgentConfig Load()
    {
        try
        {
            if (File.Exists(DefaultPath))
            {
                var loaded = JsonSerializer.Deserialize(
                    File.ReadAllText(DefaultPath), AgentConfigJsonContext.Default.AgentConfig);
                if (loaded is not null) return loaded;
            }
        }
        catch
        {
            // Don't let a corrupt config crash the app at startup.
        }

        return new AgentConfig();
    }

    public void Save() => File.WriteAllText(
        DefaultPath, JsonSerializer.Serialize(this, AgentConfigJsonContext.Default.AgentConfig));
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentConfig))]
internal sealed partial class AgentConfigJsonContext : JsonSerializerContext;
