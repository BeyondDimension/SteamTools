using System.ComponentModel;

namespace BD.WTTS.Services;

internal static class WindowsCertificateTrustPolicy
{
    internal const int ErrorAccessDenied = 5;
    internal const int ErrorCanceled = 1223;
    internal const int HResultAccessDenied = unchecked((int)0x80070005);
    internal const int HResultCanceled = unchecked((int)0x800704C7);

    static readonly StoreLocation[] PrivilegedInstallLocations = [StoreLocation.LocalMachine, StoreLocation.CurrentUser];
    static readonly StoreLocation[] StandardInstallLocations = [StoreLocation.CurrentUser];

    internal static IReadOnlyList<StoreLocation> GetPreferredInstallLocations(bool isPrivilegedProcess) =>
        isPrivilegedProcess ? PrivilegedInstallLocations : StandardInstallLocations;

    internal static CertificateTrustStatus RemoveFromStores(
        Func<StoreLocation, CertificateTrustStatus> remove,
        Func<StoreLocation, bool> contains)
    {
        // CurrentUser\Root also exposes certificates inherited from LocalMachine\Root.
        if (remove(StoreLocation.LocalMachine) == CertificateTrustStatus.Canceled ||
            remove(StoreLocation.CurrentUser) == CertificateTrustStatus.Canceled)
            return CertificateTrustStatus.Canceled;

        return contains(StoreLocation.LocalMachine) || contains(StoreLocation.CurrentUser)
            ? CertificateTrustStatus.Failed
            : CertificateTrustStatus.Trusted;
    }

    internal static bool IsCancellation(Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            if (current is OperationCanceledException ||
                current.HResult == HResultCanceled ||
                (current is Win32Exception win32 && win32.NativeErrorCode == ErrorCanceled))
                return true;
        }
        return false;
    }

    internal static bool IsAccessDenied(Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            if (current is UnauthorizedAccessException ||
                current.HResult == HResultAccessDenied ||
                (current is Win32Exception win32 && win32.NativeErrorCode == ErrorAccessDenied))
                return true;
        }
        return false;
    }
}

[SupportedOSPlatform("windows")]
internal static class WindowsCertificateTrust
{
    const string TlsServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";

    public static bool IsTrusted(X509Certificate2 certificate)
    {
        if (!CertificateValidation.IsValidRootCa(certificate))
            return false;

        return IsTrustedInStore(certificate, StoreLocation.LocalMachine) ||
               IsTrustedInStore(certificate, StoreLocation.CurrentUser);
    }

    public static CertificateTrustStatus Install(X509Certificate2 certificate)
    {
        if (!CertificateValidation.IsValidRootCa(certificate))
            return CertificateTrustStatus.Failed;

        if (IsTrusted(certificate))
            return CertificateTrustStatus.Trusted;

        using var publicCertificate = X509CertificateLoader.LoadCertificate(certificate.RawDataMemory.Span);
        foreach (var location in WindowsCertificateTrustPolicy.GetPreferredInstallLocations(Environment.IsPrivilegedProcess))
        {
            try
            {
                if (!Contains(certificate, location))
                {
                    using var store = new X509Store(StoreName.Root, location);
                    store.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly);
                    store.Add(publicCertificate);
                }

                if (IsTrustedInStore(certificate, location))
                    return CertificateTrustStatus.Trusted;
            }
            catch (Exception ex) when (WindowsCertificateTrustPolicy.IsCancellation(ex))
            {
                return CertificateTrustStatus.Canceled;
            }
            catch (Exception ex) when (location == StoreLocation.LocalMachine && WindowsCertificateTrustPolicy.IsAccessDenied(ex))
            {
                // Fall back to the CurrentUser root store when LocalMachine access is denied (e.g. MSIX / standard user).
                continue;
            }
        }

        return IsTrusted(certificate) ? CertificateTrustStatus.Trusted : CertificateTrustStatus.Failed;
    }

    public static CertificateTrustStatus Remove(X509Certificate2 certificate) =>
        WindowsCertificateTrustPolicy.RemoveFromStores(
            location => RemoveFromStore(certificate, location),
            location => Contains(certificate, location, OpenFlags.IncludeArchived));

    static CertificateTrustStatus RemoveFromStore(X509Certificate2 certificate, StoreLocation location)
    {
        if (!Contains(certificate, location, OpenFlags.IncludeArchived))
            return CertificateTrustStatus.Trusted;

        try
        {
            using var store = new X509Store(StoreName.Root, location);
            store.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly | OpenFlags.IncludeArchived);
            var certificates = store.Certificates;
            try
            {
                var rawData = certificate.RawDataMemory;
                var matches = new List<X509Certificate2>();
                foreach (var candidate in certificates)
                {
                    if (candidate.RawDataMemory.Span.SequenceEqual(rawData.Span))
                        matches.Add(candidate);
                }

                foreach (var match in matches)
                    store.Remove(match);
            }
            finally
            {
                foreach (var candidate in certificates)
                    candidate.Dispose();
            }
        }
        catch (Exception ex) when (WindowsCertificateTrustPolicy.IsCancellation(ex))
        {
            return CertificateTrustStatus.Canceled;
        }
        catch (Exception ex) when (WindowsCertificateTrustPolicy.IsAccessDenied(ex))
        {
            return CertificateTrustStatus.Failed;
        }

        return CertificateTrustStatus.Trusted;
    }

    static bool IsTrustedInStore(X509Certificate2 certificate, StoreLocation location)
    {
        if (!Contains(certificate, location))
            return false;

        using var chain = new X509Chain(useMachineContext: location == StoreLocation.LocalMachine);
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(TlsServerAuthenticationOid));
        return chain.Build(certificate) && chain.ChainElements.Count == 1;
    }

    static bool Contains(X509Certificate2 certificate, StoreLocation location, OpenFlags flags = OpenFlags.ReadOnly)
    {
        try
        {
            using var store = new X509Store(StoreName.Root, location);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly | flags);
            var certificates = store.Certificates;
            try
            {
                var rawData = certificate.RawDataMemory;
                return certificates.Any(candidate => candidate.RawDataMemory.Span.SequenceEqual(rawData.Span));
            }
            finally
            {
                foreach (var candidate in certificates)
                    candidate.Dispose();
            }
        }
        catch (CryptographicException) when (flags == OpenFlags.ReadOnly)
        {
            return false;
        }
    }
}
