using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RevSocksRelay.Server;

/// <summary>
/// TLS is optional (ServerConfig.UseTls). When off, it never kicks in.
/// When on, a real .pfx can be provided; if not, a self-signed one is generated.
/// </summary>
public static class TlsProvider
{
    public static X509Certificate2 LoadOrCreate(ServerConfig config)
    {
        string path = string.IsNullOrWhiteSpace(config.CertificatePath)
            ? Path.Combine(AppContext.BaseDirectory, "revsocks-relay.pfx")
            : config.CertificatePath;

        string password = config.CertificatePassword ?? "";

        if (File.Exists(path))
        {
            var loaded = X509CertificateLoader.LoadPkcs12FromFile(path, password);
            Log.Info($"TLS certificate loaded: {path} (SHA256 {loaded.GetCertHashString(HashAlgorithmName.SHA256)})");
            return loaded;
        }

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=revsocks-relay", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

        using var generated = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));

        byte[] pfx = generated.Export(X509ContentType.Pfx, password);
        try
        {
            File.WriteAllBytes(path, pfx);
            Log.Info($"Self-signed TLS certificate generated: {path}");
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not write certificate to disk ({ex.Message}); it will be used from memory.");
        }

        var cert = X509CertificateLoader.LoadPkcs12(pfx, password);
        Log.Info($"Certificate thumbprint (SHA256): {cert.GetCertHashString(HashAlgorithmName.SHA256)}");
        return cert;
    }
}
