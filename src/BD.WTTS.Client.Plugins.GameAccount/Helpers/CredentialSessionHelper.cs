using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text.Json;
using SJsonSerializer = System.Text.Json.JsonSerializer;

namespace BD.WTTS.Helpers;

internal interface ICredentialSessionBackend
{
    byte[] Protect(ReadOnlySpan<byte> plain);

    byte[] Unprotect(ReadOnlySpan<byte> encrypted);

    bool TryReadCredential(string target, out CredentialSessionCredential? credential);

    IReadOnlyList<CredentialSessionCredential> ReadCredentials(string target);

    void WriteCredential(CredentialSessionCredential credential);

    void DeleteCredential(string target);
}

internal static class CredentialSessionHelper
{
    internal const int SnapshotVersion = 1;
    internal const int MaxFiles = 128;
    internal const int MaxFileSize = 4 << 20;
    internal const int MaxTotalSize = 16 << 20;
    internal const int MaxSnapshotSize = 24 << 20;
    internal const int MaxCredentialBlobSize = 2560;
    const string LegacyGenericTargetPrefix = "LegacyGeneric:target=";

    internal static ICredentialSessionBackend DefaultBackend { get; } =
#if WINDOWS
        new WindowsCredentialSessionBackend();
#else
        new UnsupportedCredentialSessionBackend();
#endif

    internal static string[] GetTargetCandidates(string target)
    {
        target = target.Trim();
        if (string.IsNullOrEmpty(target))
            return [];

        if (target.StartsWith(LegacyGenericTargetPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var raw = target[LegacyGenericTargetPrefix.Length..].Trim();
            if (string.IsNullOrEmpty(raw) || string.Equals(raw, target, StringComparison.OrdinalIgnoreCase))
                return [target];
            return [target, raw];
        }

        return [target, LegacyGenericTargetPrefix + target];
    }

    internal static bool TargetMatches(string expected, string actual)
    {
        static string Normalize(string value)
        {
            value = value.Trim();
            if (value.StartsWith(LegacyGenericTargetPrefix, StringComparison.OrdinalIgnoreCase))
                value = value[LegacyGenericTargetPrefix.Length..].Trim();
            return value.ToLowerInvariant();
        }

        var normalizedExpected = Normalize(expected);
        return !string.IsNullOrEmpty(normalizedExpected) && normalizedExpected == Normalize(actual);
    }

    internal static bool TryParseJsonSelectReference(string? raw, out string filePath, out string jsonPath)
    {
        filePath = string.Empty;
        jsonPath = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("JSON_SELECT::", StringComparison.Ordinal))
            trimmed = trimmed["JSON_SELECT::".Length..];

        var separatorIndex = trimmed.IndexOf("::", StringComparison.Ordinal);
        if (separatorIndex <= 0)
            return false;

        filePath = trimmed[..separatorIndex].Trim();
        jsonPath = trimmed[(separatorIndex + 2)..].Trim();
        return !string.IsNullOrEmpty(filePath) && !string.IsNullOrEmpty(jsonPath);
    }

    internal static string? SelectJsonString(ReadOnlySpan<byte> utf8Json, string jsonPath)
    {
        if (utf8Json.Length >= 3 && utf8Json[0] == 0xEF && utf8Json[1] == 0xBB && utf8Json[2] == 0xBF)
            utf8Json = utf8Json[3..];

        if (utf8Json.IsEmpty || string.IsNullOrWhiteSpace(jsonPath))
            return null;

        var normalizedPath = jsonPath.Trim();
        if (normalizedPath.StartsWith("$.", StringComparison.Ordinal))
            normalizedPath = normalizedPath[2..];
        else if (normalizedPath.StartsWith('$'))
            normalizedPath = normalizedPath[1..];

        using var doc = JsonDocument.Parse(utf8Json.ToArray());
        var current = doc.RootElement;
        foreach (var segment in normalizedPath.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out current))
                return null;
        }

        if (current.ValueKind != JsonValueKind.String)
            return null;

        var value = current.GetString()?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    internal static bool IsValidAccountId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 128)
            return false;

        foreach (var ch in id)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
                return false;
        }

        return true;
    }

    internal static bool IsValidSessionFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || Path.GetFileName(name) != name)
            return false;

        if (name.EndsWith('.') || name.EndsWith(' '))
            return false;

        foreach (var ch in name)
        {
            if (char.IsControl(ch) || ch is '/' or '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*')
                return false;
        }

        return name.Length <= 255;
    }

    internal static string? ReadProtectedUniqueId(PlatformAccount platform, ICredentialSessionBackend? backend = null)
    {
        backend ??= DefaultBackend;
        if (!TryParseJsonSelectReference(platform.UniqueIdPath, out var rawFilePath, out var jsonPath))
            return null;

        var expandedPath = IOPath.ExpandEnvironmentVariables(rawFilePath, platform.FolderPath);
        if (string.IsNullOrEmpty(expandedPath) || !File.Exists(expandedPath))
            return null;

        var encrypted = ReadFileLimited(expandedPath, MaxFileSize);
        if (encrypted == null || encrypted.Length == 0)
            return null;

        byte[]? plain = null;
        try
        {
            plain = backend.Unprotect(encrypted);
            var id = SelectJsonString(plain, jsonPath);
            return IsValidAccountId(id) ? id : null;
        }
        catch (Exception ex)
        {
            Log.Error(nameof(CredentialSessionHelper), ex, $"Failed to read DPAPI unique ID from {expandedPath}");
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encrypted);
            if (plain != null)
                CryptographicOperations.ZeroMemory(plain);
        }
    }

    internal static bool TrySaveSession(
        PlatformAccount platform,
        string localCachePath,
        string expectedUniqueId,
        ICredentialSessionBackend? backend = null)
    {
        backend ??= DefaultBackend;
        if (!TryResolveConfig(platform, out var settings, out var authDir, out var idFileName, out var idJsonPath))
            return false;

        if (!backend.TryReadCredential(settings.Target, out var credential) || credential == null)
        {
            Log.Warn(nameof(CredentialSessionHelper), $"Credential not found for target: {settings.Target}");
            return false;
        }

        Dictionary<string, byte[]>? files = null;
        byte[]? plainJson = null;
        byte[]? protectedSnapshot = null;
        try
        {
            if (!ValidateCredential(settings.Target, credential))
                return false;

            files = ReadSessionDirectoryFiles(authDir, allowMissing: false);
            if (files == null || !ValidateSessionFiles(files, idFileName, settings.JsonFiles, requireIdentity: true))
                return false;

            var liveId = ExtractAccountIdFromFiles(files, idFileName, idJsonPath, backend);
            if (!string.Equals(liveId, expectedUniqueId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                Log.Warn(nameof(CredentialSessionHelper), "Account ID changed while saving credential session.");
                return false;
            }

            var snapshot = new CredentialSessionSnapshot
            {
                Version = SnapshotVersion,
                UniqueId = liveId!,
                Credential = CloneCredential(credential),
                AuthFiles = files,
            };

            plainJson = SJsonSerializer.SerializeToUtf8Bytes(snapshot, GameAccountJsonContext.Default.CredentialSessionSnapshot);
            protectedSnapshot = backend.Protect(plainJson);

            Directory.CreateDirectory(localCachePath);
            var snapshotPath = Path.Combine(localCachePath, settings.SnapshotFile);
            WriteFileAtomic(snapshotPath, protectedSnapshot);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(nameof(CredentialSessionHelper), ex, $"Failed to save credential session for {platform.FullName}");
            return false;
        }
        finally
        {
            WipeCredential(credential);
            WipeFiles(files);
            if (plainJson != null)
                CryptographicOperations.ZeroMemory(plainJson);
            if (protectedSnapshot != null)
                CryptographicOperations.ZeroMemory(protectedSnapshot);
        }
    }

    internal static bool TryLoadValidatedSnapshot(
        PlatformAccount platform,
        string localCachePath,
        string expectedUniqueId,
        out CredentialSessionSnapshot? snapshot,
        ICredentialSessionBackend? backend = null)
    {
        snapshot = null;
        backend ??= DefaultBackend;
        if (!TryResolveConfig(platform, out var settings, out _, out var idFileName, out var idJsonPath))
            return false;

        var snapshotPath = Path.Combine(localCachePath, settings.SnapshotFile);
        if (!File.Exists(snapshotPath))
            return false;

        var protectedBytes = ReadFileLimited(snapshotPath, MaxSnapshotSize);
        if (protectedBytes == null || protectedBytes.Length == 0)
            return false;

        byte[]? plain = null;
        try
        {
            plain = backend.Unprotect(protectedBytes);
            var parsed = SJsonSerializer.Deserialize(plain, GameAccountJsonContext.Default.CredentialSessionSnapshot);
            if (parsed == null || parsed.Version != SnapshotVersion)
                return false;

            if (!string.Equals(parsed.UniqueId.Trim(), expectedUniqueId.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;

            if (!ValidateCredential(settings.Target, parsed.Credential))
                return false;

            if (!ValidateSessionFiles(parsed.AuthFiles, idFileName, settings.JsonFiles, requireIdentity: true))
                return false;

            var tokenId = ExtractAccountIdFromFiles(parsed.AuthFiles, idFileName, idJsonPath, backend);
            if (!string.Equals(tokenId, expectedUniqueId.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;

            snapshot = parsed;
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(nameof(CredentialSessionHelper), ex, $"Failed to load credential session snapshot for {platform.FullName}");
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
            if (plain != null)
                CryptographicOperations.ZeroMemory(plain);
        }
    }

    internal static bool TryApplySession(
        PlatformAccount platform,
        CredentialSessionSnapshot? targetSnapshot,
        ICredentialSessionBackend? backend = null)
    {
        backend ??= DefaultBackend;
        if (!TryResolveConfig(platform, out var settings, out var authDir, out _, out _))
            return false;

        var previousFiles = ReadSessionDirectoryFiles(authDir, allowMissing: true);
        if (previousFiles == null)
            return false;

        IReadOnlyList<CredentialSessionCredential> previousCredentials;
        try
        {
            previousCredentials = backend.ReadCredentials(settings.Target);
        }
        catch (Exception ex)
        {
            WipeFiles(previousFiles);
            Log.Error(nameof(CredentialSessionHelper), ex, $"Failed to read current credential for {platform.FullName}");
            return false;
        }

        try
        {
            var newFiles = targetSnapshot?.AuthFiles ?? new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var newCredentials = targetSnapshot != null
                ? new[] { targetSnapshot.Credential }
                : Array.Empty<CredentialSessionCredential>();

            ReplaceSessionState(authDir, settings.Target, newFiles, newCredentials, backend);
            ClearExtraResetPaths(platform, authDir);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(nameof(CredentialSessionHelper), ex, $"Failed to apply credential session for {platform.FullName}; rolling back.");
            try
            {
                ReplaceSessionState(authDir, settings.Target, previousFiles, previousCredentials, backend);
            }
            catch (Exception rollbackEx)
            {
                Log.Error(nameof(CredentialSessionHelper), rollbackEx, $"Rollback failed for {platform.FullName}");
            }
            return false;
        }
        finally
        {
            WipeFiles(previousFiles);
            foreach (var cred in previousCredentials)
                WipeCredential(cred);
        }
    }

    internal static void WipeSnapshot(CredentialSessionSnapshot? snapshot)
    {
        if (snapshot == null)
            return;
        WipeCredential(snapshot.Credential);
        WipeFiles(snapshot.AuthFiles);
    }

    static void ReplaceSessionState(
        string authDir,
        string target,
        Dictionary<string, byte[]> files,
        IReadOnlyList<CredentialSessionCredential> credentials,
        ICredentialSessionBackend backend)
    {
        Directory.CreateDirectory(authDir);
        var parentDir = Path.GetDirectoryName(authDir) ?? authDir;
        var stageDir = Path.Combine(parentDir, $".wtts-session-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stageDir);

        try
        {
            foreach (var (name, data) in files)
            {
                if (!IsValidSessionFileName(name))
                    throw new InvalidOperationException($"Invalid session filename: {name}");
                File.WriteAllBytes(Path.Combine(stageDir, name), data);
            }

            foreach (var existing in Directory.GetFiles(authDir))
                File.Delete(existing);

            foreach (var name in files.Keys)
                File.Move(Path.Combine(stageDir, name), Path.Combine(authDir, name), overwrite: true);

            backend.DeleteCredential(target);
            foreach (var credential in credentials)
                backend.WriteCredential(credential);
        }
        finally
        {
            try
            {
                if (Directory.Exists(stageDir))
                    Directory.Delete(stageDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    static void ClearExtraResetPaths(PlatformAccount platform, string authDir)
    {
        if (platform.ClearPaths == null)
            return;

        var normalizedAuthDir = Path.GetFullPath(authDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var raw in platform.ClearPaths)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw == "SAME_AS_LOGIN_FILES")
                continue;

            var expanded = IOPath.ExpandEnvironmentVariables(raw, platform.FolderPath);
            if (string.IsNullOrEmpty(expanded))
                continue;

            var normalized = Path.GetFullPath(expanded).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(normalized, normalizedAuthDir, StringComparison.OrdinalIgnoreCase))
                continue;

            if (Directory.Exists(expanded))
                PathHelper.RecursiveDelete(expanded, keepFolders: false);
            else if (File.Exists(expanded))
                IPlatformService.Instance.FileTryDelete(expanded);
        }
    }

    static bool TryResolveConfig(
        PlatformAccount platform,
        out CredentialSessionSettings settings,
        out string authDir,
        out string idFileName,
        out string idJsonPath)
    {
        settings = platform.CredentialSession!;
        authDir = string.Empty;
        idFileName = string.Empty;
        idJsonPath = string.Empty;

        if (settings == null || string.IsNullOrWhiteSpace(settings.Target) || !IsValidSessionFileName(settings.SnapshotFile))
            return false;

        if (platform.LoginFiles == null || platform.LoginFiles.Count != 1 || platform.UniqueIdType != UniqueIdType.DPAPI_JSON_SELECT)
            return false;

        var rawLoginDir = platform.LoginFiles.Keys.First();
        if (rawLoginDir.StartsWith("REG:", StringComparison.Ordinal) || rawLoginDir.StartsWith("JSON", StringComparison.Ordinal) || rawLoginDir.Contains('*'))
            return false;

        authDir = IOPath.ExpandEnvironmentVariables(rawLoginDir, platform.FolderPath);
        if (string.IsNullOrEmpty(authDir) || !Path.IsPathFullyQualified(authDir))
            return false;

        if (!TryParseJsonSelectReference(platform.UniqueIdPath, out var rawIdFile, out idJsonPath))
            return false;

        var expandedIdFile = IOPath.ExpandEnvironmentVariables(rawIdFile, platform.FolderPath);
        var idFileDir = Path.GetDirectoryName(expandedIdFile);
        if (string.IsNullOrEmpty(idFileDir))
            return false;

        var normAuthDir = Path.GetFullPath(authDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normIdDir = Path.GetFullPath(idFileDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.Equals(normAuthDir, normIdDir, StringComparison.OrdinalIgnoreCase))
            return false;

        idFileName = Path.GetFileName(expandedIdFile);
        return IsValidSessionFileName(idFileName);
    }

    static string? ExtractAccountIdFromFiles(
        Dictionary<string, byte[]> files,
        string idFileName,
        string idJsonPath,
        ICredentialSessionBackend backend)
    {
        if (!files.TryGetValue(idFileName, out var encrypted) || encrypted.Length == 0)
            return null;

        byte[]? plain = null;
        try
        {
            plain = backend.Unprotect(encrypted);
            var id = SelectJsonString(plain, idJsonPath);
            return IsValidAccountId(id) ? id : null;
        }
        finally
        {
            if (plain != null)
                CryptographicOperations.ZeroMemory(plain);
        }
    }

    static Dictionary<string, byte[]>? ReadSessionDirectoryFiles(string authDir, bool allowMissing)
    {
        if (!Directory.Exists(authDir))
            return allowMissing ? new Dictionary<string, byte[]>(StringComparer.Ordinal) : null;

        var entries = Directory.GetFileSystemEntries(authDir);
        if (entries.Length > MaxFiles)
            return null;

        var files = new Dictionary<string, byte[]>(entries.Length, StringComparer.Ordinal);
        long total = 0;
        try
        {
            foreach (var entry in entries)
            {
                var info = new FileInfo(entry);
                if (!info.Exists || info.Attributes.HasFlag(FileAttributes.Directory) || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    WipeFiles(files);
                    return null;
                }

                var name = info.Name;
                if (!IsValidSessionFileName(name) || info.Length > MaxFileSize)
                {
                    WipeFiles(files);
                    return null;
                }

                var bytes = ReadFileLimited(entry, MaxFileSize);
                if (bytes == null)
                {
                    WipeFiles(files);
                    return null;
                }

                total += bytes.Length;
                if (total > MaxTotalSize)
                {
                    CryptographicOperations.ZeroMemory(bytes);
                    WipeFiles(files);
                    return null;
                }

                files[name] = bytes;
            }

            return files;
        }
        catch
        {
            WipeFiles(files);
            return null;
        }
    }

    static bool ValidateSessionFiles(
        Dictionary<string, byte[]> files,
        string idFileName,
        List<string>? requiredJsonFiles,
        bool requireIdentity)
    {
        if (files.Count > MaxFiles)
            return false;

        long total = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, data) in files)
        {
            if (!IsValidSessionFileName(name) || !seen.Add(name) || data.Length > MaxFileSize)
                return false;
            total += data.Length;
            if (total > MaxTotalSize)
                return false;
        }

        if (!requireIdentity)
            return true;

        if (!files.TryGetValue(idFileName, out var idBytes) || idBytes.Length == 0)
            return false;

        if (requiredJsonFiles != null)
        {
            foreach (var jsonFile in requiredJsonFiles)
            {
                if (!files.TryGetValue(jsonFile, out var jsonBytes) || jsonBytes.Length == 0)
                    return false;
                try
                {
                    ReadOnlySpan<byte> span = jsonBytes;
                    if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
                        span = span[3..];
                    using var _ = JsonDocument.Parse(span.ToArray());
                }
                catch
                {
                    return false;
                }
            }
        }

        return true;
    }

    static bool ValidateCredential(string expectedTarget, CredentialSessionCredential? credential)
    {
        if (credential == null)
            return false;

        return TargetMatches(expectedTarget, credential.TargetName)
            && credential.Blob.Length > 0
            && credential.Blob.Length <= MaxCredentialBlobSize
            && credential.Persist is >= 1 and <= 3;
    }

    static byte[]? ReadFileLimited(string path, int maxBytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > maxBytes)
                return null;
            var buffer = new byte[fs.Length];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = fs.Read(buffer, read, buffer.Length - read);
                if (n == 0)
                    break;
                read += n;
            }
            return read == buffer.Length ? buffer : buffer[..read];
        }
        catch
        {
            return null;
        }
    }

    static void WriteFileAtomic(string path, byte[] data)
    {
        var dir = Path.GetDirectoryName(path) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tempPath, data);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
            }
        }
    }

    static CredentialSessionCredential CloneCredential(CredentialSessionCredential source) => new()
    {
        TargetName = source.TargetName,
        UserName = source.UserName,
        TargetAlias = source.TargetAlias,
        Comment = source.Comment,
        Persist = source.Persist,
        Blob = (byte[])source.Blob.Clone(),
    };

    static void WipeCredential(CredentialSessionCredential? credential)
    {
        if (credential?.Blob != null)
            CryptographicOperations.ZeroMemory(credential.Blob);
    }

    static void WipeFiles(Dictionary<string, byte[]>? files)
    {
        if (files == null)
            return;
        foreach (var data in files.Values)
            CryptographicOperations.ZeroMemory(data);
    }
}

#if WINDOWS
internal sealed unsafe class WindowsCredentialSessionBackend : ICredentialSessionBackend
{
    const uint CRED_TYPE_GENERIC = 1;
    const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;
    const int ERROR_NOT_FOUND = 1168;

    [StructLayout(LayoutKind.Sequential)]
    struct DATA_BLOB
    {
        public uint cbData;
        public nint pbData;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CREDENTIALW
    {
        public uint Flags;
        public uint Type;
        public nint TargetName;
        public nint Comment;
        public FILETIME LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public nint TargetAlias;
        public nint UserName;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        nint szDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        nint ppszDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern nint LocalFree(nint hMem);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CredReadW(string target, uint type, uint flags, out nint credentialPtr);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CredWriteW(ref CREDENTIALW credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    static extern void CredFree(nint buffer);

    public byte[] Protect(ReadOnlySpan<byte> plain) => TransformDpapi(plain, protect: true);

    public byte[] Unprotect(ReadOnlySpan<byte> encrypted) => TransformDpapi(encrypted, protect: false);

    static byte[] TransformDpapi(ReadOnlySpan<byte> input, bool protect)
    {
        DATA_BLOB output = default;
        fixed (byte* pIn = input)
        {
            var dataIn = new DATA_BLOB
            {
                cbData = checked((uint)input.Length),
                pbData = input.IsEmpty ? nint.Zero : (nint)pIn,
            };

            var ok = protect
                ? CryptProtectData(ref dataIn, nint.Zero, nint.Zero, nint.Zero, nint.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output)
                : CryptUnprotectData(ref dataIn, nint.Zero, nint.Zero, nint.Zero, nint.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output);

            if (!ok)
            {
                var err = Marshal.GetLastWin32Error();
                throw new CryptographicException($"{(protect ? "CryptProtectData" : "CryptUnprotectData")} failed with Win32 error {err}.");
            }
        }

        try
        {
            if (output.cbData == 0 || output.pbData == nint.Zero)
                return [];

            var result = new byte[output.cbData];
            Marshal.Copy(output.pbData, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (output.pbData != nint.Zero)
            {
                if (!protect && output.cbData > 0)
                    CryptographicOperations.ZeroMemory(new Span<byte>((void*)output.pbData, checked((int)output.cbData)));
                LocalFree(output.pbData);
            }
        }
    }

    public bool TryReadCredential(string target, out CredentialSessionCredential? credential)
    {
        credential = null;
        foreach (var candidate in CredentialSessionHelper.GetTargetCandidates(target))
        {
            if (TryReadCredentialExact(candidate, out credential))
                return true;
        }
        return false;
    }

    public IReadOnlyList<CredentialSessionCredential> ReadCredentials(string target)
    {
        var results = new List<CredentialSessionCredential>();
        foreach (var candidate in CredentialSessionHelper.GetTargetCandidates(target))
        {
            if (!TryReadCredentialExact(candidate, out var cred) || cred == null)
                continue;

            if (results.Any(existing => string.Equals(existing.TargetName, cred.TargetName, StringComparison.OrdinalIgnoreCase)))
            {
                CryptographicOperations.ZeroMemory(cred.Blob);
                continue;
            }
            results.Add(cred);
        }
        return results;
    }

    static bool TryReadCredentialExact(string target, out CredentialSessionCredential? credential)
    {
        credential = null;
        if (!CredReadW(target, CRED_TYPE_GENERIC, 0, out var credPtr))
        {
            var err = Marshal.GetLastWin32Error();
            if (err == ERROR_NOT_FOUND)
                return false;
            throw new IOException($"CredReadW failed for '{target}' with Win32 error {err}.");
        }

        try
        {
            var native = *(CREDENTIALW*)credPtr;
            var blob = native.CredentialBlobSize > 0 && native.CredentialBlob != nint.Zero
                ? new byte[native.CredentialBlobSize]
                : [];
            if (blob.Length > 0)
            {
                Marshal.Copy(native.CredentialBlob, blob, 0, blob.Length);
                CryptographicOperations.ZeroMemory(new Span<byte>((void*)native.CredentialBlob, blob.Length));
            }

            credential = new CredentialSessionCredential
            {
                TargetName = Marshal.PtrToStringUni(native.TargetName) ?? target,
                UserName = Marshal.PtrToStringUni(native.UserName),
                TargetAlias = Marshal.PtrToStringUni(native.TargetAlias),
                Comment = Marshal.PtrToStringUni(native.Comment),
                Persist = native.Persist,
                Blob = blob,
            };
            return true;
        }
        finally
        {
            CredFree(credPtr);
        }
    }

    public void WriteCredential(CredentialSessionCredential credential)
    {
        if (string.IsNullOrWhiteSpace(credential.TargetName))
            throw new ArgumentException("Credential target name is empty.", nameof(credential));
        if (credential.Blob.Length == 0 || credential.Blob.Length > CredentialSessionHelper.MaxCredentialBlobSize)
            throw new ArgumentException("Credential blob length is invalid.", nameof(credential));
        if (credential.Persist is < 1 or > 3)
            throw new ArgumentException($"Unsupported credential persistence: {credential.Persist}.", nameof(credential));

        nint targetPtr = nint.Zero;
        nint userNamePtr = nint.Zero;
        nint aliasPtr = nint.Zero;
        nint commentPtr = nint.Zero;
        try
        {
            targetPtr = Marshal.StringToHGlobalUni(credential.TargetName.Trim());
            if (!string.IsNullOrEmpty(credential.UserName))
                userNamePtr = Marshal.StringToHGlobalUni(credential.UserName);
            if (!string.IsNullOrEmpty(credential.TargetAlias))
                aliasPtr = Marshal.StringToHGlobalUni(credential.TargetAlias);
            if (!string.IsNullOrEmpty(credential.Comment))
                commentPtr = Marshal.StringToHGlobalUni(credential.Comment);

            fixed (byte* pBlob = credential.Blob)
            {
                var native = new CREDENTIALW
                {
                    Type = CRED_TYPE_GENERIC,
                    TargetName = targetPtr,
                    UserName = userNamePtr,
                    TargetAlias = aliasPtr,
                    Comment = commentPtr,
                    Persist = credential.Persist,
                    CredentialBlobSize = checked((uint)credential.Blob.Length),
                    CredentialBlob = (nint)pBlob,
                };

                if (!CredWriteW(ref native, 0))
                {
                    var err = Marshal.GetLastWin32Error();
                    throw new IOException($"CredWriteW failed for '{credential.TargetName}' with Win32 error {err}.");
                }
            }
        }
        finally
        {
            if (targetPtr != nint.Zero) Marshal.FreeHGlobal(targetPtr);
            if (userNamePtr != nint.Zero) Marshal.FreeHGlobal(userNamePtr);
            if (aliasPtr != nint.Zero) Marshal.FreeHGlobal(aliasPtr);
            if (commentPtr != nint.Zero) Marshal.FreeHGlobal(commentPtr);
        }
    }

    public void DeleteCredential(string target)
    {
        foreach (var candidate in CredentialSessionHelper.GetTargetCandidates(target))
        {
            if (!CredDeleteW(candidate, CRED_TYPE_GENERIC, 0))
            {
                var err = Marshal.GetLastWin32Error();
                if (err != ERROR_NOT_FOUND)
                    throw new IOException($"CredDeleteW failed for '{candidate}' with Win32 error {err}.");
            }
        }
    }
}
#else
internal sealed class UnsupportedCredentialSessionBackend : ICredentialSessionBackend
{
    public byte[] Protect(ReadOnlySpan<byte> plain) => throw new PlatformNotSupportedException();
    public byte[] Unprotect(ReadOnlySpan<byte> encrypted) => throw new PlatformNotSupportedException();
    public bool TryReadCredential(string target, out CredentialSessionCredential? credential) => throw new PlatformNotSupportedException();
    public IReadOnlyList<CredentialSessionCredential> ReadCredentials(string target) => throw new PlatformNotSupportedException();
    public void WriteCredential(CredentialSessionCredential credential) => throw new PlatformNotSupportedException();
    public void DeleteCredential(string target) => throw new PlatformNotSupportedException();
}
#endif
