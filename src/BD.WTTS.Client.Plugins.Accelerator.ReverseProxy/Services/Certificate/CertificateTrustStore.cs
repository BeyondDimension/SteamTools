namespace BD.WTTS.Services;

internal enum CertificateTrustStatus
{
    Trusted,
    Failed,
    Canceled,
}

internal static class CertificateValidation
{
    internal static bool IsTimeValid(X509Certificate2 certificate, DateTimeOffset? utcNow = null)
    {
        var now = (utcNow ?? DateTimeOffset.UtcNow).UtcDateTime;
        return certificate.NotBefore.ToUniversalTime() <= now && now < certificate.NotAfter.ToUniversalTime();
    }

    internal static bool IsRootCa(X509Certificate2 certificate) =>
        certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData) &&
        certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(static extension => extension.CertificateAuthority);

    internal static bool IsValidRootCa(X509Certificate2 certificate, DateTimeOffset? utcNow = null) =>
        IsRootCa(certificate) && IsTimeValid(certificate, utcNow);
}

internal interface ICertificateTrustStore
{
    bool IsTrusted(X509Certificate2 certificate);

    CertificateTrustStatus Install(X509Certificate2 certificate);

    CertificateTrustStatus Remove(X509Certificate2 certificate);
}

#if APP_REVERSE_PROXY

[SupportedOSPlatform("windows")]
internal sealed class WindowsCertificateTrustStore : ICertificateTrustStore
{
    public static WindowsCertificateTrustStore Instance { get; } = new();

    WindowsCertificateTrustStore() { }

    public bool IsTrusted(X509Certificate2 certificate) => WindowsCertificateTrust.IsTrusted(certificate);

    public CertificateTrustStatus Install(X509Certificate2 certificate) => WindowsCertificateTrust.Install(certificate);

    public CertificateTrustStatus Remove(X509Certificate2 certificate) => WindowsCertificateTrust.Remove(certificate);
}

internal sealed class PlatformIpcCertificateTrustStore(IPCPlatformService platformService) : ICertificateTrustStore
{
    public bool IsTrusted(X509Certificate2 certificate) =>
        CertificateValidation.IsValidRootCa(certificate) && platformService.IsCertificateInstalled(certificate.RawData);

    public CertificateTrustStatus Install(X509Certificate2 certificate) =>
        ToStatus(platformService.InstallRootCertificate(certificate.RawData));

    public CertificateTrustStatus Remove(X509Certificate2 certificate) =>
        ToStatus(platformService.RemoveCertificate(certificate.RawData));

    static CertificateTrustStatus ToStatus(bool? result) => result switch
    {
        true => CertificateTrustStatus.Trusted,
        null => CertificateTrustStatus.Canceled,
        false => CertificateTrustStatus.Failed,
    };
}

#endif
