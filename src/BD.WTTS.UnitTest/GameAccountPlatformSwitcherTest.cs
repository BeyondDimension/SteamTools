using System.Text;
using System.Text.Json;
using BD.WTTS.Helpers;
using Newtonsoft.Json.Linq;

namespace BD.WTTS.UnitTest;

public sealed class GameAccountPlatformSwitcherTest
{
    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        IOPath.InitFileSystem(Path.GetTempPath, Path.GetTempPath);
    }

    static string GetPlatformsJsonPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "BD.WTTS.Client.Plugins.GameAccount", "UI", "Assets", "Platforms.json");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Could not locate GameAccount Platforms.json.");
    }

    [Test]
    public void PlatformsJson_Catalog_HasValidSchemaAndUpdatedEntries()
    {
        var json = File.ReadAllText(GetPlatformsJsonPath());
        using var doc = JsonDocument.Parse(json);
        Assert.That(doc.RootElement.ValueKind, Is.EqualTo(JsonValueKind.Array));

        var byName = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var name = item.GetProperty("FullName").GetString();
            Assert.That(name, Is.Not.Null.And.Not.Empty);
            byName[name!] = item;

            // Ensure legacy misspelled TcNo field names are never reintroduced.
            Assert.That(item.TryGetProperty("UniqueIdFile", out _), Is.False, $"{name} should use UniqueIdPath");
            Assert.That(item.TryGetProperty("PathListToClear", out _), Is.False, $"{name} should use ClearPaths");

            Assert.That(item.TryGetProperty("UniqueIdPath", out var uidPath) && !string.IsNullOrWhiteSpace(uidPath.GetString()), Is.True, $"{name} missing UniqueIdPath");
            Assert.That(item.TryGetProperty("ClearPaths", out var clearPaths) && clearPaths.GetArrayLength() > 0, Is.True, $"{name} missing ClearPaths");
            Assert.That(item.TryGetProperty("LoginFiles", out var loginFiles) && loginFiles.ValueKind == JsonValueKind.Object, Is.True, $"{name} missing LoginFiles");
            Assert.That(item.GetProperty("UniqueIdType").GetInt32(), Is.InRange(1, (int)UniqueIdType.DPAPI_JSON_SELECT));
        }

        Assert.That(byName.Keys, Does.Contain("Epic Games"));
        Assert.That(byName.Keys, Does.Contain("Epic Games (New)"));
        Assert.That(byName.Keys, Does.Contain("Ubisoft"));
        Assert.That(byName.Keys, Does.Contain("EA Desktop"));
        Assert.That(byName.Keys, Does.Contain("Riot Games"));
        Assert.That(byName.Keys, Does.Contain("Rockstar"));
        Assert.That(byName.Keys, Does.Contain("BattleNet"));
        Assert.That(byName.Keys, Does.Contain("GOG Galaxy"));
        Assert.That(byName.Keys, Does.Contain("Discord"));

        // Epic Games (Legacy) keeps the original "Epic Games" name so existing saved data stays attached.
        var epicLegacy = byName["Epic Games"];
        Assert.That(epicLegacy.GetProperty("UniqueIdType").GetInt32(), Is.EqualTo((int)UniqueIdType.REGKEY));
        Assert.That(epicLegacy.TryGetProperty("CredentialSession", out _), Is.False);

        // Epic Games (New) uses EGL v2 credential + DPAPI session.
        var epicV2 = byName["Epic Games (New)"];
        Assert.That(epicV2.GetProperty("UniqueIdType").GetInt32(), Is.EqualTo((int)UniqueIdType.DPAPI_JSON_SELECT));
        Assert.That(epicV2.GetProperty("CredentialSession").GetProperty("Target").GetString(), Is.EqualTo("LegacyGeneric:target=credentials.com.epicgames.eglv2.prod"));
        Assert.That(epicV2.GetProperty("ClearPaths").EnumerateArray().Select(static x => x.GetString()), Does.Contain("%LocalAppData%\\com.epicgames.eglv2\\EBWebView"));

        // Ubisoft
        var ubiLoginKeys = byName["Ubisoft"].GetProperty("LoginFiles").EnumerateObject().Select(static p => p.Name).ToArray();
        Assert.That(ubiLoginKeys, Does.Contain("%LocalAppData%\\Ubisoft Game Launcher\\ConnectSecureStorage.dat"));
        Assert.That(ubiLoginKeys, Does.Contain("%LocalAppData%\\Ubisoft Game Launcher\\user.vdat"));

        // EA Desktop
        var eaLoginKeys = byName["EA Desktop"].GetProperty("LoginFiles").EnumerateObject().Select(static p => p.Name).ToArray();
        Assert.That(eaLoginKeys, Does.Contain("%ProgramData%\\EA Desktop\\"));
        Assert.That(byName["EA Desktop"].GetProperty("RequiredLoginFiles").EnumerateArray().Select(static x => x.GetString()),
            Does.Contain("%LocalAppData%\\Electronic Arts\\EA Desktop\\cookie.ini"));

        // BattleNet
        var bnet = byName["BattleNet"];
        Assert.That(bnet.GetProperty("UniqueIdType").GetInt32(), Is.EqualTo((int)UniqueIdType.JSON_SELECT_FIRST));
        Assert.That(bnet.GetProperty("AddNewFilesToClear").EnumerateArray().Select(static x => x.GetString()),
            Does.Contain("%LocalAppData%\\Battle.net\\BrowserCaches\\common\\Network\\Cookies"));

        // Discord
        var discordLoginKeys = byName["Discord"].GetProperty("LoginFiles").EnumerateObject().Select(static p => p.Name).ToArray();
        Assert.That(discordLoginKeys, Does.Contain("%AppData%\\discord\\Network\\"));
    }

    [Test]
    public void RegexHelper_ExtractsCaptureGroupForUbisoftAndEaDesktop()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wtts-regex-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var ubiLog = Path.Combine(tempDir, "launcher_log.txt");
            File.WriteAllText(ubiLog, "User: 11111111-1111-1111-1111-111111111111\r\nother line\r\nUser: 22222222-2222-2222-2222-222222222222\r\n");
            var ubiId = RegexHelper.RegexSearchFileOrFolder(ubiLog, "(?s).*User:\\s+([0-9a-fA-F-]{36})");
            Assert.That(ubiId, Is.EqualTo("22222222-2222-2222-2222-222222222222"));

            var eaIni = Path.Combine(tempDir, "telemetry.ini");
            File.WriteAllText(eaIni, "accountId=abc12345\r\nother=ignored\r\n");
            var eaId = RegexHelper.RegexSearchFileOrFolder(eaIni, "=([^\\r\\n]*)");
            Assert.That(eaId, Is.EqualTo("abc12345"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void JTokenHelper_SaveAndReplaceJsonStringValue_RoundTripsCleanly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wtts-json-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var savedEmailPath = Path.Combine(tempDir, "email.json");
            JTokenHelper.SaveJsonFile(savedEmailPath, new JValue("user@example.com"));

            JToken? readBack = null;
            Assert.That(JTokenHelper.TryReadJsonFile(savedEmailPath, ref readBack), Is.True);
            Assert.That((string?)readBack, Is.EqualTo("user@example.com"));

            var bnetConfigPath = Path.Combine(tempDir, "Battle.net.config");
            File.WriteAllText(bnetConfigPath, "{\"Client\":{\"SavedAccountNames\":\"old@example.com,other@example.com\"}}");
            Assert.That(JTokenHelper.ReplaceVarInJsonFile(bnetConfigPath, "$.Client.SavedAccountNames", readBack), Is.True);

            JToken? updated = null;
            Assert.That(JTokenHelper.TryReadJsonFile(bnetConfigPath, ref updated), Is.True);
            Assert.That((string?)updated?.SelectToken("$.Client.SavedAccountNames"), Is.EqualTo("user@example.com"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void CredentialSessionHelper_TargetMatchingAndCandidates_HandleLegacyGenericAlias()
    {
        const string legacyTarget = "LegacyGeneric:target=credentials.com.epicgames.eglv2.prod";
        const string rawTarget = "credentials.com.epicgames.eglv2.prod";

        Assert.That(CredentialSessionHelper.GetTargetCandidates(legacyTarget), Is.EqualTo(new[] { legacyTarget, rawTarget }));
        Assert.That(CredentialSessionHelper.GetTargetCandidates(rawTarget), Is.EqualTo(new[] { rawTarget, legacyTarget }));
        Assert.That(CredentialSessionHelper.TargetMatches(legacyTarget, rawTarget), Is.True);
        Assert.That(CredentialSessionHelper.TargetMatches(legacyTarget, legacyTarget), Is.True);
        Assert.That(CredentialSessionHelper.TargetMatches(legacyTarget, "credentials.other.target"), Is.False);
    }

    [Test]
    public void CredentialSessionHelper_SaveSwitchClearAndRollback_WorkEndToEnd()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wtts-cred-{Guid.NewGuid():N}");
        var authDir = Path.Combine(tempDir, "auth");
        var webViewDir = Path.Combine(tempDir, "EBWebView");
        var cacheA = Path.Combine(tempDir, "cache", "AccountA");
        var cacheB = Path.Combine(tempDir, "cache", "AccountB");
        Directory.CreateDirectory(authDir);
        Directory.CreateDirectory(webViewDir);

        var backend = new FakeCredentialSessionBackend();
        const string target = "LegacyGeneric:target=credentials.com.epicgames.eglv2.prod";

        var platform = CreateCredentialSessionPlatform(authDir, webViewDir, target);

        try
        {
            // Seed Account A live session
            File.WriteAllBytes(Path.Combine(authDir, "access-token-prod.dpapi"),
                backend.Protect(Encoding.UTF8.GetBytes("{\"account_id\":\"acct-aaa\"}")));
            File.WriteAllText(Path.Combine(authDir, "auth.json"), "{\"prod\":{\"account_info\":{\"display_name\":\"Alpha\"}}}");
            backend.WriteCredential(new CredentialSessionCredential
            {
                TargetName = target,
                UserName = "alpha",
                Persist = 2,
                Blob = Encoding.UTF8.GetBytes("secret-a"),
            });

            Assert.That(CredentialSessionHelper.ReadProtectedUniqueId(platform, backend), Is.EqualTo("acct-aaa"));
            Assert.That(CredentialSessionHelper.TrySaveSession(platform, cacheA, "acct-aaa", backend), Is.True);

            // Seed Account B live session
            File.WriteAllBytes(Path.Combine(authDir, "access-token-prod.dpapi"),
                backend.Protect(Encoding.UTF8.GetBytes("{\"account_id\":\"acct-bbb\"}")));
            File.WriteAllText(Path.Combine(authDir, "auth.json"), "{\"prod\":{\"account_info\":{\"display_name\":\"Beta\"}}}");
            File.WriteAllText(Path.Combine(webViewDir, "cookies.tmp"), "stale");
            backend.WriteCredential(new CredentialSessionCredential
            {
                TargetName = target,
                UserName = "beta",
                Persist = 2,
                Blob = Encoding.UTF8.GetBytes("secret-b"),
            });
            Assert.That(CredentialSessionHelper.TrySaveSession(platform, cacheB, "acct-bbb", backend), Is.True);

            // Reject wrong account ID on load
            Assert.That(CredentialSessionHelper.TryLoadValidatedSnapshot(platform, cacheA, "acct-bbb", out _, backend), Is.False);

            // Switch from B -> A
            Assert.That(CredentialSessionHelper.TryLoadValidatedSnapshot(platform, cacheA, "acct-aaa", out var snapA, backend), Is.True);
            Assert.That(snapA, Is.Not.Null);
            Assert.That(CredentialSessionHelper.TryApplySession(platform, snapA, backend), Is.True);
            CredentialSessionHelper.WipeSnapshot(snapA);

            Assert.That(CredentialSessionHelper.ReadProtectedUniqueId(platform, backend), Is.EqualTo("acct-aaa"));
            Assert.That(backend.TryReadCredential(target, out var activeCred), Is.True);
            Assert.That(Encoding.UTF8.GetString(activeCred!.Blob), Is.EqualTo("secret-a"));
            Assert.That(Directory.Exists(webViewDir), Is.False, "EBWebView should be cleared on switch");

            // Rollback check: fail WriteCredential when switching A -> B and verify A remains intact
            Assert.That(CredentialSessionHelper.TryLoadValidatedSnapshot(platform, cacheB, "acct-bbb", out var snapB, backend), Is.True);
            backend.FailNextWrite = true;
            Assert.That(CredentialSessionHelper.TryApplySession(platform, snapB, backend), Is.False);
            CredentialSessionHelper.WipeSnapshot(snapB);

            Assert.That(CredentialSessionHelper.ReadProtectedUniqueId(platform, backend), Is.EqualTo("acct-aaa"));
            Assert.That(backend.TryReadCredential(target, out var rolledBackCred), Is.True);
            Assert.That(Encoding.UTF8.GetString(rolledBackCred!.Blob), Is.EqualTo("secret-a"));

            // Clear live session (Add New)
            Assert.That(CredentialSessionHelper.TryApplySession(platform, targetSnapshot: null, backend), Is.True);
            Assert.That(Directory.GetFiles(authDir), Is.Empty);
            Assert.That(backend.TryReadCredential(target, out _), Is.False);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

#if WINDOWS
    [Test]
    public void WindowsDpapiBackend_ProtectAndUnprotect_RoundTrips()
    {
        var payload = Encoding.UTF8.GetBytes("{\"account_id\":\"epic-live-dpapi-test\"}");
        var protectedBytes = CredentialSessionHelper.DefaultBackend.Protect(payload);
        Assert.That(protectedBytes, Is.Not.Empty);
        Assert.That(protectedBytes, Is.Not.EqualTo(payload));

        var unprotected = CredentialSessionHelper.DefaultBackend.Unprotect(protectedBytes);
        Assert.That(unprotected, Is.EqualTo(payload));
    }

    [Test]
    public void AccountShortcutTarget_UnifiesOnSppProtocolWithDirectFallback()
    {
        const string processPath = @"D:\Steam++\Steam++.exe";
        const string aliasPath = @"C:\Users\Test\AppData\Local\Microsoft\WindowsApps\PkgFamily\Steam++.exe";
        const string explorerPath = @"C:\Windows\explorer.exe";

        // Store (MSIX) primary: unified spp:// via explorer.exe (triggers AppX protocol activation)
        var (storeTarget, storeArgs) = PlatformAccount.ResolveAccountShortcutTarget(
            "steam user", processPath, isRunningAsUwp: true, aliasPath, explorerPath);
        Assert.That(storeTarget, Is.EqualTo(explorerPath));
        Assert.That(storeArgs, Does.StartWith("\"spp://args/").And.EndWith("\""));
        Assert.That(
            Startup.GetArgsByCustomUrlScheme(storeArgs.Trim('"')),
            Is.EqualTo(new[] { "-clt", "steam", "-account", "steam user" }));

        // Non-Store desktop primary: also unified spp:// via explorer.exe
        var (desktopTarget, desktopArgs) = PlatformAccount.ResolveAccountShortcutTarget(
            "steam_user", processPath, isRunningAsUwp: false, appExecutionAliasPath: null, explorerPath);
        Assert.That(desktopTarget, Is.EqualTo(explorerPath));
        Assert.That(desktopArgs, Does.StartWith("\"spp://args/").And.EndWith("\""));
        Assert.That(
            Startup.GetArgsByCustomUrlScheme(desktopArgs.Trim('"')),
            Is.EqualTo(new[] { "-clt", "steam", "-account", "steam_user" }));

        // Non-Store fallback when spp:// is hijacked by Store MSIX (canUseCustomUrlScheme = false)
        var (hijackedDesktopTarget, hijackedDesktopArgs) = PlatformAccount.ResolveAccountShortcutTarget(
            "steam_user", processPath, isRunningAsUwp: false, appExecutionAliasPath: null, explorerPath, canUseCustomUrlScheme: false);
        Assert.That(hijackedDesktopTarget, Is.EqualTo(processPath));
        Assert.That(hijackedDesktopArgs, Is.EqualTo("-clt steam -account steam_user"));

        // Store fallback when spp:// is hijacked by another Win32 exe: direct AppExecutionAlias + CLI args
        var (storeFallbackTarget, storeFallbackArgs) = PlatformAccount.ResolveAccountShortcutTarget(
            "steam_user", processPath, isRunningAsUwp: true, aliasPath, explorerPath, canUseCustomUrlScheme: false);
        Assert.That(storeFallbackTarget, Is.EqualTo(aliasPath));
        Assert.That(storeFallbackArgs, Is.EqualTo("-clt steam -account steam_user"));

        // Non-Store fallback when explorer.exe is unavailable: direct exe + CLI args
        var (desktopFallbackTarget, desktopFallbackArgs) = PlatformAccount.ResolveAccountShortcutTarget(
            "steam_user", processPath, isRunningAsUwp: false, appExecutionAliasPath: null, explorerPath: null);
        Assert.That(desktopFallbackTarget, Is.EqualTo(processPath));
        Assert.That(desktopFallbackArgs, Is.EqualTo("-clt steam -account steam_user"));
    }

    [Test]
    public void CanCustomUrlSchemeActivateCurrentApp_DetectsStoreAndDesktopOwnership()
    {
        const string desktopExe = @"D:\Steam++\Steam++.exe";
        const string storeExe = @"C:\Program Files\WindowsApps\App\Steam++.exe";
        const string storeAlias = @"C:\Users\Test\AppData\Local\Microsoft\WindowsApps\Pkg\Steam++.exe";

        // Store app when AppX handles spp:// (AssocQueryString returns null)
        Assert.That(
            BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.CanCustomUrlSchemeActivateCurrentApp(
                isRunningAsUwp: true, storeExe, storeAlias, resolvedProtocolExecutable: null),
            Is.True);

        // Store app when another Win32 exe overrides spp://
        Assert.That(
            BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.CanCustomUrlSchemeActivateCurrentApp(
                isRunningAsUwp: true, storeExe, storeAlias, resolvedProtocolExecutable: desktopExe),
            Is.False);

        // Desktop app when HKCU\Software\Classes\spp routes to this exact desktop exe
        Assert.That(
            BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.CanCustomUrlSchemeActivateCurrentApp(
                isRunningAsUwp: false, desktopExe, appExecutionAliasPath: null, resolvedProtocolExecutable: desktopExe),
            Is.True);

        // Desktop app when Store MSIX hijacks spp:// (AssocQueryString returns null)
        Assert.That(
            BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.CanCustomUrlSchemeActivateCurrentApp(
                isRunningAsUwp: false, desktopExe, appExecutionAliasPath: null, resolvedProtocolExecutable: null),
            Is.False);

        // Smoke test live shlwapi.dll AssocQueryStringW P/Invoke (must not throw)
        Assert.DoesNotThrow(() => BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.QueryProtocolExecutable());
    }

    [Test]
    public void CustomUrlSchemeArgs_ParsesAllSppSchemes()
    {
        Assert.That(
            Startup.GetArgsByCustomUrlScheme("spp://args/-clt+steam+-account+legacy_user"),
            Is.EqualTo(new[] { "-clt", "steam", "-account", "legacy_user" }));

        Assert.That(
            Startup.GetArgsByCustomUrlScheme("SPP://args/-clt%20steam%20-account%20%22my%20user%22/"),
            Is.EqualTo(new[] { "-clt", "steam", "-account", "my user" }));

        Assert.That(
            Startup.GetArgsByCustomUrlScheme("spp://args/-clt%20steam%20-account%20plus%2Buser"),
            Is.EqualTo(new[] { "-clt", "steam", "-account", "plus+user" }));

        Assert.That(
            Startup.GetArgsByCustomUrlScheme("spp://steam/switchaccount/my%20account/"),
            Is.EqualTo(new[] { "-clt", "steam", "-account", "my account" }));

        Assert.That(
            Startup.GetArgsByCustomUrlScheme("spp://steam/fakeapp/730"),
            Is.EqualTo(new[] { "-clt", "app", "-id", "730" }));

        Assert.That(
            Startup.GetArgsByCustomUrlScheme("spp://steam/achievement/730/"),
            Is.EqualTo(new[] { "-clt", "app", "-id", "730", "-achievement" }));

        Assert.That(
            Startup.GetArgsByCustomUrlScheme("spp://steam/cloudmanager/730"),
            Is.EqualTo(new[] { "-clt", "app", "-id", "730", "-cloudmanager" }));

        Assert.That(Startup.GetArgsByCustomUrlScheme("spp://login/token123"), Is.Null);
        Assert.That(Startup.IsMainProcessProtocolUrl("spp://login/token123"), Is.True);
        Assert.That(Startup.IsMainProcessProtocolUrl("SPP://LOGIN/token123"), Is.True);
        Assert.That(Startup.IsMainProcessProtocolUrl("spp://args/-clt%20steam"), Is.False);
    }

    [Test]
    public void ExtractExecutableFromShellCommand_HandlesQuotedAndUnquotedCommands()
    {
        Assert.That(
            BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.ExtractExecutableFromShellCommand("\"C:\\Program Files\\Steam++\\Steam++.exe\" \"%1\""),
            Is.EqualTo(@"C:\Program Files\Steam++\Steam++.exe"));
        Assert.That(
            BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.ExtractExecutableFromShellCommand(@"D:\Steam++\Steam++.exe %1"),
            Is.EqualTo(@"D:\Steam++\Steam++.exe"));
        Assert.That(
            BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.ExtractExecutableFromShellCommand(null),
            Is.Null);
    }

    [Test]
    public void SanitizeShortcutFileName_RemovesInvalidCharacters()
    {
        Assert.That(PlatformAccount.SanitizeShortcutFileName("User:Name/Test*?. "), Is.EqualTo("User_Name_Test__"));
        Assert.That(PlatformAccount.SanitizeShortcutFileName("   "), Is.EqualTo("SteamAccount"));
    }

    [Test]
    public void WindowsCreateShortcut_CreatesWorkingLnkAndUrlShortcuts()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wtts-shortcut-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var lnkPath = Path.Combine(tempDir, "Test🎮Account.lnk");
            BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.CreateShortcut(
                lnkPath,
                explorerPath,
                "\"spp://args/-clt%20steam%20-account%20demo\"",
                description: "Steam Account");
            Assert.That(File.Exists(lnkPath), Is.True);
            Assert.That(new FileInfo(lnkPath).Length, Is.GreaterThan(0));

            var urlPath = Path.Combine(tempDir, "TestAccount.url");
            BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.CreateShortcut(
                urlPath,
                "spp://args/-clt%20steam%20-account%20demo",
                iconLocation: explorerPath);
            Assert.That(File.Exists(urlPath), Is.True);
            var urlText = File.ReadAllText(urlPath);
            Assert.That(urlText, Does.Contain("[InternetShortcut]"));
            Assert.That(urlText, Does.Contain("URL=spp://args/-clt%20steam%20-account%20demo"));
            Assert.That(urlText, Does.Contain("IconFile=" + explorerPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
#endif

    static PlatformAccount CreateCredentialSessionPlatform(string authDir, string webViewDir, string target)
    {
        // Avoid PlatformAccount(ThirdpartyPlatform) constructor which resolves DI services;
        // populate only the plain data properties used by CredentialSessionHelper.
        var platform = (PlatformAccount)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(PlatformAccount));
        platform.FullName = "Epic Games";
        platform.LoginFiles = new Dictionary<string, string> { [authDir] = "auth" };
        platform.ClearPaths = [authDir, webViewDir];
        platform.UniqueIdPath = $"JSON_SELECT::{Path.Combine(authDir, "access-token-prod.dpapi")}::account_id";
        platform.UniqueIdType = UniqueIdType.DPAPI_JSON_SELECT;
        platform.CredentialSession = new CredentialSessionSettings
        {
            Target = target,
            SnapshotFile = "epic-new-launcher-session.dpapi",
            JsonFiles = ["auth.json"],
            RecoveryCopies = 3,
        };
        return platform;
    }

    sealed class FakeCredentialSessionBackend : ICredentialSessionBackend
    {
        readonly Dictionary<string, CredentialSessionCredential> store = new(StringComparer.OrdinalIgnoreCase);

        public bool FailNextWrite { get; set; }

        public byte[] Protect(ReadOnlySpan<byte> plain)
        {
            var output = new byte[plain.Length];
            for (var i = 0; i < plain.Length; i++)
                output[i] = (byte)(plain[i] ^ 0x5A);
            return output;
        }

        public byte[] Unprotect(ReadOnlySpan<byte> encrypted) => Protect(encrypted);

        public bool TryReadCredential(string target, out CredentialSessionCredential? credential)
        {
            foreach (var candidate in CredentialSessionHelper.GetTargetCandidates(target))
            {
                if (store.TryGetValue(candidate, out var found))
                {
                    credential = Clone(found);
                    return true;
                }
            }
            credential = null;
            return false;
        }

        public IReadOnlyList<CredentialSessionCredential> ReadCredentials(string target)
        {
            var list = new List<CredentialSessionCredential>();
            foreach (var candidate in CredentialSessionHelper.GetTargetCandidates(target))
            {
                if (store.TryGetValue(candidate, out var found))
                    list.Add(Clone(found));
            }
            return list;
        }

        public void WriteCredential(CredentialSessionCredential credential)
        {
            if (FailNextWrite)
            {
                FailNextWrite = false;
                throw new IOException("Simulated CredWriteW failure.");
            }
            store[credential.TargetName] = Clone(credential);
        }

        public void DeleteCredential(string target)
        {
            foreach (var candidate in CredentialSessionHelper.GetTargetCandidates(target))
                store.Remove(candidate);
        }

        static CredentialSessionCredential Clone(CredentialSessionCredential c) => new()
        {
            TargetName = c.TargetName,
            UserName = c.UserName,
            TargetAlias = c.TargetAlias,
            Comment = c.Comment,
            Persist = c.Persist,
            Blob = (byte[])c.Blob.Clone(),
        };
    }
}
