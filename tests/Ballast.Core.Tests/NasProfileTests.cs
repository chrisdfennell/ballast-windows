// Ballast for Windows — GPL-3.0.
using System.Text.Json.Nodes;
using Xunit;

namespace Ballast.Core.Tests;

/// <summary>Settings that hold a list of NASes, and the upgrade from 1.1's single NAS (review focus 4).</summary>
public sealed class NasProfileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ballast-settings-{Guid.NewGuid():N}");
    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public NasProfileTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, F.Read("settings-1.1.json"));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void MigratesSingleNasSettings()
    {
        var before = File.ReadAllText(SettingsPath);
        var s = AppSettings.Load(SettingsPath);

        var nas = Assert.Single(s.Nases);
        Assert.Equal("ssh://chris@diskstation.local:2222", nas.SshDestination);
        Assert.Equal("", nas.LanHost);
        Assert.Equal("diskstation.tail1234.ts.net", nas.RemoteHost);
        Assert.Equal("/opt/ballast/ballast-agent", nas.AgentPath);
        Assert.Equal(AgentMode.Inline, nas.AgentMode);
        Assert.False(nas.UseSudo);
        Assert.Equal(NasType.Qnap, nas.NasType);
        Assert.Equal(@"C:\Tools\ssh.exe", nas.SshExecutable);
        Assert.Equal(2222, nas.ReachabilityPort);
        Assert.Equal("diskstation.local", nas.Name); // its EffectiveLanHost
        Assert.Matches("^[0-9a-f]{32}$", nas.Id);
        Assert.True(s.IsConfigured);

        Assert.Equal([$"{nas.Id}/plex", $"{nas.Id}/watchtower"], s.HiddenContainers.Order());
        Assert.Equal([$"{nas.Id}/immich-server"], s.MutedContainers);

        // The global settings are untouched.
        Assert.False(s.AutoRefreshEnabled);
        Assert.Equal(60, s.RefreshIntervalSeconds);
        Assert.Equal("Ctrl+Alt+N", s.Hotkey);
        Assert.True(s.ProbeEnabled);
        Assert.False(s.HideProjectNames);
        Assert.Equal(ContainerSortOrder.Name, s.SortOrder);
        Assert.True(s.NotifyOnUnexpectedExit);
        Assert.False(s.ImageUpdateChecksEnabled);
        Assert.True(s.HasCompletedOnboarding);
        Assert.True(s.StartWithWindows);

        // Loading writes nothing; until the next save every load finds the same NAS, with the same id.
        Assert.Equal(before, File.ReadAllText(SettingsPath));
        Assert.Equal(nas.Id, Assert.Single(AppSettings.Load(SettingsPath).Nases).Id);
    }

    [Fact]
    public void SavedSettingsHaveNoTopLevelConnection()
    {
        var s = AppSettings.Load(SettingsPath);
        var id = s.Nases[0].Id;
        s.Save();

        var root = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        foreach (var field in new[] { "SshDestination", "LanHost", "RemoteHost", "AgentPath", "AgentMode", "UseSudo", "NasType", "SshExecutable", "ReachabilityPort" })
            Assert.False(root.ContainsKey(field), $"{field} written at the top level");
        var saved = Assert.Single(root["Nases"]!.AsArray())!;
        Assert.Equal(id, (string?)saved["Id"]);
        Assert.Equal("ssh://chris@diskstation.local:2222", (string?)saved["SshDestination"]);
        Assert.Equal("Inline", (string?)saved["AgentMode"]);

        var again = AppSettings.Load(SettingsPath);
        Assert.Equal(id, Assert.Single(again.Nases).Id);
        Assert.Equal([$"{id}/plex", $"{id}/watchtower"], again.HiddenContainers.Order());
    }

    // Ballast 1.2 can't read the new shape, so the first save keeps the old file for going back.
    [Fact]
    public void FirstSaveKeepsTheOldFileForGoingBack()
    {
        var original = File.ReadAllBytes(SettingsPath);
        var copy = Path.Combine(_dir, AppSettings.LegacyCopyName);
        var s = AppSettings.Load(SettingsPath);
        Assert.False(File.Exists(copy)); // loading writes nothing

        s.Save();
        Assert.Equal(original, File.ReadAllBytes(copy));
        Assert.NotEqual(original, File.ReadAllBytes(SettingsPath));

        // Later saves, in this run or the next, leave it alone.
        File.WriteAllText(copy, "kept");
        s.Hotkey = "Ctrl+Alt+K";
        s.Save();
        AppSettings.Load(SettingsPath).Save();
        Assert.Equal("kept", File.ReadAllText(copy));
    }

    [Fact]
    public void AnExistingOldCopyIsNeverOverwritten()
    {
        var copy = Path.Combine(_dir, AppSettings.LegacyCopyName);
        File.WriteAllText(copy, "from an earlier upgrade");
        AppSettings.Load(SettingsPath).Save();
        Assert.Equal("from an earlier upgrade", File.ReadAllText(copy));
    }

    // A file with both shapes (say, 1.1 run once more after 1.3 saved): the list wins.
    [Fact]
    public void NasesWinOverTopLevelFields()
    {
        var root = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        root["Nases"] = new JsonArray(new JsonObject { ["Id"] = "0123456789abcdef0123456789abcdef", ["SshDestination"] = "admin@other" });
        File.WriteAllText(SettingsPath, root.ToJsonString());

        var nas = Assert.Single(AppSettings.Load(SettingsPath).Nases);
        Assert.Equal("0123456789abcdef0123456789abcdef", nas.Id);
        Assert.Equal("admin@other", nas.SshDestination);
        Assert.Equal(NasType.Synology, nas.NasType); // the profile's own default, not the top-level Qnap
    }

    [Fact]
    public void NewProfileGetsUniqueId()
    {
        var a = new NasProfile();
        var b = new NasProfile();
        Assert.Matches("^[0-9a-f]{32}$", a.Id);
        Assert.NotEqual(a.Id, b.Id);
        Assert.False(new AppSettings { Nases = [a, b] }.IsConfigured);
        b.SshDestination = "admin@nas";
        Assert.True(new AppSettings { Nases = [a, b] }.IsConfigured);
    }

    [Fact]
    public void MigratesHistoryFileOnce()
    {
        var legacy = Path.Combine(_dir, "history.json");
        File.WriteAllText(legacy, "[1.1 history]");

        var id = AppSettings.Load(SettingsPath).Nases[0].Id;
        var mine = Path.Combine(_dir, $"history-{id}.json");
        Assert.Equal(mine, Path.Combine(_dir, AppSettings.Load(SettingsPath).Nases[0].HistoryFileName));
        Assert.Equal("[1.1 history]", File.ReadAllText(mine));
        Assert.Equal("[1.1 history]", File.ReadAllText(legacy)); // copied, not moved: 1.2 still finds its history

        // An older Ballast run in between writes a new history.json: both files stay as they are.
        File.WriteAllText(legacy, "[newer 1.1 history]");
        AppSettings.Load(SettingsPath);
        Assert.Equal("[1.1 history]", File.ReadAllText(mine));
        Assert.Equal("[newer 1.1 history]", File.ReadAllText(legacy));
    }
}
