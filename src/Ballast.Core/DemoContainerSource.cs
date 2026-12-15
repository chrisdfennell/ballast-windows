// Ballast for Windows — GPL-3.0. Stands in for FixtureContainerSource.swift.

namespace Ballast.Core;

/// <summary>
/// Sample containers, in the agent's own wire format, so the app can be tried
/// without a NAS. Start the app with <c>--demo</c>.
/// </summary>
public sealed class DemoContainerSource : IContainerSource
{
    private static readonly Dictionary<string, (string State, int Exit)> Overrides = [];

    private const string Ports8096 = """{"8096/tcp": [{"HostIp": "0.0.0.0", "HostPort": "8096"}], "7359/udp": [{"HostIp": "0.0.0.0", "HostPort": "7359"}]}""";

    private static readonly string[][] Rows =
    [
        //   id    name            state       health      exit image                                          ports                                                                  exposed                    network       labels
        ["a1", "plex", "running", "\"healthy\"", "0", "plexinc/pms-docker:latest", "{}", """{"32400/tcp": {}}""", "host", """{"ballast.port": "32400"}"""],
        ["b2", "immich-server", "running", "\"healthy\"", "0", "ghcr.io/immich-app/immich-server:release", """{"2283/tcp": [{"HostIp": "0.0.0.0", "HostPort": "2283"}]}""", """{"2283/tcp": {}}""", "bridge", """{"com.docker.compose.project": "immich"}"""],
        ["c3", "immich-postgres", "running", "\"unhealthy\"", "0", "tensorchord/pgvecto-rs:pg14-v0.2.0", """{"5432/tcp": [{"HostIp": "127.0.0.1", "HostPort": "5432"}]}""", """{"5432/tcp": {}}""", "bridge", """{"com.docker.compose.project": "immich"}"""],
        ["d4", "jellyfin", "running", "null", "0", "jellyfin/jellyfin:10.9.11", Ports8096, """{"8096/tcp": {}}""", "bridge", "{}"],
        ["e5", "sonarr", "running", "null", "0", "lscr.io/linuxserver/sonarr:latest", """{"8989/tcp": [{"HostIp": "0.0.0.0", "HostPort": "8989"}]}""", """{"8989/tcp": {}}""", "bridge", """{"com.docker.compose.project": "arr", "com.docker.compose.service": "sonarr", "com.docker.compose.project.working_dir": "/share/Container/arr", "org.opencontainers.image.version": "4.0.19.2979-ls260"}"""],
        ["f6", "radarr", "running", "null", "0", "lscr.io/linuxserver/radarr:latest", """{"7878/tcp": [{"HostIp": "0.0.0.0", "HostPort": "7878"}]}""", """{"7878/tcp": {}}""", "bridge", """{"com.docker.compose.project": "arr", "org.opencontainers.image.version": "5.14.0.9383-ls245"}"""],
        ["g7", "transmission", "exited", "null", "137", "linuxserver/transmission:latest", "{}", """{"9091/tcp": {}}""", "bridge", "{}"],
        ["h8", "vaultwarden", "running", "\"healthy\"", "0", "vaultwarden/server:latest", """{"80/tcp": [{"HostIp": "0.0.0.0", "HostPort": "8222"}]}""", """{"80/tcp": {}}""", "bridge", """{"ballast.name": "Vaultwarden"}"""],
        ["i9", "watchtower", "running", "null", "0", "containrrr/watchtower:latest", "{}", "null", "bridge", "{}"],
        ["j0", "homeassistant", "restarting", "null", "1", "ghcr.io/home-assistant/home-assistant:stable", "{}", """{"8123/tcp": {}}""", "host", """{"ballast.group": "home"}"""],
    ];

    /// <summary>The second demo NAS's containers (<c>--demo --two</c>): a backup box, all healthy.</summary>
    private static readonly string[][] BackupRows =
    [
        ["k1", "restic-server", "running", "\"healthy\"", "0", "restic/rest-server:latest", """{"8000/tcp": [{"HostIp": "0.0.0.0", "HostPort": "8000"}]}""", """{"8000/tcp": {}}""", "bridge", """{"com.docker.compose.project": "backup"}"""],
        ["l2", "syncthing", "running", "null", "0", "syncthing/syncthing:latest", """{"8384/tcp": [{"HostIp": "0.0.0.0", "HostPort": "8384"}]}""", """{"8384/tcp": {}}""", "bridge", """{"com.docker.compose.project": "backup"}"""],
        ["m3", "uptime-kuma", "running", "\"healthy\"", "0", "louislam/uptime-kuma:1", """{"3001/tcp": [{"HostIp": "0.0.0.0", "HostPort": "3001"}]}""", """{"3001/tcp": {}}""", "bridge", "{}"],
    ];

    private readonly string[][] _rows;
    private readonly string _disk;
    private readonly string _host;

    /// <summary>The first demo NAS: ten containers in every state.</summary>
    public DemoContainerSource() : this(Rows, DiskText, "nas.local") { }

    private DemoContainerSource(string[][] rows, string disk, string host) => (_rows, _disk, _host) = (rows, disk, host);

    /// <summary>The second demo NAS, "backup-nas": three healthy containers and a disk with room.</summary>
    public static DemoContainerSource Backup() => new(BackupRows, "#ballast 1\n\"disk\"\t\"/volume1\"\t3998614552576\t1599445821030\n#end 1\n", "backup-nas");

    /// <summary>Answers every call as a NAS that is switched off would, for the smoke test.</summary>
    public bool Unreachable { get; set; }

    private async Task Answer(int milliseconds = 150)
    {
        await Task.Delay(milliseconds).ConfigureAwait(false);
        if (Unreachable) throw new BallastException(BallastErrorKind.HostUnreachable, $"ssh: connect to host {_host} port 22: Connection timed out", 255);
    }

    /// <summary>Repositories whose tag has moved on, with the version the demo registry names.</summary>
    public static readonly Dictionary<string, string?> RemoteTags = new()
    {
        ["linuxserver/sonarr"] = "4.0.20.3014-ls1",
        ["linuxserver/radarr"] = "5.14.0.9383-ls246",
        ["vaultwarden/server"] = null,
    };

    public static string LocalDigest(string repository) => $"sha256:{repository}-local";

    public static string ListText() => ListText(Rows);

    private static string ListText(string[][] rows)
    {
        var lines = new List<string> { "#ballast 1" };
        foreach (var r in rows)
        {
            var (state, exit) = Overrides.TryGetValue(r[1], out var o) ? o : (r[2], int.Parse(r[4]));
            var id = string.Concat(Enumerable.Repeat(r[0], 32));
            lines.Add(string.Join('\t',
                $"\"{id}\"", $"\"/{r[1]}\"", $"\"{state}\"", r[3], exit.ToString(), exit == 137 ? "true" : "false",
                r[1] == "homeassistant" ? "4" : "0", $"\"{r[5]}\"", r[6], r[7], $"\"{r[8]}\"", r[9],
                "\"2026-12-01T08:14:22.123456789Z\"", state == "exited" ? "\"2026-12-12T22:01:00Z\"" : "\"0001-01-01T00:00:00Z\""));
        }
        if (rows == Rows) lines.Add("#warn skipped 1 of 11 containers: Error: No such object: 3f8a1c");
        lines.Add($"#end {rows.Length}");
        return string.Join('\n', lines) + "\n";
    }

    public async Task<AgentListOutput> FetchAsync()
    {
        await Answer();
        return AgentOutputParser.ParseList(ListText(_rows));
    }

    public async Task<AgentCheck> CheckAsync()
    {
        await Answer(0);
        return new AgentCheck(1, "/usr/local/bin/docker", "24.0.2", "(demo)", 0);
    }

    public async Task<IReadOnlyList<LogLine>> LogsAsync(string container)
    {
        await Answer();
        var row = _rows.FirstOrDefault(r => r[1] == container || string.Concat(Enumerable.Repeat(r[0], 32)) == container)
            ?? throw BallastException.Classify(6, "ballast: no-such-container", false);
        return AgentOutputParser.ParseLogs(LogsText(row[1], DateTimeOffset.UtcNow));
    }

    private static readonly Dictionary<string, string[]> LogTemplates = new()
    {
        ["plex"] =
        [
            "Plex Media Server is ready",
            "Scanning library section 1 (Movies): {0} items checked",
            "Transcoder: 1080p to 720p for client 'Living Room TV'",
            "Refreshing metadata for 'The Expanse', {0} episodes",
            "Database optimized in 0.{0}s",
            "GET /library/sections 200 in {0}ms",
        ],
        ["immich-server"] =
        [
            "[Nest] 7  - LOG [Api:EventRepository] Websocket connect: {0}",
            "[Nest] 7  - LOG [Microservices:JobService] Thumbnails generated for {0} assets",
            "[Nest] 7  - LOG [Microservices:MetadataService] Metadata extracted for {0} assets",
            "[Nest] 7  - WARN [Api:AuthService] Session expired for a mobile client",
            "[Nest] 7  - LOG [Api:Bootstrap] Immich Server is listening on http://[::1]:2283",
        ],
        ["immich-postgres"] =
        [
            "LOG:  checkpoint starting: time",
            "LOG:  checkpoint complete: wrote {0} buffers (1.2%)",
            "WARNING:  could not open statistics file \"pg_stat_tmp/global.stat\": Operation not permitted",
            "LOG:  automatic vacuum of table \"immich.public.assets\": index scans: 1",
            "FATAL:  terminating connection due to idle-session timeout",
        ],
        ["homeassistant"] =
        [
            "INFO (MainThread) [homeassistant.bootstrap] Home Assistant initialized in {0}.4s",
            "WARNING (MainThread) [homeassistant.components.zha] Coordinator not responding, retrying",
            "ERROR (MainThread) [homeassistant.setup] Setup failed for 'zwave_js': Unable to connect",
            "INFO (MainThread) [homeassistant.core] Starting Home Assistant",
            "ERROR (MainThread) [homeassistant.runner] Error doing job: Task exception was never retrieved",
        ],
    };

    private static readonly string[] GenericLog =
    [
        "[info] GET /api/v3/system/status 200 {0}ms",
        "[info] Housekeeping: removed {0} old entries",
        "[info] RSS sync started",
        "[info] RSS sync finished: {0} releases found, 0 grabbed",
        "[warn] Indexer 'example' returned no results",
        "[info] Checking for updates",
    ];

    /// <summary>
    /// The last 40 lines of a pretend log, one every 37 seconds up to now. A moment always has the
    /// same line, so following the log adds new lines at the bottom as time goes by.
    /// </summary>
    public static string LogsText(string name, DateTimeOffset now)
    {
        const int step = 37, count = 40;
        var templates = LogTemplates.GetValueOrDefault(name, GenericLog);
        var lines = new List<string> { "#ballast 1" };
        var last = now.ToUnixTimeSeconds() / step;
        for (var slot = last - count + 1; slot <= last; slot++)
        {
            var random = new Random((int)slot);
            var text = string.Format(System.Globalization.CultureInfo.InvariantCulture, templates[random.Next(templates.Length)], random.Next(2, 900));
            lines.Add($"{DateTimeOffset.FromUnixTimeSeconds(slot * step).AddMilliseconds(random.Next(1000)).UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffffff}Z {text}");
        }
        lines.Add($"#end {count}");
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>A stats record for each running container, in the agent's wire format, the same figures each time.</summary>
    public static string StatsText() => StatsText(Rows);

    private static string StatsText(string[][] rows)
    {
        var lines = new List<string> { "#ballast 1" };
        foreach (var c in AgentOutputParser.ParseList(ListText(rows)).Containers.Where(c => c.State == DockerState.Running))
        {
            var random = new Random(c.Name.Length * 31 + c.Name[0]);
            var cpu = c.Name == "plex" ? 12.4 : random.Next(0, 400) / 100.0;
            var memory = c.Name == "plex" ? "1.21GiB" : $"{random.Next(40, 900)}MiB";
            lines.Add(string.Join('\t', "\"stat\"", $"\"{c.Id}\"",
                $"\"{cpu.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}%\"", $"\"{memory} / 15.5GiB\""));
        }
        lines.Add($"#end {lines.Count - 1}");
        return string.Join('\n', lines) + "\n";
    }

    // 93% full with 120 GB free, so the demo shows the banner.
    public const string DiskText = "#ballast 1\n\"disk\"\t\"/share/CACHEDEV1_DATA\"\t1840700269714\t1711851250834\n#end 1\n";

    public async Task<Dictionary<string, ContainerStats>> StatsAsync()
    {
        await Answer();
        return AgentOutputParser.ParseStats(StatsText(_rows));
    }

    public async Task<IReadOnlyList<DiskUsage>> DiskAsync()
    {
        await Answer();
        return AgentOutputParser.ParseDisk(_disk);
    }

    public async Task<Dictionary<string, ContainerImage>> ImagesAsync()
    {
        await Answer();
        var result = new Dictionary<string, ContainerImage>();
        foreach (var c in AgentOutputParser.ParseList(ListText(_rows)).Containers)
        {
            var digests = c.Name == "watchtower" || ImageReference.Parse(c.Image) is not { } r ? [] : new List<string> { LocalDigest(r.Repository) };
            result[c.Id] = new ContainerImage($"sha256:image-{c.Name}", digests);
        }
        return result;
    }

    public async Task PerformAsync(ContainerAction action, string container)
    {
        await Answer(500);
        var row = _rows.FirstOrDefault(r => string.Concat(Enumerable.Repeat(r[0], 32)) == container);
        if (row is null) return;
        lock (Overrides) Overrides[row[1]] = action == ContainerAction.Stop ? ("exited", 0) : ("running", 0);
    }
}

/// <summary>Canned registry answers so demo mode shows every update state without the network.</summary>
public sealed class DemoImageRegistry : IImageRegistry
{
    public Task<string> DigestAsync(ImageReference reference)
    {
        if (DemoContainerSource.RemoteTags.TryGetValue(reference.Repository, out var tag))
            return Task.FromResult($"sha256:{reference.Repository}-{tag ?? "new"}");
        return Task.FromResult(DemoContainerSource.LocalDigest(reference.Repository));
    }

    public Task<string?> VersionTagAsync(ImageReference reference, string digest) =>
        Task.FromResult(DemoContainerSource.RemoteTags.GetValueOrDefault(reference.Repository));
}

/// <summary>A few past events so the demo's History window has something in it.</summary>
public static class DemoHistory
{
    public static List<DowntimeEvent> Events(DateTimeOffset now) =>
    [
        new() { ContainerName = "sonarr", Kind = DowntimeKind.Updated, At = now.AddDays(-6).AddHours(-3), Image = "lscr.io/linuxserver/sonarr:latest", FromVersion = "4.0.18.2978", ToVersion = "4.0.19.2979" },
        new() { ContainerName = "immich-postgres", Kind = DowntimeKind.Exited, At = now.AddDays(-4).AddHours(-7), ExitCode = 137, OomKilled = true, Image = "tensorchord/pgvecto-rs:pg14-v0.2.0" },
        new() { ContainerName = "immich-postgres", Kind = DowntimeKind.Started, At = now.AddDays(-4).AddHours(-6).AddMinutes(-48) },
        new() { ContainerName = "plex", Kind = DowntimeKind.Exited, At = now.AddDays(-2).AddHours(-1), ExitCode = 0, UserInitiated = true, Image = "plexinc/pms-docker:latest" },
        new() { ContainerName = "plex", Kind = DowntimeKind.Started, At = now.AddDays(-2).AddMinutes(-52) },
        new() { ContainerName = "transmission", Kind = DowntimeKind.Exited, At = now.AddDays(-1).AddHours(-2), ExitCode = 137, Image = "linuxserver/transmission:latest" },
        new() { ContainerName = "homeassistant", Kind = DowntimeKind.CrashRestarted, At = now.AddMinutes(-40), ExitCode = 1, Occurrences = 4, Image = "ghcr.io/home-assistant/home-assistant:stable" },
    ];

    /// <summary>The second demo NAS's history.</summary>
    public static List<DowntimeEvent> Backup(DateTimeOffset now) =>
    [
        new() { ContainerName = "syncthing", Kind = DowntimeKind.Updated, At = now.AddDays(-3).AddHours(-5), Image = "syncthing/syncthing:latest", FromVersion = "1.28.0", ToVersion = "1.28.1" },
    ];
}
