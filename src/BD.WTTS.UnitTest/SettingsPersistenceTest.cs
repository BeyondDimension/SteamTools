using BD.WTTS.Settings;
using BD.WTTS.Settings.Abstractions;
using Microsoft.Extensions.Options;

namespace BD.WTTS.UnitTest;

public sealed class SettingsPersistenceTest
{
    const string Previous = """{"UISettings":{"Language":"en"}}""";
    const string Current = """{"UISettings":{"Language":"zh-Hans","FutureSetting":[1,2]}}""";
    DirectoryInfo directory = null!;
    string path = null!;
    string Backup => path + ".save.bak";

    [SetUp]
    public void SetUp()
    {
        directory = Directory.CreateTempSubdirectory();
        path = Path.Combine(directory.FullName, "UISettings.json");
    }

    [TearDown]
    public void TearDown() => directory.Delete(recursive: true);

    [Test]
    public void FailedSerializationPreservesBothFiles()
    {
        File.WriteAllText(path, Current);
        File.WriteAllText(Backup, Previous);
        IOptionsMonitor<UISettings_> monitor = new ISettings<UISettings_>.OptionsMonitor(path);
        monitor.CurrentValue.WindowBackgroundOpacity = double.NaN;
        Assert.Catch<ArgumentException>(() => SettingsExtensions.TrySave_____(monitor, true));
        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(path), Is.EqualTo(Current));
            Assert.That(File.ReadAllText(Backup), Is.EqualTo(Previous));
            Assert.That(directory.GetFiles(), Has.Length.EqualTo(2));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("{")]
    [TestCase("null")]
    [TestCase("[]")]
    [TestCase("""{"GeneralSettings":{}}""")]
    [TestCase("""{"UISettings":null}""")]
    [TestCase("""{"UISettings":{"GameListGridSize":"bad"}}""")]
    public void MissingOrInvalidPrimaryRecoversWithoutRotatingBrokenData(string? content)
    {
        if (content != null)
            File.WriteAllText(path, content);
        File.WriteAllText(Backup, Current);
        File.WriteAllText(path + ".bak", Previous);
        var settings = SettingsFile<UISettings_>.Load(path, out var invalid);
        Assert.Multiple(() =>
        {
            Assert.That(invalid, Is.False);
            Assert.That(settings.Language, Is.EqualTo("zh-Hans"));
            Assert.That(ISettings.Deserialize<UISettings_>(path)?.Language, Is.EqualTo("zh-Hans"));
            Assert.That(File.ReadAllText(path), Is.EqualTo(Current));
            Assert.That(File.ReadAllText(Backup), Is.EqualTo(Current));
            Assert.That(File.ReadAllText(path + ".bak"), Is.EqualTo(Previous));
            if (!string.IsNullOrEmpty(content))
                Assert.That(File.ReadAllText(path + ".load.bak"), Is.EqualTo(content));
        });
    }

    [Test]
    public void LegacyBackupIsUsedWhenNewBackupCannotBeDeserialized()
    {
        File.WriteAllText(path, "{");
        File.WriteAllText(Backup, """{"UISettings":{"Theme":"not-a-theme"}}""");
        File.WriteAllText(path + ".bak", Previous);
        var settings = SettingsFile<UISettings_>.Load(path, out var invalid);
        Assert.That(invalid, Is.False);
        Assert.That(settings.Language, Is.EqualTo("en"));
        Assert.That(ISettings.Deserialize<UISettings_>(path)?.Language, Is.EqualTo("en"));
    }

    [Test]
    public void UnrecoverableFileIsQuarantinedAndDefaultsStillWork()
    {
        File.WriteAllText(path, "{");
        var settings = SettingsFile<UISettings_>.Load(path, out var invalid);
        Assert.That(invalid, Is.True);
        Assert.That(File.ReadAllText(path + ".load.bak"), Is.EqualTo("{"));
        Assert.That(ISettings.Deserialize<UISettings_>(path), Is.Not.Null);
        settings.Language = "ja";
        SettingsFile<UISettings_>.Save(path, settings, skipComparison: true);
        Assert.That(ISettings.Deserialize<UISettings_>(path)?.Language, Is.EqualTo("ja"));
        Assert.That(File.ReadAllText(path + ".load.bak"), Is.EqualTo("{"));
    }

    [Test]
    public void DamagedPrimaryNeverBecomesTheLastGoodBackup()
    {
        File.WriteAllText(path, "{");
        File.WriteAllText(Backup, Previous);
        SettingsFile<UISettings_>.Save(path, new() { Language = "ja" }, skipComparison: true);
        Assert.That(File.ReadAllText(Backup), Is.EqualTo(Previous));
        Assert.That(ISettings.Deserialize<UISettings_>(path)?.Language, Is.EqualTo("ja"));
        Assert.That(File.ReadAllText(path + ".load.bak"), Is.EqualTo("{"));
    }

    [Test]
    public void PluginSettingsUseTheirOwnDirectoryAndKeepTheLastDistinctSave()
    {
        var plugin = Path.Combine(directory.FullName, "Plugins", "Accelerator");
        var pluginPath = Path.Combine(plugin, "Settings", "ProxySettings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(pluginPath)!);
        File.WriteAllText(pluginPath, """{"ProxySettings":{"IsOnlyWorkSteamBrowser":true}}""");
        var invalid = ISettings<ProxySettings_>.Load(false, out _, out var options, plugin);
        Assert.That(invalid, Is.False);
        Assert.That(options!.CurrentValue.IsOnlyWorkSteamBrowser, Is.True);
        options.CurrentValue.IsOnlyWorkSteamBrowser = false;
        ISettings.TrySave(typeof(ProxySettings_), options, true);
        ISettings.TrySave(typeof(ProxySettings_), options);
        Assert.That(ISettings.Deserialize<ProxySettings_>(pluginPath)?.IsOnlyWorkSteamBrowser, Is.False);
        Assert.That(ISettings.Deserialize<ProxySettings_>(pluginPath + ".save.bak")?.IsOnlyWorkSteamBrowser, Is.True);
    }

    [Test]
    [Platform("Win")]
    public void LockedBackupDoesNotBlockPrimaryAndRotationResumesAfterRelease()
    {
        File.WriteAllText(path, Current);
        File.WriteAllText(Backup, Previous);
        using (File.Open(Backup, FileMode.Open, FileAccess.Read, FileShare.None))
            SettingsFile<UISettings_>.Save(path, new() { Language = "ja" }, skipComparison: true);
        Assert.That(File.ReadAllText(Backup), Is.EqualTo(Previous));
        Assert.That(ISettings.Deserialize<UISettings_>(path)?.Language, Is.EqualTo("ja"));
        SettingsFile<UISettings_>.Save(path, new() { Language = "de" }, skipComparison: true);
        Assert.That(ISettings.Deserialize<UISettings_>(Backup)?.Language, Is.EqualTo("ja"));
        Assert.That(directory.GetFiles(), Has.Length.EqualTo(2));
    }

    [Test]
    [Platform("Win")]
    public void LockedPrimaryIsNeverTreatedAsCorruptOrOverwrittenWithDefaults()
    {
        File.WriteAllText(path, Current);
        File.WriteAllText(Backup, Previous);
        ISettings<UISettings_>.OptionsMonitor monitor;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            monitor = new(path);
        Assert.That(monitor.Invalid, Is.True);
        Assert.Throws<IOException>(() => monitor.Save(true));
        Assert.That(File.ReadAllText(path), Is.EqualTo(Current));
        Assert.That(File.ReadAllText(Backup), Is.EqualTo(Previous));
        Assert.That(directory.GetFiles(), Has.Length.EqualTo(2));
    }

    [Test]
    [Platform("Win")]
    public void SharingViolationDuringReplaceLeavesBothFilesIntact()
    {
        File.WriteAllText(path, Current);
        File.WriteAllText(Backup, Previous);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Catch<IOException>(() => SettingsFile<UISettings_>.Save(path, new(), skipComparison: true));
        Assert.That(File.ReadAllText(path), Is.EqualTo(Current));
        Assert.That(File.ReadAllText(Backup), Is.EqualTo(Previous));
        Assert.That(directory.GetFiles(), Has.Length.EqualTo(2));
    }

    [Test]
    public void ConcurrentWritersAndReadersOnlySeeWholeDocuments()
    {
        var model = new UISettings_ { GameListGridSize = 1 };
        SettingsFile<UISettings_>.Save(path, model, skipComparison: true);
        Parallel.For(2, 42, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i =>
        {
            SettingsFile<UISettings_>.Save(path, new() { GameListGridSize = i }, skipComparison: true);
            Assert.That(ISettings.Deserialize<UISettings_>(path)?.GameListGridSize, Is.InRange(2, 41));
        });
        var latest = ISettings.Deserialize<UISettings_>(path)!;
        var previous = ISettings.Deserialize<UISettings_>(Backup)!;
        Assert.That(previous.GameListGridSize, Is.InRange(2, 41).And.Not.EqualTo(latest.GameListGridSize));
        Assert.That(directory.GetFiles(), Has.Length.EqualTo(2));
    }
}
