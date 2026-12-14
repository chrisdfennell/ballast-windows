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

    /// <summary>Repositories whose tag has moved on, with the version the demo registry names.</summary>
    public static readonly Dictionary<string, string?> RemoteTags = new()
    {
        ["linuxserver/sonarr"] = "4.0.20.3014-ls1",
        ["linuxserver/radarr"] = "5.14.0.9383-ls246",
        ["vaultwarden/server"] = null,
    };

    public static string LocalDigest(string repository) => $"sha256:{repository}-local";

    public static string ListText()
    {
        var lines = new List<string> { "#ballast 1" };
        foreach (var r in Rows)
        {
            var (state, exit) = Overrides.TryGetValue(r[1], out var o) ? o : (r[2], int.Parse(r[4]));
            var id = string.Concat(Enumerable.Repeat(r[0], 32));
            lines.Add(string.Join('\t',
                $"\"{id}\"", $"\"/{r[1]}\"", $"\"{state}\"", r[3], exit.ToString(), exit == 137 ? "true" : "false",
                r[1] == "homeassistant" ? "4" : "0", $"\"{r[5]}\"", r[6], r[7], $"\"{r[8]}\"", r[9],
                "\"2026-12-01T08:14:22.123456789Z\"", state == "exited" ? "\"2026-12-12T22:01:00Z\"" : "\"0001-01-01T00:00:00Z\""));
        }
        lines.Add("#warn skipped 1 of 11 containers: Error: No such object: 3f8a1c");
        lines.Add($"#end {Rows.Length}");
        return string.Join('\n', lines) + "\n";
    }

    public async Task<AgentListOutput> FetchAsync()
    {
        await Task.Delay(150).ConfigureAwait(false);
        return AgentOutputParser.ParseList(ListText());
    }

    public Task<AgentCheck> CheckAsync() =>
        Task.FromResult(new AgentCheck(1, "/usr/local/bin/docker", "24.0.2", "(demo)", 0));

    public async Task<Dictionary<string, ContainerImage>> ImagesAsync()
    {
        await Task.Delay(150).ConfigureAwait(false);
        var result = new Dictionary<string, ContainerImage>();
        foreach (var c in AgentOutputParser.ParseList(ListText()).Containers)
        {
            var digests = c.Name == "watchtower" || ImageReference.Parse(c.Image) is not { } r ? [] : new List<string> { LocalDigest(r.Repository) };
            result[c.Id] = new ContainerImage($"sha256:image-{c.Name}", digests);
        }
        return result;
    }

    public async Task PerformAsync(ContainerAction action, string container)
    {
        await Task.Delay(500).ConfigureAwait(false);
        var row = Rows.FirstOrDefault(r => string.Concat(Enumerable.Repeat(r[0], 32)) == container);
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
}
