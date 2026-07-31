using System.Text.Json;
using System.Text.Json.Serialization;

namespace RevSocksRelay.Agent;

public sealed class AgentProfile
{
    public bool Enabled { get; set; } = true;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>Hedefe baglanirken bind edilecek yerel IP (cikis IP'si).</summary>
    public string ExitIp { get; set; } = "";
}

public sealed class AgentConfig
{
    public string ServerHost { get; set; } = "";
    public int ServerPort { get; set; } = 7000;

    /// <summary>
    /// Main server'a baglanirken bind edilecek yerel IP. Bos birakilirsa isletim
    /// sisteminin yonlendirme tablosu karar verir.
    ///
    /// Tunelin tum trafigi bu arayuzden gecer; birden fazla internet baglantisi olan
    /// bir makinede kotali hatta dusmesini engellemek icin acikca secilebilir.
    /// Profillerdeki cikis IP'sinden bagimsizdir.
    /// </summary>
    public string? UplinkIp { get; set; }

    /// <summary>Sunucudaki UseTls ayari ile ayni olmali.</summary>
    public bool UseTls { get; set; }

    public bool SkipCertificateValidation { get; set; } = true;

    /// <summary>Doluysa sunucu sertifikasinin SHA256 parmak izi bununla eslesmek zorunda.</summary>
    public string? PinnedThumbprint { get; set; }

    public List<AgentProfile> Profiles { get; set; } = new();

    /// <summary>
    /// Tek dosya (single-file) yayinlamada AppContext.BaseDirectory exe'nin bulundugu
    /// klasoru verir, gecici cikarim klasorunu degil; ayarlar exe'nin yaninda durur.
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
            // Bozuk config uygulamayi acilista oldurmesin.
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
