using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using BD.WTTS.Services.Implementation;

namespace BD.WTTS.UnitTest;

public sealed class AsfReleaseVerifierTest
{
    static readonly Version Version = new(1, 2, 3, 4);
    static readonly byte[] Executable = "reference executable"u8.ToArray();

    [TestCase(true)]
    [TestCase(false)]
    public async Task VerifiesOfflineAfterFirstUseAndDetectsChangedInstalledExecutable(bool legacy)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var release = directory.CreateSubdirectory($"ASF-{Version}");
            var path = Path.Combine(release.FullName, AsfReleaseVerifier.ExecutableName);
            await File.WriteAllBytesAsync(path, Executable);
            var archive = MakeArchive(AsfReleaseVerifier.ExecutableName);
            if (legacy)
                await File.WriteAllBytesAsync(Path.Combine(release.FullName, AsfReleaseVerifier.ArchiveName), archive);
            using var handler = new ArchiveHandler(archive);
            using var client = new HttpClient(handler) { MaxResponseContentBufferSize = 8 };
            Assert.That(await AsfReleaseVerifier.VerifyAsync(client, directory.FullName, Version, path), Is.True);
            Assert.That(await AsfReleaseVerifier.VerifyAsync(client, directory.FullName, Version, path), Is.True);
            await File.WriteAllTextAsync(path, "modified");
            Assert.That(await AsfReleaseVerifier.VerifyAsync(client, directory.FullName, Version, path), Is.False);
            Assert.That(handler.Requests, Is.EqualTo(legacy ? 0 : 1));
            var hash = directory.EnumerateFiles("*.sha256", SearchOption.AllDirectories).Single();
            Assert.That(await File.ReadAllBytesAsync(hash.FullName), Is.EqualTo(SHA256.HashData(Executable)));
            Assert.That(directory.EnumerateFiles("*", SearchOption.AllDirectories).Count(), Is.EqualTo(legacy ? 3 : 2));
        }
        finally { directory.Delete(true); }
    }

    [Test]
    public async Task MissingArchiveEntryLeavesNoReferenceOrExtractedFiles()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var client = new HttpClient(new ArchiveHandler(MakeArchive("other.exe")));
            await Assert.ThatAsync(async () => await AsfReleaseVerifier.VerifyAsync(client, directory.FullName, Version, "unused"),
                Throws.TypeOf<InvalidDataException>());
            Assert.That(directory.EnumerateFileSystemInfos(), Is.Empty);
        }
        finally { directory.Delete(true); }
    }

    [Test]
    public async Task InterruptedLegacyDownloadFallsBackToTheRelease()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var release = directory.CreateSubdirectory($"ASF-{Version}");
            await File.WriteAllBytesAsync(Path.Combine(release.FullName, AsfReleaseVerifier.ArchiveName), [1, 2, 3]);
            var path = Path.Combine(release.FullName, AsfReleaseVerifier.ExecutableName);
            await File.WriteAllBytesAsync(path, Executable);
            using var handler = new ArchiveHandler(MakeArchive(AsfReleaseVerifier.ExecutableName));
            using var client = new HttpClient(handler);
            Assert.That(await AsfReleaseVerifier.VerifyAsync(client, directory.FullName, Version, path), Is.True);
            Assert.That(handler.Requests, Is.EqualTo(1));
        }
        finally { directory.Delete(true); }
    }

    [Test]
    public async Task AValidReleaseCanBeVerifiedWhenTheCacheIsUnavailable()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "ASFReferenceHashes"), "occupied");
            var path = Path.Combine(directory.FullName, AsfReleaseVerifier.ExecutableName);
            await File.WriteAllBytesAsync(path, Executable);
            using var client = new HttpClient(new ArchiveHandler(MakeArchive(AsfReleaseVerifier.ExecutableName)));
            Assert.That(await AsfReleaseVerifier.VerifyAsync(client, directory.FullName, Version, path), Is.True);
        }
        finally { directory.Delete(true); }
    }

    static byte[] MakeArchive(string name)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var body = zip.CreateEntry(name).Open())
                body.Write(Executable);
            zip.CreateEntry("dependencies/unused.dll");
        }
        return data.ToArray();
    }

    sealed class ArchiveHandler(byte[] archive) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) });
        }
    }
}
