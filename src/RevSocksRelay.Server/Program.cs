using System.Security.Cryptography.X509Certificates;
using RevSocksRelay.Server;

string configPath = args.Length > 0
    ? args[0]
    : Path.Combine(AppContext.BaseDirectory, "server.json");

ServerConfig config = ServerConfig.LoadOrCreate(configPath);
Log.Verbose = config.Verbose || Environment.GetEnvironmentVariable("REVSOCKS_RELAY_VERBOSE") == "1";

Log.Info("RevSocksRelay sunucusu baslatiliyor...");
Log.Info($"Config: {configPath}");

X509Certificate2? certificate = null;
if (config.UseTls)
{
    try
    {
        certificate = TlsProvider.LoadOrCreate(config);
    }
    catch (Exception ex)
    {
        Log.Error($"TLS sertifikasi hazirlanamadi: {ex.Message}");
        return 1;
    }
}

var registry = new AgentRegistry();
var relayListener = new RelayListener(config, registry, certificate);
var socksListener = new Socks5Listener(config, registry);

using var shutdown = new CancellationTokenSource();

Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    Log.Info("Kapatma istegi alindi (Ctrl+C).");
    shutdown.Cancel();
};

AppDomain.CurrentDomain.ProcessExit += (_, _) =>
{
    // systemd SIGTERM gonderdiginde buraya duser.
    if (!shutdown.IsCancellationRequested) shutdown.Cancel();
};

var status = Task.Run(async () =>
{
    while (!shutdown.IsCancellationRequested)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(5), shutdown.Token); }
        catch (OperationCanceledException) { break; }

        var agents = registry.Snapshot();
        Log.Info($"Durum: {agents.Count} agent kayitli â€” " +
                 string.Join(", ", agents.Select(a => $"{a.Username}(havuz={a.PooledWorkerCount})")));
    }
});

try
{
    await Task.WhenAll(
        relayListener.RunAsync(shutdown.Token),
        socksListener.RunAsync(shutdown.Token));
}
catch (OperationCanceledException) { }
catch (Exception ex)
{
    Log.Error($"Sunucu durdu: {ex}");
    return 1;
}
finally
{
    shutdown.Cancel();
    foreach (var agent in registry.Snapshot()) agent.Dispose();
    certificate?.Dispose();
    await status.ConfigureAwait(false);
}

Log.Info("Sunucu kapandi.");
return 0;
