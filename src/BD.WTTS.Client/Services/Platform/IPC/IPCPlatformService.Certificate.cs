using dotnetCampus.Ipc.CompilerServices.Attributes;

namespace BD.WTTS.Services;

partial interface IPCPlatformService
{
    /// <summary>Checks platform trust for a public DER certificate.</summary>
    [IpcMethod(Timeout = 30_000)]
    bool IsCertificateInstalled(byte[] certificateDer)
        => throw new PlatformNotSupportedException();

    /// <summary>Installs a public root certificate and verifies platform trust.</summary>
    [IpcMethod(Timeout = AssemblyInfo.CertificateTrustIpcTimeout)]
    bool? InstallRootCertificate(byte[] certificateDer)
        => throw new PlatformNotSupportedException();

    /// <summary>Removes the exact public DER certificate and confirms removal. Returns null when canceled by the user.</summary>
    [IpcMethod(Timeout = AssemblyInfo.CertificateTrustIpcTimeout)]
    bool? RemoveCertificate(byte[] certificateDer)
        => throw new PlatformNotSupportedException();
}
