// Ballast for Windows — GPL-3.0.
using System.Text.Json;
using Xunit;

namespace Ballast.Core.Tests;

/// <summary>What Ballast sends to a Home Assistant webhook, and where it agrees to send it.</summary>
public sealed class HomeAssistantBridgeTests
{
    private sealed class NoProbe : IServiceProbe
    {
        public Task<Dictionary<string, ProbeOutcome>> ProbeAsync(IReadOnlyDictionary<string, Uri> targets) => Task.FromResult(new Dictionary<string, ProbeOutcome>());
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 15, 22, 31, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("http://homeassistant.local:8123/api/webhook/ballast-x1", true)]
    [InlineData("https://abc.ui.nabu.casa/api/webhook/ballast", true)]
    [InlineData("  http://192.168.1.20:8123/api/webhook/abc  ", true)]
    [InlineData("", false)]
    [InlineData("homeassistant.local:8123/api/webhook/x", false)]
    [InlineData("ftp://homeassistant.local/api/webhook/x", false)]
    [InlineData("http://homeassistant.local:8123/api/states", false)]
    [InlineData("http://homeassistant.local:8123/api/webhook/", false)]
    [InlineData("http://user:pass@homeassistant.local:8123/api/webhook/x", false)]
    [InlineData("/api/webhook/x", false)]
    public void RejectsNonWebhookUrl(string url, bool valid) => Assert.Equal(valid, HomeAssistantBridge.IsValidWebhookUrl(url));

    [Fact]
    public async Task PayloadCountsMatchTray()
    {
        var nas = new NasProfile { Name = "nas", SshDestination = "admin@nas" };
        var settings = new AppSettings { Nases = [nas] };
        var store = new ContainerStore(settings, _ => new DemoContainerSource(), new NoProbe(), profile: nas);
        await store.RefreshAsync();
        // A hidden container counts nowhere, in the tray or here.
        settings.HiddenContainers.Add(nas.Key("sonarr"));
        var disks = new[] { new DiskUsage("/share/CACHEDEV1_DATA", 1000, 930) };

        var json = JsonDocument.Parse(HomeAssistantBridge.BuildPayload([NasSnapshot.Of("nas", store, disks)], Now, "1.3.0")).RootElement;
        Assert.Equal("ballast", json.GetProperty("source").GetString());
        Assert.Equal("1.3.0", json.GetProperty("version").GetString());
        var n = json.GetProperty("nases")[0];
        Assert.True(n.GetProperty("reachable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, n.GetProperty("error").ValueKind);
        Assert.Equal(store.ActiveContainers.Count, n.GetProperty("running").GetInt32());
        Assert.Equal(store.ProblemCount, n.GetProperty("attention").GetInt32());
        Assert.Equal(store.StoppedContainers.Count, n.GetProperty("stopped").GetInt32());
        Assert.True(store.ProblemCount > 0 && store.StoppedContainers.Count > 0); // the demo has each kind

        var rows = n.GetProperty("containers").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!, c => c.GetProperty("status").GetString());
        Assert.Equal(store.VisibleContainers.Count(), rows.Count);
        Assert.DoesNotContain("sonarr", rows.Keys);
        foreach (var c in store.VisibleContainers)
        {
            var expected = !c.State.IsUp() ? "stopped" : store.AssessmentFor(c).Status >= ServiceStatus.Degraded ? "attention" : "ok";
            Assert.Equal(expected, rows[c.Name]);
        }
        Assert.Equal(store.ProblemCount, rows.Values.Count(s => s == "attention"));

        var disk = n.GetProperty("disks")[0];
        Assert.Equal("/share/CACHEDEV1_DATA", disk.GetProperty("mount").GetString());
        Assert.Equal(93, disk.GetProperty("percent").GetInt32());
    }

    [Fact]
    public void SignatureIgnoresSentAt()
    {
        var c = new Container { Id = "a1", Name = "plex", State = DockerState.Running };
        NasSnapshot[] nases = [new("nas", null, [c], [])];
        var early = HomeAssistantBridge.BuildPayload(nases, Now, "1.3.0");
        var later = HomeAssistantBridge.BuildPayload(nases, Now.AddMinutes(3), "1.3.0");
        Assert.NotEqual(early, later);
        Assert.Equal(HomeAssistantBridge.Signature(early), HomeAssistantBridge.Signature(later));
        Assert.DoesNotContain("sent_at", HomeAssistantBridge.Signature(early));

        var stopped = HomeAssistantBridge.BuildPayload([new("nas", null, [c with { State = DockerState.Exited }], [])], Now, "1.3.0");
        Assert.NotEqual(HomeAssistantBridge.Signature(early), HomeAssistantBridge.Signature(stopped));

        // Sent when the state changes, and at least every 5 minutes as a heartbeat.
        var sig = HomeAssistantBridge.Signature(early);
        Assert.True(HomeAssistantBridge.IsDue(null, null, sig, Now));
        Assert.False(HomeAssistantBridge.IsDue(sig, Now, sig, Now.AddMinutes(4)));
        Assert.True(HomeAssistantBridge.IsDue(sig, Now, sig, Now.AddMinutes(5)));
        Assert.True(HomeAssistantBridge.IsDue(sig, Now, HomeAssistantBridge.Signature(stopped), Now.AddSeconds(30)));
    }

    // After a start, or a NAS just added: a store on its first refresh holds the routine sends back, so
    // Home Assistant never hears "unreachable" from a NAS that is only connecting.
    [Fact]
    public async Task WaitsForEveryNasFirstAnswer()
    {
        var (a, b) = (new NasProfile { Name = "nas", SshDestination = "admin@nas" }, new NasProfile { Name = "off", SshDestination = "admin@off" });
        var settings = new AppSettings { Nases = [a, b] };
        var answering = new ContainerStore(settings, _ => new DemoContainerSource(), new NoProbe(), profile: a);
        var off = DemoContainerSource.Backup();
        off.Unreachable = true;
        var down = new ContainerStore(settings, _ => off, new NoProbe(), profile: b);

        Assert.False(HomeAssistantBridge.AllAnswered([answering, down]));
        var early = JsonDocument.Parse(HomeAssistantBridge.BuildPayload([NasSnapshot.Of("nas", answering, [])], Now, "1.3.0")).RootElement;
        Assert.False(early.GetProperty("nases")[0].GetProperty("reachable").GetBoolean()); // what it would have said

        await answering.RefreshAsync();
        Assert.False(HomeAssistantBridge.AllAnswered([answering, down]));
        await down.RefreshAsync(); // an error is an answer: that NAS really can't be reached
        Assert.True(HomeAssistantBridge.AllAnswered([answering, down]));
        Assert.True(HomeAssistantBridge.AllAnswered([]));
    }

    // An unreachable NAS: reachable false, its error, and no containers or disks (not its last known ones).
    [Fact]
    public async Task PayloadMarksUnreachableNas()
    {
        var nas = new NasProfile { Name = "backup-nas", SshDestination = "admin@backup-nas" };
        var settings = new AppSettings { Nases = [nas] };
        var source = DemoContainerSource.Backup();
        var store = new ContainerStore(settings, _ => source, new NoProbe(), profile: nas);
        await store.RefreshAsync();
        source.Unreachable = true;
        await store.RefreshAsync();
        await store.RefreshAsync();
        Assert.False(store.DataIsFresh);
        Assert.NotEmpty(store.Containers); // the store keeps them; the payload doesn't send them

        var json = JsonDocument.Parse(HomeAssistantBridge.BuildPayload(
            [NasSnapshot.Of("backup-nas", store, [new DiskUsage("/volume1", 100, 40)])], Now, "1.3.0")).RootElement;
        var n = json.GetProperty("nases")[0];
        Assert.Equal("backup-nas", n.GetProperty("name").GetString());
        Assert.False(n.GetProperty("reachable").GetBoolean());
        Assert.Equal("Can't reach the NAS", n.GetProperty("error").GetString());
        Assert.Equal(0, n.GetProperty("containers").GetArrayLength());
        Assert.Equal(0, n.GetProperty("disks").GetArrayLength());
        Assert.Equal(0, n.GetProperty("running").GetInt32() + n.GetProperty("attention").GetInt32() + n.GetProperty("stopped").GetInt32());
    }
}
