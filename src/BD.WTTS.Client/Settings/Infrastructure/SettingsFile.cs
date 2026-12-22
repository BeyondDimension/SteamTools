using JsonException = System.Text.Json.JsonException;

namespace BD.WTTS.Settings.Abstractions;

/// <summary>Shared by the host and plugins, including out-of-process plugins.</summary>
internal static class SettingsFile<T> where T : class, ISettings<T>, new()
{
    const string SaveBackup = ".save.bak";
    const string LegacyBackup = ".bak";
    const string InvalidBackup = ".load.bak";

    internal static T Load(string path, out bool invalid)
    {
        invalid = false;
        var (current, _) = Read(path);
        if (current != null)
            return current;

        // A different process may have initialized or repaired the file during startup.
        using var writer = new WriterLock(path);
        var (latest, exists) = Read(path);
        if (latest != null)
            return latest;

        invalid = exists;
        foreach (var suffix in new[] { SaveBackup, LegacyBackup })
        {
            using var backup = OpenRead(path + suffix);
            if (backup == null)
                continue;

            invalid = true;
            var saved = ReadEnvelope(backup);
            if (saved == null)
                continue;

            // Restore exactly the bytes we validated, including fields introduced by newer clients.
            backup.Position = 0;
            Commit(path, backup.CopyTo, exists, validPrevious: false);
            invalid = false;
            Log.Warn(T.Name, "Recovered settings from {BackupFile}.", T.Name + ".json" + suffix);
            return saved;
        }

        var defaults = new T();
        Commit(path, defaults.Save_____, exists, validPrevious: false);
        return defaults;
    }

    internal static void Save(string path, T settings, bool skipComparison)
    {
        using var writer = new WriterLock(path);
        var (current, exists) = Read(path);
        if (!skipComparison && current != null && SameValues(settings, current))
            return;

        Commit(path, settings.Save_____, exists, validPrevious: current != null);
    }

    internal static bool SameValues(T left, T right)
        => Serializable.SMP2(left).AsSpan().SequenceEqual(Serializable.SMP2(right));

    static (T? Value, bool Exists) Read(string path)
    {
        using var file = OpenRead(path);
        return file == null ? (null, false) : (ReadEnvelope(file), true);
    }

    static FileStream? OpenRead(string path)
    {
        try
        {
            return Retry(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    static T? ReadEnvelope(Stream stream)
    {
        // Sharing violations and permission errors must never trigger corruption recovery.
        try { return ISettings.ReadEnvelope<T>(stream); }
        catch (JsonException) { return null; }
    }

    // The host and plugin processes can share a profile. Wait for the writer instead
    // of racing to create a lock file between two consecutive auto-saves.
    readonly struct WriterLock : IDisposable
    {
        readonly Mutex mutex;

        internal WriterLock(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            mutex = new Mutex(false, $"SteamTools.Settings.{T.Name}",
                new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(2)))
                    throw new IOException($"Timed out waiting to save {T.Name}.");
            }
            catch (AbandonedMutexException)
            {
                // We now own the mutex. Re-read the primary before touching either backup.
            }
            catch
            {
                mutex.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    static void Commit(string path, Action<Stream> write, bool exists, bool validPrevious)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        var previous = temp + ".previous";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            // Use a private backup target. A locked .bak must never cause an in-place write.
            Retry(() =>
            {
                if (exists)
                    File.Replace(temp, path, previous);
                else
                    File.Move(temp, path);
            });
        }
        finally
        {
            DeleteTemporary(temp);
        }

        if (!exists)
            return;

        var backup = path + (validPrevious ? SaveBackup : InvalidBackup);
        try
        {
            if (validPrevious || new FileInfo(previous).Length != 0)
                Retry(() => File.Move(previous, backup, overwrite: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn(T.Name, ex, "Settings saved, but the previous backup could not be updated.");
        }
        finally
        {
            DeleteTemporary(previous);
        }
    }

    static void DeleteTemporary(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn(T.Name, ex, "Could not clean up a temporary settings file.");
        }
    }

    static void Retry(Action operation)
        => Retry(() => { operation(); return true; });

    static TResult Retry<TResult>(Func<TResult> operation)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return operation(); }
            catch (Exception ex) when (attempt < 4 &&
                ex is IOException or UnauthorizedAccessException &&
                ex is not (FileNotFoundException or DirectoryNotFoundException))
            {
                Thread.Sleep(10 << attempt);
            }
        }
    }
}
