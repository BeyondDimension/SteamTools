using System.Runtime.InteropServices;
using SAM.API.Interfaces;
using SAM.API.Wrappers;

namespace BD.WTTS.UnitTest;

/// <summary>Exercise the real managed wrappers with in-process callbacks, without loading Steam.</summary>
[NonParallelizable]
public sealed unsafe class SteamInventoryInteropTest
{
    [Test]
    public void InventoryLookupsKeepDistinctResultsAndUtf8Paths()
    {
        WithLocalInterfaces((apps, data) =>
        {
            Assert.That(apps.IsSubscribedApp(3), Is.True);
            Assert.That(apps.IsSubscribedApp(2), Is.False);
            Assert.That(apps.IsAppInstalled(3), Is.False);
            Assert.That(apps.IsAppInstalled(14), Is.True);
            Assert.That(apps.GetAppInstallDir(14), Is.EqualTo(@"X:\模拟\游戏"));
            Assert.That(apps.GetAppInstallDir(3), Is.Empty);
            Assert.That(data.GetAppData(1, "type"), Is.EqualTo("game"));
            Assert.That(data.GetAppData(2, "type"), Is.EqualTo("Game"));
            Assert.That(data.GetAppData(3, "type"), Is.EqualTo("DLC"));
            Assert.That(data.GetAppData(4, "type"), Is.Null);
            Assert.That(data.GetAppData(5, "type"), Is.Empty);
            Assert.That(data.GetAppData(6, "type"), Is.EqualTo("game demo"));
            Assert.That(data.GetAppData(7, "开发者"), Is.EqualTo("工作室"));
            Assert.That(data.GetAppData(7, "missing"), Is.Null);
            Assert.That(data.GetAppData(8, "long"), Is.EqualTo(new string('x', 1023)));
            Assert.That(data.GetAppData(9, "type"), Is.EqualTo("game"));
        });
    }

    [Test]
    public void LanguageDlcAndSubscriptionQueriesUseTheOriginalInterfaces()
    {
        WithLocalInterfaces((apps, _) =>
        {
            Assert.That(apps.GetCurrentGameLanguage(), Is.EqualTo("schinese"));
            Assert.That(apps.GetAvailableGameLanguages(), Is.EqualTo("english,schinese"));
            Assert.That(apps.IsDlcInstalled(7), Is.True);
            Assert.That(apps.IsDlcInstalled(9), Is.False);
            Assert.That(apps.IsSubscribedFromFamilySharing(), Is.True);
            Assert.That(apps.IsSubscribedFromFreeWeekend(), Is.False);
        });
    }

    [Test]
    public void InventoryQueriesAvoidAllocatingArgumentArraysPerGame()
    {
        WithLocalInterfaces((apps, data) =>
        {
            const int count = 50000;
            int Read(int limit)
            {
                int score = 0;
                for (uint id = 1; id <= limit; id++)
                {
                    if (apps.IsSubscribedApp(id))
                        score++;
                    if (apps.IsAppInstalled(id))
                        score++;
                    if (data.GetAppData(id + 20, "type") == "game")
                        score++;
                }
                return score;
            }

            Read(1024);
            long before = GC.GetAllocatedBytesForCurrentThread();
            var result = Read(count);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            TestContext.Progress.WriteLine($"Inventory interop for {count:N0} games allocated {allocated:N0} bytes.");
            Assert.That(result, Is.EqualTo((count / 2) + (count / 7) + count));
            Assert.That(allocated, Is.LessThan(512 * 1024));
        });
    }

    // The two addresses point to stack-local test objects. Never publish a wrapper
    // beyond the callback or let an exception cross an unmanaged callback boundary.
    static void WithLocalInterfaces(Action<SteamApps008, SteamApps001> verify)
    {
        if (IntPtr.Size != 8)
            Assert.Ignore("The test callbacks use the platform's 64-bit calling convention.");

        var status = new ISteamApps008
        {
            IsSubscribedApp = (nint)(delegate* unmanaged<nint, uint, byte>)&Owned,
            IsAppInstalled = (nint)(delegate* unmanaged<nint, uint, byte>)&Installed,
            GetAppInstallDir = (nint)(delegate* unmanaged<nint, uint, byte*, uint, nint>)&Folder,
            IsDlcInstalled = (nint)(delegate* unmanaged<nint, uint, byte>)&Dlc,
            GetCurrentGameLanguage = (nint)(delegate* unmanaged<nint*, nint>)&CurrentLanguage,
            GetAvailableGameLanguages = (nint)(delegate* unmanaged<nint*, nint>)&AvailableLanguages,
            IsSubscribedFromFamilySharing = (nint)(delegate* unmanaged<nint, byte>)&Family,
            IsSubscribedFromFreeWeekend = (nint)(delegate* unmanaged<nint, byte>)&Weekend,
        };
        var lookup = new ISteamApps001
        {
            GetAppData = (nint)(delegate* unmanaged<nint, uint, byte*, byte*, int, int>)&Lookup,
        };
        fixed (byte* current = "schinese\0"u8, available = "english,schinese\0"u8)
        {
            nint* services = stackalloc nint[] { (nint)(&status), (nint)current, (nint)available };
            nint properties = (nint)(&lookup);
            var apps = new SteamApps008();
            var data = new SteamApps001();
            apps.SetupFunctions((nint)services);
            data.SetupFunctions((nint)(&properties));
            verify(apps, data);
        }
    }

    [UnmanagedCallersOnly]
    static byte Owned(nint self, uint id) => (byte)(id % 2);

    [UnmanagedCallersOnly]
    static byte Installed(nint self, uint id) => (byte)(id % 7 == 0 ? 1 : 0);

    [UnmanagedCallersOnly]
    static byte Dlc(nint self, uint id) => (byte)(id == 7 ? 1 : 0);

    [UnmanagedCallersOnly]
    static nint CurrentLanguage(nint* self) => self[1];

    [UnmanagedCallersOnly]
    static nint AvailableLanguages(nint* self) => self[2];

    [UnmanagedCallersOnly]
    static byte Family(nint self) => 1;

    [UnmanagedCallersOnly]
    static byte Weekend(nint self) => 0;

    [UnmanagedCallersOnly]
    static nint Folder(nint self, uint id, byte* buffer, uint capacity)
    {
        var text = "X:\\模拟\\游戏\0"u8;
        if (id != 14 || buffer == null || capacity < text.Length)
            return 0;
        text.CopyTo(new Span<byte>(buffer, text.Length));
        return text.Length - 1;
    }

    [UnmanagedCallersOnly]
    static int Lookup(nint self, uint id, byte* key, byte* buffer, int capacity)
    {
        if (key == null || buffer == null || capacity != 1024)
            return 0;
        var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(key);
        var output = new Span<byte>(buffer, capacity);
        if (name.SequenceEqual("long"u8))
        {
            output[..^1].Fill((byte)'x');
            output[^1] = 0;
            return capacity;
        }
        ReadOnlySpan<byte> value;
        if (name.SequenceEqual("开发者"u8))
            value = "工作室\0"u8;
        else if (name.SequenceEqual("type"u8))
        {
            if (id == 4)
                return 0;
            value = id switch
            {
                2 => "Game\0"u8,
                3 => "DLC\0"u8,
                5 => "\0"u8,
                6 => "game demo\0"u8,
                _ => "game\0"u8,
            };
        }
        else
            return 0;

        value.CopyTo(output);
        return value.Length;
    }
}
