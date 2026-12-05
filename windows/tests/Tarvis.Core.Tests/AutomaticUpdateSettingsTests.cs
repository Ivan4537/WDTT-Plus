using System.Text.Json;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class AutomaticUpdateSettingsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "wdtt-update-settings-" + Guid.NewGuid().ToString("N"));
    private AutomaticUpdateSettingsStore Store => new(Path.Combine(root, "automatic-settings.json"));
    private const long Now = 1800000000000;
    [Fact] public void EnabledByDefaultWithStableOrInstalledBetaChannel()
    {
        var stable = Store.Load(); Assert.True(stable.Enabled); Assert.False(stable.IncludePrereleases);
        Assert.Equal(30, stable.IntervalMinutes); Assert.True(stable.CanCheck(Now));
        Assert.True(Store.Load(betaDefault: true).IncludePrereleases);
    }
    [Fact] public void DisabledPreferenceSurvivesRestartAndBetaDefaults()
    {
        Store.Save(new() { Enabled = false, IncludePrereleases = false, IntervalMinutes = 360 });
        var loaded = Store.Load(betaDefault: true);
        Assert.False(loaded.Enabled); Assert.False(loaded.CanCheck(Now, true));
        Assert.False(loaded.IncludePrereleases); Assert.Equal(360, loaded.IntervalMinutes);
    }
    [Fact] public void TimerAndForegroundAreThrottledAndClockRollbackRecovers()
    {
        var settings = new AutomaticUpdateSettings { LastCheckedAt = Now };
        Assert.False(settings.CanCheck(Now + 299999, true)); Assert.True(settings.CanCheck(Now + 300000, true));
        Assert.False(settings.CanCheck(Now + 1799999)); Assert.True(settings.CanCheck(Now + 1800000));
        Assert.True(settings.CanCheck(Now - 1));
    }
    [Fact] public void PostponingSurvivesRestartAndSuppressesForegroundFor24Hours()
    {
        var settings = new AutomaticUpdateSettings(); settings.Postpone(Now); Store.Save(settings);
        var restarted = Store.Load();
        Assert.False(restarted.CanCheck(Now + 86399999)); Assert.False(restarted.CanCheck(Now + 86399999, true));
        Assert.True(restarted.CanCheck(Now + 86400000));
    }
    [Theory] [InlineData(30)] [InlineData(60)] [InlineData(360)] [InlineData(1440)]
    public void SelectedIntervalIsRespected(int minutes)
    {
        var settings = new AutomaticUpdateSettings { IntervalMinutes = minutes, LastCheckedAt = Now };
        Store.Save(settings); settings = Store.Load();
        Assert.False(settings.CanCheck(Now + minutes * 60000L - 1)); Assert.True(settings.CanCheck(Now + minutes * 60000L));
    }
    [Theory] [InlineData("{\"IntervalMinutes\":0}")] [InlineData("{\"LastCheckedAt\":-1}")]
    [InlineData("{\"Enabled\":\"true\"}")] [InlineData("{\"unknown\":true}")] [InlineData("null")]
    public void CorruptionDoesNotSilentlyEnableUpdates(string json)
    {
        Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "automatic-settings.json"), json);
        Assert.ThrowsAny<Exception>(() => Store.Load());
        Assert.Equal(json, File.ReadAllText(Path.Combine(root, "automatic-settings.json")));
    }
    [Fact] public void SavingDoesNotTouchVpnProfilesAndInvalidSavePreservesLastChoice()
    {
        Directory.CreateDirectory(root); string profile = Path.Combine(root, "profiles.json"); File.WriteAllText(profile, "private fixture");
        Store.Save(new() { Enabled = false });
        Assert.Throws<InvalidDataException>(() => Store.Save(new() { IntervalMinutes = 1 }));
        Assert.False(Store.Load().Enabled); Assert.Equal("private fixture", File.ReadAllText(profile));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }
    [Fact] public void RedirectedSettingsCannotReadOrOverwriteAnotherFile()
    {
        if (OperatingSystem.IsWindows()) return; // Creating symlinks needs a Windows privilege.
        Directory.CreateDirectory(root); string target = Path.Combine(root, "unrelated.json");
        File.WriteAllText(target, "{\"Enabled\":false}");
        File.CreateSymbolicLink(Path.Combine(root, "automatic-settings.json"), target);
        Assert.Throws<IOException>(() => Store.Load()); Assert.Throws<IOException>(() => Store.Save(new()));
        Assert.Equal("{\"Enabled\":false}", File.ReadAllText(target));
    }
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
