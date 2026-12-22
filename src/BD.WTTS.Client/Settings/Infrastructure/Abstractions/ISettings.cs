using SJsonSerializer = System.Text.Json.JsonSerializer;
using JsonException = System.Text.Json.JsonException;
using Microsoft.Extensions.FileProviders;
using System.Text.Json;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Settings.Abstractions;

public interface ISettings
{
    private static readonly ConcurrentDictionary<Type, (Action<object, bool> Save, Action SaveAll)> registrations = new();

    protected static bool Register<TSettings>() where TSettings : class, ISettings<TSettings>, new()
        => registrations.TryAdd(typeof(TSettings), (
            static (options, notRead) => SettingsExtensions.TrySave_____((IOptionsMonitor<TSettings>)options, notRead),
            static () =>
            {
                var options = Ioc.Get_Nullable<IOptionsMonitor<TSettings>>();
                if (options != null)
                    SettingsExtensions.TrySave_____(options);
            }));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void TrySave(Type type, object optionsMonitor, bool notRead = false)
        => registrations[type].Save(optionsMonitor, notRead);

    static abstract string Name { get; }

    static abstract JsonSerializerContext JsonSerializerContext { get; }

    static abstract JsonTypeInfo JsonTypeInfo { get; }

    protected const string DirName = "Settings";

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool DirectoryExists(string? appDataDirectory = null)
    {
        var settingsDirPath = Path.Combine(appDataDirectory ?? IOPath.AppDataDirectory, DirName);
        if (!Directory.Exists(settingsDirPath))
        {
            Directory.CreateDirectory(settingsDirPath);
            return false;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SaveSettings(Action save)
    {
        try
        {
            save();
        }
        catch (Exception ex)
        {
            Startup.GlobalExceptionHandler.Handler(ex, nameof(SaveSettings));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static async Task SaveAllSettingsAsync()
    {
        try
        {
            await Parallel.ForEachAsync(registrations.Values, static (registration, _) =>
            {
                SaveSettings(registration.SaveAll);
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Startup.GlobalExceptionHandler.Handler(ex, nameof(SaveAllSettingsAsync));
        }
    }

    // Settings contexts provide source-generated enum converters in both JIT and AOT builds.
    static JsonSerializerOptions GetDefaultOptions() => new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        IgnoreReadOnlyFields = false,
        IgnoreReadOnlyProperties = true,
        IncludeFields = false,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static TSettings? Deserialize<TSettings>(string settingsFilePath) where TSettings : ISettings
    {
        using var readStream = new FileStream(
            settingsFilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete);
        return ReadEnvelope<TSettings>(readStream);
    }

    internal static TSettings? ReadEnvelope<TSettings>(Stream readStream) where TSettings : ISettings
    {
        // Read the named envelope without invoking reflection-based JSON metadata.
        using var document = JsonDocument.Parse(readStream);
        if (document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty(TSettings.Name, out var settingsElement) &&
            settingsElement.ValueKind == JsonValueKind.Object)
        {
            return SJsonSerializer.Deserialize(settingsElement, (JsonTypeInfo<TSettings>)TSettings.JsonTypeInfo);
        }
        return default;
    }
}

public interface ISettings<TSettings> : ISettings where TSettings : class, ISettings<TSettings>, new()
{
    static new abstract JsonTypeInfo<TSettings> JsonTypeInfo { get; }

    /// <summary>
    /// 从 UTF8 Json 流中反序列化实例
    /// </summary>
    /// <param name="utf8Json"></param>
    /// <returns></returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static TSettings Deserialize(Stream utf8Json)
        => SJsonSerializer.Deserialize(utf8Json, TSettings.JsonTypeInfo) ?? new();

    sealed class OptionsMonitor : IOptionsMonitor<TSettings>, IOptions<TSettings>
    {
        volatile TSettings settings;
        readonly string settingsFilePath;
        bool readFailed;
        internal bool Invalid { get; }
        readonly IObservable<TSettings> changes;

        public OptionsMonitor(string settingsFilePath, TSettings? settings = default)
        {
            this.settingsFilePath = settingsFilePath;
            var settingsDirPath = Path.GetDirectoryName(settingsFilePath);
            settingsDirPath.ThrowIsNull();
            if (settings == null)
            {
                try
                {
                    settings = SettingsFile<TSettings>.Load(settingsFilePath, out var invalid);
                    Invalid = invalid;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Never overwrite an inaccessible profile with startup defaults.
                    Log.Error(TSettings.Name, ex, "Could not open settings. Saving is disabled until a successful reload.");
                    Invalid = readFailed = true;
                    settings = new();
                }
            }
            this.settings = settings;
            var fileName = Path.GetFileName(settingsFilePath);
            // Each settings property subscribes separately. Read one snapshot per file notification.
            changes = Observable.Using(
                () => new PhysicalFileProvider(settingsDirPath),
                provider => Observable.Create<TSettings>(observer => ChangeToken.OnChange(
                    () => provider.Watch(fileName), () => Reload(observer))))
                .Publish().RefCount();
        }

        TSettings IOptionsMonitor<TSettings>.CurrentValue => settings;

        TSettings IOptions<TSettings>.Value => settings;

        TSettings IOptionsMonitor<TSettings>.Get(string? name) => settings;

        internal void Save(bool notRead)
        {
            lock (SettingsPropertyBase.GetSynchronizationRoot<TSettings>())
            {
                if (readFailed)
                    throw new IOException($"Cannot save {TSettings.Name} before the original settings can be read.");

                SettingsFile<TSettings>.Save(settingsFilePath, settings, notRead);
            }
        }

        void Reload(IObserver<TSettings> observer)
        {
            lock (SettingsPropertyBase.GetSynchronizationRoot<TSettings>())
            {
                TSettings? latest;
                try
                {
                    latest = ISettings.Deserialize<TSettings>(settingsFilePath);
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    // An external editor may still be updating the file.
                    return;
                }

                if (latest == null)
                    return;
                readFailed = false;
                // One replace can raise zero, one or several events. Compare values instead of counting events.
                if (SettingsFile<TSettings>.SameValues(latest, settings))
                    return;

                settings = latest;
                observer.OnNext(latest);
            }
        }

        IDisposable IOptionsMonitor<TSettings>.OnChange(Action<TSettings, string?> listener)
            => changes.Subscribe(value =>
            {
                try { listener(value, TSettings.Name); }
                catch (Exception ex) { Log.Error(TSettings.Name, ex, "Settings change listener failed."); }
            });
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool Load(bool directoryExists,
       out Action<IServiceCollection>? @delegate,
       string? appDataDirectory = null)
        => Load(directoryExists,
            out @delegate,
            out var _,
            appDataDirectory);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool Load(bool directoryExists,
        out Action<IServiceCollection>? @delegate,
        out IOptionsMonitor<TSettings>? options,
        string? appDataDirectory = null)
    {
        options = default;
        @delegate = default;

        if (!Register<TSettings>())
            return default;

        // directoryExists is a startup hint only. Another process can create the file at any time.
        var path = Path.Combine(appDataDirectory ?? IOPath.AppDataDirectory, DirName, TSettings.Name + FileEx.JSON);
        var monitor = new OptionsMonitor(path);
        @delegate = s =>
        {
            s.AddSingleton<IOptions<TSettings>>(_ => monitor);
            s.AddSingleton<IOptionsMonitor<TSettings>>(_ => monitor);
        };
        options = monitor;
        return monitor.Invalid;
    }
}

internal static class SettingsExtensions
{
    /// <summary>
    /// 将实例序列化为字符串
    /// </summary>
    /// <typeparam name="TSettings"></typeparam>
    /// <param name="settings"></param>
    /// <returns></returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string Serialize<TSettings>(this TSettings settings) where TSettings : ISettings
        => SJsonSerializer.Serialize(settings, typeof(TSettings), TSettings.JsonSerializerContext);

    /// <summary>
    /// 将实例序列化写入 UTF8 Json 流
    /// </summary>
    /// <typeparam name="TSettings"></typeparam>
    /// <param name="utf8Json"></param>
    /// <param name="settings"></param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Serialize<TSettings>(this TSettings settings, Stream utf8Json) where TSettings : ISettings
        => SJsonSerializer.Serialize(utf8Json, settings, typeof(TSettings), TSettings.JsonSerializerContext);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Save_____<TSettings>(this TSettings settings, Stream utf8Json) where TSettings : ISettings
    {
        utf8Json.Position = 0;
        utf8Json.Write("{\""u8);
        utf8Json.Write(Encoding.UTF8.GetBytes(TSettings.Name));
        utf8Json.Write("\":"u8);
        Serialize(settings, utf8Json);
        utf8Json.Write("}"u8);
        utf8Json.SetLength(utf8Json.Position);
        utf8Json.Flush();
    }

    internal static void TrySave_____<TSettings>(IOptionsMonitor<TSettings> optionsMonitor, bool notRead = false)
        where TSettings : class, ISettings<TSettings>, new()
        => ((ISettings<TSettings>.OptionsMonitor)optionsMonitor).Save(notRead);
}
