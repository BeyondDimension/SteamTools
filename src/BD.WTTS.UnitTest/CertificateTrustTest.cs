using System.ComponentModel;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BD.WTTS.Services;
using BD.WTTS.Services.Implementation;

namespace BD.WTTS.UnitTest;

public sealed class CertificateTrustTest
{
    [Test]
    public void WindowsRemovesAnInheritedMachineRootOnTheFirstAttempt()
    {
        var machineHasCertificate = true;
        var result = WindowsCertificateTrustPolicy.RemoveFromStores(
            remove: location =>
            {
                if (location == StoreLocation.CurrentUser && machineHasCertificate)
                    return CertificateTrustStatus.Failed;

                if (location == StoreLocation.LocalMachine)
                    machineHasCertificate = false;

                return CertificateTrustStatus.Trusted;
            },
            contains: _ => machineHasCertificate);

        Assert.That(result, Is.EqualTo(CertificateTrustStatus.Trusted));
    }

    [TestCase(StoreLocation.LocalMachine)]
    [TestCase(StoreLocation.CurrentUser)]
    public void WindowsRemovalFailsWhenTheCertificateRemainsInEitherStore(StoreLocation remainingStore)
    {
        var result = WindowsCertificateTrustPolicy.RemoveFromStores(
            remove: _ => CertificateTrustStatus.Trusted,
            contains: location => location == remainingStore);

        Assert.That(result, Is.EqualTo(CertificateTrustStatus.Failed));
    }

    [Test]
    public void CertGeneratorProducesPositiveSerialAndExtractsCommonNameSafely()
    {
        var now = DateTimeOffset.UtcNow;
        using var ca = CertGenerator.CreateCACertificate(
            new X500DistinguishedName($"C=CN, O=Test, CN={CertificateConstants.RootCertificateName}"),
            now.AddDays(-1),
            now.AddDays(30),
            pathLengthConstraint: 0);

        var basicConstraints = ca.Extensions.OfType<X509BasicConstraintsExtension>().Single();
        Assert.Multiple(() =>
        {
            Assert.That(basicConstraints.CertificateAuthority, Is.True);
            Assert.That(basicConstraints.HasPathLengthConstraint, Is.True);
            Assert.That(basicConstraints.PathLengthConstraint, Is.EqualTo(0));
            Assert.That(CertificateValidation.IsValidRootCa(ca, now), Is.True);
            Assert.That(CertificateValidation.IsValidRootCa(ca, now.AddDays(-2)), Is.False);
            Assert.That(CertificateValidation.IsValidRootCa(ca, now.AddDays(31)), Is.False);
        });

        for (var i = 0; i < 32; i++)
        {
            var serial = CertGenerator.GeneratePositiveSerialNumber();
            Assert.That(serial.Length, Is.EqualTo(16));
            Assert.That((serial[0] & 0x80) == 0, Is.True, "RFC 5280 requires positive big-endian serial numbers.");
            Assert.That(serial[0] != 0, Is.True, "Serial number must not be zero-padded in MSB.");
        }

        var subjectBuilder = new X500DistinguishedNameBuilder();
        subjectBuilder.AddCountryOrRegion("CN");
        subjectBuilder.AddCommonName("store.steampowered.com");
        var subject = subjectBuilder.Build();
        Assert.That(CertGenerator.TryGetCommonName(subject), Is.EqualTo("store.steampowered.com"));

        using var leaf = CertGenerator.CreateEndCertificate(
            ca,
            subject,
            ["127.0.0.1"],
            now.AddDays(-10),
            now.AddDays(90));

        Assert.Multiple(() =>
        {
            Assert.That(CertificateValidation.IsRootCa(leaf), Is.False);
            Assert.That(leaf.NotBefore.ToUniversalTime(), Is.GreaterThanOrEqualTo(ca.NotBefore.ToUniversalTime().AddSeconds(-1)));
            Assert.That(leaf.NotAfter.ToUniversalTime(), Is.LessThanOrEqualTo(ca.NotAfter.ToUniversalTime().AddSeconds(1)));
            var san = leaf.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
            Assert.That(san.EnumerateDnsNames(), Does.Contain("store.steampowered.com"));
        });
    }

    [Test]
    public void WindowsTrustPolicyHandlesPrivilegedStandardAndErrorClassification()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WindowsCertificateTrustPolicy.GetPreferredInstallLocations(isPrivilegedProcess: true),
                Is.EqualTo(new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser }));
            Assert.That(WindowsCertificateTrustPolicy.GetPreferredInstallLocations(isPrivilegedProcess: false),
                Is.EqualTo(new[] { StoreLocation.CurrentUser }));

            Assert.That(WindowsCertificateTrustPolicy.IsCancellation(
                new CryptographicException(WindowsCertificateTrustPolicy.HResultCanceled)), Is.True);
            Assert.That(WindowsCertificateTrustPolicy.IsCancellation(
                new Win32Exception(WindowsCertificateTrustPolicy.ErrorCanceled)), Is.True);
            Assert.That(WindowsCertificateTrustPolicy.IsCancellation(
                new Exception("outer", new OperationCanceledException())), Is.True);
            Assert.That(WindowsCertificateTrustPolicy.IsCancellation(
                new CryptographicException(WindowsCertificateTrustPolicy.HResultAccessDenied)), Is.False);

            Assert.That(WindowsCertificateTrustPolicy.IsAccessDenied(
                new UnauthorizedAccessException()), Is.True);
            Assert.That(WindowsCertificateTrustPolicy.IsAccessDenied(
                new CryptographicException(WindowsCertificateTrustPolicy.HResultAccessDenied)), Is.True);
            Assert.That(WindowsCertificateTrustPolicy.IsAccessDenied(
                new Win32Exception(WindowsCertificateTrustPolicy.ErrorAccessDenied)), Is.True);
            Assert.That(WindowsCertificateTrustPolicy.IsAccessDenied(
                new CryptographicException(WindowsCertificateTrustPolicy.HResultCanceled)), Is.False);
        });
    }

    [Test]
    public void LinuxDetectsDistroStoresWithCorrectRefreshArguments()
    {
        // SteamOS / Arch
        var steamOsStore = LinuxCertificateTrustHelper.DetectSystemCertificateStore(
            isSteamOS: true,
            fileExists: p => p == "/usr/bin/update-ca-trust",
            directoryExists: p => p == "/etc/ca-certificates/trust-source");
        Assert.That(steamOsStore, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(steamOsStore!.AnchorDirectory, Is.EqualTo("/etc/ca-certificates/trust-source/anchors"));
            Assert.That(steamOsStore.UsesP11Kit, Is.True);
            Assert.That(steamOsStore.InstallArguments, Is.EqualTo(new[] { "extract" }));
            Assert.That(steamOsStore.RemoveArguments, Is.EqualTo(new[] { "extract" }));
        });

        // Fedora / RHEL / Bazzite
        var fedoraStore = LinuxCertificateTrustHelper.DetectSystemCertificateStore(
            isSteamOS: false,
            fileExists: p => p == "/usr/bin/update-ca-trust",
            directoryExists: p => p == "/etc/pki/ca-trust/source");
        Assert.That(fedoraStore, Is.Not.Null);
        Assert.That(fedoraStore!.AnchorDirectory, Is.EqualTo("/etc/pki/ca-trust/source/anchors"));

        // openSUSE uses -f instead of --fresh
        var openSuseStore = LinuxCertificateTrustHelper.DetectSystemCertificateStore(
            isSteamOS: false,
            fileExists: p => p == "/usr/sbin/update-ca-certificates",
            directoryExists: p => p == "/etc/pki/trust");
        Assert.That(openSuseStore, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(openSuseStore!.AnchorDirectory, Is.EqualTo("/etc/pki/trust/anchors"));
            Assert.That(openSuseStore.UsesP11Kit, Is.False);
            Assert.That(openSuseStore.RemoveArguments, Is.EqualTo(new[] { "-f" }));
        });

        // Debian / Ubuntu
        var debianStore = LinuxCertificateTrustHelper.DetectSystemCertificateStore(
            isSteamOS: false,
            fileExists: p => p == "/usr/sbin/update-ca-certificates",
            directoryExists: _ => false);
        Assert.That(debianStore, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(debianStore!.AnchorDirectory, Is.EqualTo("/usr/local/share/ca-certificates"));
            Assert.That(debianStore.RemoveArguments, Is.EqualTo(new[] { "--fresh" }));
        });
    }

    [Test]
    public void LinuxDetectsReadOnlyMountsIncludingOverlayAndEscapedPaths()
    {
        const string steamOsWritableEtcMounts = """
            /dev/nvme0n1p4 / btrfs ro,relatime,compress=zstd:3 0 0
            overlay /etc overlay rw,relatime,lowerdir=/sysroot/etc,upperdir=/var/lib/overlays/etc/upper 0 0
            """;

        const string immutableReadOnlyMounts = """
            /dev/nvme0n1p4 / btrfs ro,relatime 0 0
            /dev/nvme0n1p4 /etc/ca-certificates btrfs ro,relatime 0 0
            """;

        const string escapedSpaceMount = """
            /dev/sda1 /mnt/my\040drive ext4 ro,relatime 0 0
            """;

        var steamOsStore = LinuxCertificateTrustHelper.DetectSystemCertificateStore(
            isSteamOS: true,
            fileExists: p => p == "/usr/bin/update-ca-trust",
            directoryExists: p => p == "/etc/ca-certificates/trust-source")!;

        Assert.Multiple(() =>
        {
            Assert.That(LinuxCertificateTrustHelper.IsPathOnReadOnlyMount("/usr/bin/foo", steamOsWritableEtcMounts), Is.True);
            Assert.That(LinuxCertificateTrustHelper.IsPathOnReadOnlyMount("/etc/ca-certificates/trust-source/anchors", steamOsWritableEtcMounts), Is.False);
            Assert.That(LinuxCertificateTrustHelper.IsSystemStoreWritable(steamOsStore, steamOsWritableEtcMounts), Is.True);

            Assert.That(LinuxCertificateTrustHelper.IsSystemStoreWritable(steamOsStore, immutableReadOnlyMounts), Is.False);
            Assert.That(LinuxCertificateTrustHelper.IsPathOnReadOnlyMount("/mnt/my drive/certs", escapedSpaceMount), Is.True);
        });
    }

    [Test]
    public void LinuxChecksTheMountContainingTheResolvedCertificateStore()
    {
        if (!OperatingSystem.IsLinux())
            Assert.Ignore("Symbolic link mount detection is specific to Linux.");

        var root = Path.Combine(LinuxCertificateTrustHelper.ResolveDirectoryPath(Path.GetTempPath()),
            $"wtts-cert-mount-{Guid.NewGuid():N}");
        var readOnly = Path.Combine(root, "usr");
        var writable = Path.Combine(root, "var");
        Directory.CreateDirectory(readOnly);
        Directory.CreateDirectory(writable);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(readOnly, "local"), "../var");
            Directory.CreateSymbolicLink(Path.Combine(writable, "readonly"), "../usr");
            var mounts = $"""
                /dev/root / ext4 rw 0 0
                overlay {readOnly} overlay ro 0 0
                /dev/var {writable} ext4 rw 0 0
                """;
            var writableStore = new LinuxSystemCertificateStore(
                Path.Combine(readOnly, "local", "share", "ca-certificates"),
                "update-ca-certificates", false, [], [],
                [Path.Combine(readOnly, "local", "share", "ca-certificates")]);
            var readOnlyStore = writableStore with
            {
                WritableCheckPaths = [Path.Combine(writable, "readonly", "missing")],
            };
            var systemTrusted = false;
            var elevatedInstallCalled = false;
            var installResult = LinuxCertificateTrustHelper.ExecuteInstallFlow(
                hasSystemStore: true,
                systemStoreWritable: LinuxCertificateTrustHelper.IsSystemStoreWritable(
                    writableStore, mounts, LinuxCertificateTrustHelper.ResolveDirectoryPath),
                isSteamOS: false,
                isSystemTrusted: () => systemTrusted,
                isNssTrusted: () => false,
                recordNssInstallation: () => { },
                runElevatedSystemInstall: () =>
                {
                    elevatedInstallCalled = true;
                    systemTrusted = true;
                    return 0;
                },
                installNss: () => { });

            Assert.Multiple(() =>
            {
                Assert.That(LinuxCertificateTrustHelper.ResolveDirectoryPath(writableStore.AnchorDirectory),
                    Is.EqualTo(Path.Combine(writable, "share", "ca-certificates")));
                Assert.That(LinuxCertificateTrustHelper.IsSystemStoreWritable(
                    writableStore, mounts, LinuxCertificateTrustHelper.ResolveDirectoryPath), Is.True);
                Assert.That(LinuxCertificateTrustHelper.IsSystemStoreWritable(
                    readOnlyStore, mounts, LinuxCertificateTrustHelper.ResolveDirectoryPath), Is.False);
                Assert.That(elevatedInstallCalled, Is.True);
                Assert.That(installResult, Is.True);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void SteamOsFallsBackToNssWhenPkexecIsCanceledOrReadOnly()
    {
        // Case 1: SteamOS writable /etc, user cancels pkexec (no deck password set) -> falls back to NSS and succeeds!
        var nssInstalled = false;
        var pkexecCalled = false;
        var result = LinuxCertificateTrustHelper.ExecuteInstallFlow(
            hasSystemStore: true,
            systemStoreWritable: true,
            isSteamOS: true,
            isSystemTrusted: () => false,
            isNssTrusted: () => nssInstalled,
            recordNssInstallation: () => { },
            runElevatedSystemInstall: () => { pkexecCalled = true; return LinuxCertificateTrustHelper.ElevationCanceledExitCode; },
            installNss: () => nssInstalled = true);

        Assert.Multiple(() =>
        {
            Assert.That(pkexecCalled, Is.True);
            Assert.That(nssInstalled, Is.True);
            Assert.That(result, Is.True);
        });

        // Case 2: SteamOS read-only system store -> skips pkexec completely and installs NSS directly!
        nssInstalled = false;
        pkexecCalled = false;
        var readOnlyResult = LinuxCertificateTrustHelper.ExecuteInstallFlow(
            hasSystemStore: true,
            systemStoreWritable: false,
            isSteamOS: true,
            isSystemTrusted: () => false,
            isNssTrusted: () => nssInstalled,
            recordNssInstallation: () => { },
            runElevatedSystemInstall: () => { pkexecCalled = true; return 0; },
            installNss: () => nssInstalled = true);

        Assert.Multiple(() =>
        {
            Assert.That(pkexecCalled, Is.False);
            Assert.That(nssInstalled, Is.True);
            Assert.That(readOnlyResult, Is.True);
        });

        // Case 3: SteamOS where user cancels pkexec AND certutil is missing (NSS cannot be installed) -> returns null (canceled)
        var canceledWithoutCertutil = LinuxCertificateTrustHelper.ExecuteInstallFlow(
            hasSystemStore: true,
            systemStoreWritable: true,
            isSteamOS: true,
            isSystemTrusted: () => false,
            isNssTrusted: () => false,
            recordNssInstallation: () => { },
            runElevatedSystemInstall: () => LinuxCertificateTrustHelper.ElevationCanceledExitCode,
            installNss: () => { });
        Assert.That(canceledWithoutCertutil, Is.Null);

        // Case 4: Standard writable Linux -> canceling pkexec aborts immediately without NSS-only fallback
        nssInstalled = false;
        var standardCanceled = LinuxCertificateTrustHelper.ExecuteInstallFlow(
            hasSystemStore: true,
            systemStoreWritable: true,
            isSteamOS: false,
            isSystemTrusted: () => false,
            isNssTrusted: () => nssInstalled,
            recordNssInstallation: () => { },
            runElevatedSystemInstall: () => LinuxCertificateTrustHelper.ElevationCanceledExitCode,
            installNss: () => nssInstalled = true);

        Assert.Multiple(() =>
        {
            Assert.That(standardCanceled, Is.Null);
            Assert.That(nssInstalled, Is.False);
        });
    }

    [Test]
    public void LinuxNssHelpersFindBrewToolFlatpakSteamAndMultiPemCertificates()
    {
        var certutilPath = LinuxCertificateTrustHelper.FindUserTool(
            "certutil",
            fileExists: p => p == "/home/linuxbrew/.linuxbrew/bin/certutil",
            pathEnv: "/usr/bin:/bin");
        Assert.That(certutilPath, Is.EqualTo("/home/linuxbrew/.linuxbrew/bin/certutil"));

        var nssDirs = LinuxCertificateTrustHelper.GetNssDirectories(
            home: "/home/deck",
            xdgDataHome: "/home/deck/.local/share",
            directoryExists: p => p is "/home/deck/.pki/nssdb"
                or "/home/deck/.local/share/pki/nssdb"
                or "/home/deck/.var/app/com.valvesoftware.Steam"
                or "/home/deck/.var/app/com.google.Chrome/.pki/nssdb");

        Assert.Multiple(() =>
        {
            Assert.That(nssDirs.PrimaryDirectories, Is.EqualTo(new[]
            {
                "/home/deck/.pki/nssdb",
                "/home/deck/.local/share/pki/nssdb",
            }));
            Assert.That(nssDirs.ExtraAppDirectories, Is.EqualTo(new[]
            {
                "/home/deck/.var/app/com.valvesoftware.Steam/.pki/nssdb",
                "/home/deck/.var/app/com.google.Chrome/.pki/nssdb",
            }));
        });

        const string certutilOutput = """
            Certificate Nickname                                         Trust Attributes
                                                                         SSL,S/MIME,JAR/XPI

            SteamTools                                                   CT,,
            SteamTools ABCD1234                                          C,,
            """;
        var entries = LinuxCertificateTrustHelper.ParseCertutilListEntries(certutilOutput);
        Assert.That(entries, Is.EqualTo(new[]
        {
            ("SteamTools", "CT"),
            ("SteamTools ABCD1234", "C"),
        }));

        // Multi-certificate PEM export (duplicate nickname in NSS DB): must match the 2nd certificate too!
        var now = DateTimeOffset.UtcNow;
        using var cert1 = CertGenerator.CreateCACertificate(new X500DistinguishedName("CN=SteamTools Certificate"), now.AddDays(-2), now.AddDays(10));
        using var cert2 = CertGenerator.CreateCACertificate(new X500DistinguishedName("CN=SteamTools Certificate"), now.AddDays(-1), now.AddDays(20));
        using var other = CertGenerator.CreateCACertificate(new X500DistinguishedName("CN=Other CA"), now.AddDays(-1), now.AddDays(20));
        var multiPem = cert1.ExportCertificatePem() + "\n" + cert2.ExportCertificatePem() + "\n";

        Assert.Multiple(() =>
        {
            Assert.That(LinuxCertificateTrustHelper.PemContainsCertificate(multiPem, cert1.RawData), Is.True);
            Assert.That(LinuxCertificateTrustHelper.PemContainsCertificate(multiPem, cert2.RawData), Is.True);
            Assert.That(LinuxCertificateTrustHelper.PemContainsCertificate(multiPem, other.RawData), Is.False);
        });
    }

    [Test]
    public void MacCertificateTrustHelperParsesHashesWithCrlfAndAdminOutputs()
    {
        const string securityOutput =
            "SHA-256 hash: AABBCCDD00112233\r\n" +
            "SHA-1 hash: 11223344\r\n" +
            "keychain: \"/Library/Keychains/System.keychain\"\r\n" +
            "  SHA-256 hash:   ffeeddcc99887766  \r\n";

        Assert.Multiple(() =>
        {
            Assert.That(MacCertificateTrustHelper.ContainsSha256Hash(securityOutput, "aabbccdd00112233"), Is.True);
            Assert.That(MacCertificateTrustHelper.ContainsSha256Hash(securityOutput, "FFEEDDCC99887766"), Is.True);
            Assert.That(MacCertificateTrustHelper.ContainsSha256Hash(securityOutput, "11223344"), Is.False);

            Assert.That(MacCertificateTrustHelper.ParseAdminScriptOutput("ok\n"), Is.True);
            Assert.That(MacCertificateTrustHelper.ParseAdminScriptOutput("canceled\r\n"), Is.Null);
            Assert.That(MacCertificateTrustHelper.ParseAdminScriptOutput("unexpected"), Is.False);
        });
    }

    [Test]
    public void FrontendRecognizesCanceledCertificateCode()
    {
        var type = typeof(StartProxyResultCode).Assembly.GetType("BD.WTTS.Services.CertificateFailurePresenter");
        var method = type!.GetMethod("IsCertificateFailure", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null);

        Assert.That((bool)method!.Invoke(null, [StartProxyResultCode.TrustRootCertificateCanceled])!, Is.True);
    }
}
