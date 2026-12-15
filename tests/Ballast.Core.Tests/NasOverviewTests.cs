// Ballast for Windows — GPL-3.0.
using Xunit;

namespace Ballast.Core.Tests;

/// <summary>The tray dot, tooltip, summary and notification buttons with more than one NAS (review focus 5).</summary>
public sealed class NasOverviewTests
{
    private sealed class NoProbe : IServiceProbe
    {
        public Task<Dictionary<string, ProbeOutcome>> ProbeAsync(IReadOnlyDictionary<string, Uri> targets) => Task.FromResult(new Dictionary<string, ProbeOutcome>());
    }

    [Fact]
    public void TrayDotIsTheWorstNas()
    {
        Assert.Equal(ServiceStatus.Down, NasOverview.Worst([ServiceStatus.Healthy, ServiceStatus.Down]));
        Assert.Equal(ServiceStatus.Degraded, NasOverview.Worst([ServiceStatus.Unknown, ServiceStatus.Degraded]));
        // A NAS with nothing to show yet (null) neither hides the other's state nor blanks the dot.
        Assert.Equal(ServiceStatus.Healthy, NasOverview.Worst([null, ServiceStatus.Healthy]));
        Assert.Null(NasOverview.Worst([null, null]));
        Assert.Null(NasOverview.Worst([]));
    }

    [Fact]
    public async Task OneNasDownLeavesTheOthersDotAndCounts()
    {
        var first = new NasProfile { Name = "nas", SshDestination = "admin@nas" };
        var backup = new NasProfile { Name = "backup-nas", SshDestination = "admin@backup-nas" };
        var settings = new AppSettings { Nases = [first, backup] };
        var backupSource = DemoContainerSource.Backup();
        var up = new ContainerStore(settings, _ => new DemoContainerSource(), new NoProbe(), profile: first);
        var down = new ContainerStore(settings, _ => backupSource, new NoProbe(), profile: backup);
        await Task.WhenAll(up.RefreshAsync(), down.RefreshAsync());

        Assert.Equal(3, down.Containers.Count);
        Assert.Equal("3 running, all healthy", down.Summary());
        Assert.Equal(ServiceStatus.Healthy, down.TrayStatus);
        var both = NasOverview.Summary([up, down]);
        Assert.Equal(ContainerStore.CountsText(up.ActiveContainers.Count + 3, up.ProblemCount, 0), both);

        // Two failed refreshes make the backup's list stale, as for a single NAS.
        backupSource.Unreachable = true;
        await down.RefreshAsync();
        await down.RefreshAsync();
        Assert.False(down.DataIsFresh);
        Assert.Equal("Can't reach the NAS", down.Summary());

        Assert.Equal(10, up.Containers.Count);
        Assert.Equal(up.TrayStatus, NasOverview.TrayStatus([up, down]));
        Assert.Equal(up.Summary() + ", 1 NAS can't be reached", NasOverview.Summary([up, down]));
        Assert.Equal(up.Summary(), NasOverview.Summary([up]));
    }

    // Review focus 5: a healthy NAS next to one that can't be reached keeps a green dot.
    [Fact]
    public async Task UnreachableNasLeavesAHealthyDotAlone()
    {
        var first = new NasProfile { Name = "nas", SshDestination = "admin@nas" };
        var second = new NasProfile { Name = "backup-nas", SshDestination = "admin@backup-nas" };
        var settings = new AppSettings { Nases = [first, second] };
        var (healthySource, downSource) = (DemoContainerSource.Backup(), DemoContainerSource.Backup());
        var healthy = new ContainerStore(settings, _ => healthySource, new NoProbe(), profile: first);
        var down = new ContainerStore(settings, _ => downSource, new NoProbe(), profile: second);
        await Task.WhenAll(healthy.RefreshAsync(), down.RefreshAsync());
        Assert.Equal(ServiceStatus.Healthy, NasOverview.TrayStatus([healthy, down]));

        downSource.Unreachable = true;
        await down.RefreshAsync();
        Assert.True(down.DataIsFresh); // one failure: still reporting what it had
        await down.RefreshAsync();
        Assert.False(down.DataIsFresh);
        Assert.Equal(ServiceStatus.Unknown, down.TrayStatus);
        Assert.Equal(ServiceStatus.Healthy, NasOverview.TrayStatus([healthy, down]));
        Assert.Equal(ServiceStatus.Healthy, NasOverview.TrayStatus([down, healthy]));
        Assert.Equal(0, healthy.ProblemCount + down.ProblemCount);

        // None reporting: gray, as with a single NAS that can't be reached.
        healthySource.Unreachable = true;
        await healthy.RefreshAsync();
        await healthy.RefreshAsync();
        Assert.Equal(ServiceStatus.Unknown, NasOverview.TrayStatus([healthy, down]));
        Assert.Equal(ServiceStatus.Unknown, NasOverview.TrayStatus([down]));
    }

    [Fact]
    public async Task SummaryBeforeAnythingIsKnown()
    {
        var store = new ContainerStore(new AppSettings(), _ => new DemoContainerSource());
        Assert.Null(store.TrayStatus);
        Assert.Equal("Connecting…", store.Summary());
        await store.RefreshAsync(); // not set up: the blank profile it falls back on has no destination
        Assert.Null(store.TrayStatus);
        Assert.Null(NasOverview.TrayStatus([store]));
        Assert.Equal("Not set up yet", store.Summary());
        Assert.Equal("Not set up yet", NasOverview.Summary([store, store]));
    }

    [Fact]
    public void TooltipHasALinePerNas()
    {
        Assert.Equal("Ballast: 10 running, all healthy", NasOverview.Tooltip(false, [("nas", "10 running, all healthy")]));
        Assert.Equal("Ballast (demo): Connecting…", NasOverview.Tooltip(true, [("nas", "Connecting…")]));
        Assert.Equal("Ballast\nnas: 10 running, 2 need attention\nbackup-nas: Can't reach the NAS",
            NasOverview.Tooltip(false, [("nas", "10 running, 2 need attention"), ("backup-nas", "Can't reach the NAS")]));

        var many = Enumerable.Range(1, 9).Select(i => ($"nas-{i}", "10 running, all healthy")).ToList();
        var cut = NasOverview.Tooltip(false, many);
        Assert.Equal(127, cut.Length);
        Assert.EndsWith("…", cut);
    }

    [Fact]
    public void NotificationArgumentsNameTheNas()
    {
        var id = "0123456789abcdef0123456789abcdef";
        var arg = NotificationArgument.Format("restart", id, "immich-server.1");
        Assert.Equal($"restart:{id}/immich-server.1", arg);
        Assert.Equal(new NotificationArgument("restart", id, "immich-server.1"), NotificationArgument.Parse(arg));
        Assert.Equal(new NotificationArgument("logs", id, "plex"), NotificationArgument.Parse($"logs:{id}/plex"));

        // 1.2's buttons, still in Action Center after the update, mean the first NAS.
        Assert.Equal(new NotificationArgument("restart", null, "plex"), NotificationArgument.Parse("restart:plex"));
        Assert.Equal(new NotificationArgument("update", null, ""), NotificationArgument.Parse("update"));
        Assert.Equal(new NotificationArgument("open", null, ""), NotificationArgument.Parse("open"));
        Assert.Equal(new NotificationArgument("logs", null, ""), NotificationArgument.Parse("logs:"));
    }
}
