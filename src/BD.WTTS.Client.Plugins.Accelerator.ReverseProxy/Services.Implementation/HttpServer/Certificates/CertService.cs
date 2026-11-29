// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.HttpServer/CertService.cs

// ReSharper disable once CheckNamespace
using BD.Common.Columns;

namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 证书服务
/// </summary>
sealed class CertService : IDisposable
{
    readonly object caLock = new();
    readonly IMemoryCache serverCertCache;
    readonly ILogger<CertService> logger;
    readonly IReverseProxyConfig reverseProxyConfig;
    private X509Certificate2? caCert;
    private bool disposed;

    ReverseProxyServiceImpl ReverseProxyService => reverseProxyConfig.Service;

    public CertService(
        IMemoryCache serverCertCache,
        ILogger<CertService> logger,
        IReverseProxyConfig reverseProxyConfig)
    {
        this.serverCertCache = serverCertCache;
        this.logger = logger;
        this.reverseProxyConfig = reverseProxyConfig;
    }

    /// <summary>
    /// 设置 SSL 验证
    /// </summary>
    /// <param name="value">是否验证</param>
    /// <returns></returns>
    public static bool GitConfigSslverify(bool value)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "git",
                Arguments = $"config --global http.sslverify {value.ToLowerString()}",
                UseShellExecute = true,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    X509Certificate2 GetSigningCaCertificate()
    {
        lock (caLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (caCert is null || !CertificateValidation.IsTimeValid(caCert))
            {
                caCert?.Dispose();
                caCert = ReverseProxyService.CertificateManager.LoadSigningCertificate()
                    ?? throw new InvalidOperationException("The accelerator root certificate has not been generated.");
            }
            return caCert;
        }
    }

    /// <summary>
    /// 获取颁发给指定域名的证书
    /// </summary>
    /// <param name="domain"></param> 
    /// <returns></returns>
    public X509Certificate2? GetOrCreateServerCert(string? domain)
    {
        var signingCa = GetSigningCaCertificate();
        var host = string.IsNullOrWhiteSpace(domain) ? "localhost" : domain;
        var key = $"{nameof(CertService)}:{signingCa.Thumbprint}:{host}";
        return serverCertCache.GetOrCreate(key, GetOrCreateCert);

        X509Certificate2 GetOrCreateCert(ICacheEntry entry)
        {
            var now = DateTimeOffset.UtcNow;
            var notBefore = now.AddDays(-1);
            var notAfter = now.AddDays(CertificateConstants.CertificateValidDays);

            var dnBuilder = new X500DistinguishedNameBuilder();
            dnBuilder.AddCommonName(host);
            var subjectName = dnBuilder.Build();

            using var serverCert = CertGenerator.CreateEndCertificate(
                signingCa, subjectName, GetDomains(), notBefore, notAfter);
            entry.SetAbsoluteExpiration(new DateTimeOffset(serverCert.NotAfter.ToUniversalTime(), TimeSpan.Zero));

            // Linux can keep the leaf key entirely in memory; Windows SChannel and Apple Security need PKCS#12 re-import.
            var flags = OperatingSystem.IsLinux()
                ? X509KeyStorageFlags.EphemeralKeySet
                : X509KeyStorageFlags.DefaultKeySet;
            return LoadPkcs12AndZero(serverCert, flags);
        }
    }

    static X509Certificate2 LoadPkcs12AndZero(X509Certificate2 certificate, X509KeyStorageFlags flags)
    {
        var pfx = certificate.Export(X509ContentType.Pfx);
        try
        {
            return X509CertificateLoader.LoadPkcs12(pfx, null, flags);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    /// <summary>
    /// 获取域名
    /// </summary>
    /// <returns></returns>
    static IEnumerable<string> GetDomains()
    {
        yield return Environment.MachineName;
        yield return IPAddress.Loopback.ToString();
        yield return IPAddress.IPv6Loopback.ToString();
    }

    public void Dispose()
    {
        lock (caLock)
        {
            if (disposed)
                return;
            disposed = true;
            caCert?.Dispose();
            caCert = null;
        }
    }
}
