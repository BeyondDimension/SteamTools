using System.IO.Compression;
using System.Security.Cryptography;

namespace BD.WTTS.Services.Implementation;

internal static class AsfReleaseVerifier
{
    internal const string ArchiveName = "ASF-win-x64.zip";
    internal const string ExecutableName = "ArchiSteamFarm.exe";

    internal static FileStream CreateTemporaryArchive(string directory)
        => new(Path.Combine(directory, Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.DeleteOnClose);

    internal static async Task<bool> VerifyAsync(HttpClient client, string directory, Version version, string executable)
    {
        var expected = await GetReferenceHashAsync(client, directory, version).ConfigureAwait(false);
        using var input = File.OpenRead(executable);
        var actual = await SHA256.HashDataAsync(input).ConfigureAwait(false);
        return actual.AsSpan().SequenceEqual(expected);
    }

    static async Task<byte[]> GetReferenceHashAsync(HttpClient client, string directory, Version version)
    {
        var hashPath = GetHashPath(directory, version);
        if (File.Exists(hashPath))
        {
            using var cached = new FileStream(hashPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (cached.Length == SHA256.HashSizeInBytes)
            {
                var digest = new byte[SHA256.HashSizeInBytes];
                await cached.ReadExactlyAsync(digest).ConfigureAwait(false);
                return digest;
            }
        }

        // Older installations retained the original release ZIP beside the extracted files.
        var legacyArchive = Path.Combine(directory, $"ASF-{version}", ArchiveName);
        if (File.Exists(legacyArchive))
        {
            try
            {
                using var legacy = ZipFile.OpenRead(legacyArchive);
                return await CacheHashAsync(directory, version, legacy).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                // A previous download may have stopped before the archive was complete.
            }
        }

        var url = $"https://github.com/JustArchiNET/ArchiSteamFarm/releases/download/{version}/{ArchiveName}";
        using var timeout = new CancellationTokenSource(client.Timeout);
        using var body = await client.GetStreamAsync(url, timeout.Token).ConfigureAwait(false);
        using var file = CreateTemporaryArchive(Path.GetTempPath());
        await body.CopyToAsync(file, timeout.Token).ConfigureAwait(false);
        file.Position = 0;
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        return await CacheHashAsync(directory, version, archive, timeout.Token).ConfigureAwait(false);
    }

    internal static async Task<byte[]> CacheHashAsync(string directory, Version version, ZipArchive archive, CancellationToken token = default)
    {
        var entry = archive.GetEntry(ExecutableName) ?? throw new InvalidDataException(ExecutableName);
        if (archive.Entries.Any(other => other != entry && other.FullName.Equals(ExecutableName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"Duplicate {ExecutableName} entry.");
        using var stream = entry.Open();
        var digest = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        var path = GetHashPath(directory, version);
        try
        {
            await WriteHashAsync(path, digest, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Read-only installations can still verify against the release archive.
            Log.Debug(nameof(AsfReleaseVerifier), ex, "Could not cache the ASF release hash.");
        }
        return digest;
    }

    static async Task WriteHashAsync(string path, byte[] digest, CancellationToken token)
    {
        var cache = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = Path.Combine(cache.FullName, Path.GetRandomFileName());
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
                await output.WriteAsync(digest, token).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    static string GetHashPath(string directory, Version version)
        => Path.Combine(directory, "ASFReferenceHashes", $"ASF-win-x64-{version}.sha256");
}
