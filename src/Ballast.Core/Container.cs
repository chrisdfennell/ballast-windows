// Ballast for Windows — an unofficial Windows port of Ballast
// (https://github.com/bryanmanio/ballast), GPL-3.0.
// Ported from Ballast/Core/Container.swift.

namespace Ballast.Core;

/// <summary>A container port published to a port on the NAS.</summary>
public sealed record PortBinding(int ContainerPort, string Transport, string? HostIP, int HostPort)
{
    /// <summary>
    /// Bindings on loopback are reachable only from the NAS itself, so they
    /// are never candidates for a URL opened from this PC.
    /// </summary>
    public bool IsLoopbackOnly => HostIP is "127.0.0.1" or "::1" or "localhost";
}

public enum DockerState { Created, Restarting, Running, Removing, Paused, Exited, Dead, Unknown }

public static class DockerStateExtensions
{
    public static DockerState Parse(string raw) => raw switch
    {
        "created" => DockerState.Created,
        "restarting" => DockerState.Restarting,
        "running" => DockerState.Running,
        "removing" => DockerState.Removing,
        "paused" => DockerState.Paused,
        "exited" => DockerState.Exited,
        "dead" => DockerState.Dead,
        _ => DockerState.Unknown,
    };

    /// <summary>Whether Docker believes this container is supposed to be up right now.</summary>
    public static bool IsUp(this DockerState state) => state is DockerState.Running or DockerState.Restarting;
}

/// <summary>
/// Result of the image's own HEALTHCHECK. Undefined means the image declares
/// no healthcheck, which is not the same as being unhealthy.
/// </summary>
public enum HealthState { Healthy, Unhealthy, Starting, Undefined }

public static class HealthStateExtensions
{
    public static HealthState Parse(string? docker) => docker switch
    {
        "healthy" => HealthState.Healthy,
        "unhealthy" => HealthState.Unhealthy,
        "starting" => HealthState.Starting,
        _ => HealthState.Undefined,
    };
}

public sealed record Container
{
    public required string Id { get; init; }
    /// <summary>Docker reports names with a leading slash; this is stripped.</summary>
    public required string Name { get; init; }
    public DockerState State { get; init; }
    public HealthState Health { get; init; } = HealthState.Undefined;
    public int ExitCode { get; init; }
    public bool OomKilled { get; init; }
    public int RestartCount { get; init; }
    public string Image { get; init; } = "";
    public IReadOnlyList<PortBinding> PublishedPorts { get; init; } = [];
    /// <summary>
    /// Container-side ports with no host binding. The only way to guess a URL
    /// for a container on the host network.
    /// </summary>
    public IReadOnlyList<int> ExposedPorts { get; init; } = [];
    public string NetworkMode { get; init; } = "";
    public IReadOnlyDictionary<string, string> Labels { get; init; } = new Dictionary<string, string>();
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }

    private string? Label(string key) => Labels.TryGetValue(key, out var v) ? v : null;

    // Label-driven overrides: a container can describe itself from its compose file.

    public string? LabelUrl => Label("ballast.url");
    public int? LabelPort => int.TryParse(Label("ballast.port"), out var p) ? p : null;
    public string? LabelScheme => Label("ballast.scheme");
    public bool ProbeOptOut => string.Equals(Label("ballast.probe"), "false", StringComparison.OrdinalIgnoreCase);
    public bool IsHidden => string.Equals(Label("ballast.hide"), "true", StringComparison.OrdinalIgnoreCase);
    public bool NotifyOptOut => string.Equals(Label("ballast.notify"), "false", StringComparison.OrdinalIgnoreCase);
    public bool UpdateCheckOptOut => string.Equals(Label("ballast.updates"), "false", StringComparison.OrdinalIgnoreCase);

    public string DisplayName => Label("ballast.name") ?? Name;

    /// <summary>Tags that name a channel rather than a version.</summary>
    public static readonly HashSet<string> ChannelTags = new(StringComparer.Ordinal)
    {
        "latest", "main", "master", "release", "stable", "edge",
        "develop", "development", "nightly", "rolling", "beta",
    };

    /// <summary>
    /// The tag part of the image reference, if there is one. A registry host can
    /// carry a port and an image can be pinned by digest, so the last colon
    /// isn't always a tag separator.
    /// </summary>
    public string? ImageTag
    {
        get
        {
            if (Image.Contains('@')) return null;
            var colon = Image.LastIndexOf(':');
            if (colon < 0) return null;
            var tag = Image[(colon + 1)..];
            if (tag.Length == 0 || tag.Contains('/')) return null;
            return tag;
        }
    }

    /// <summary>Best available version for display.</summary>
    public string? Version
    {
        get
        {
            var tag = ImageTag;
            if (tag is not null && !ChannelTags.Contains(tag.ToLowerInvariant())) return tag;
            var labelled = Label("org.opencontainers.image.version");
            if (!string.IsNullOrEmpty(labelled) && !ChannelTags.Contains(labelled.ToLowerInvariant())) return labelled;
            return tag;
        }
    }

    /// <summary>Compose stack this container belongs to, used for grouping.</summary>
    public string? ComposeProject => Label("com.docker.compose.project") ?? Label("ballast.group");

    public bool UsesHostNetwork => NetworkMode == "host";

    /// <summary>
    /// Containers can share another container's network namespace (a VPN
    /// sidecar, typically). Docker then reports no ports for this container.
    /// </summary>
    public string? NetworkOwnerId
    {
        get
        {
            const string prefix = "container:";
            if (!NetworkMode.StartsWith(prefix, StringComparison.Ordinal)) return null;
            var id = NetworkMode[prefix.Length..];
            return id.Length == 0 ? null : id;
        }
    }

    /// <summary>Host ports that could plausibly serve a UI, deduplicated and ordered.</summary>
    public IReadOnlyList<int> CandidateHostPorts
    {
        get
        {
            var seen = new HashSet<int>();
            var result = new List<int>();
            // TCP first: a UDP-only binding is never a web UI. OrderBy is stable.
            foreach (var b in PublishedPorts.OrderBy(b => b.Transport == "tcp" ? 0 : 1))
            {
                if (b.IsLoopbackOnly) continue;
                if (seen.Add(b.HostPort)) result.Add(b.HostPort);
            }
            return result;
        }
    }

    /// <summary>
    /// The version of what's actually running, for comparing with the
    /// registry: the image's own label, then LinuxServer's older label, then the tag.
    /// </summary>
    public string? RunningImageVersion
    {
        get
        {
            var labelled = Label("org.opencontainers.image.version");
            if (!string.IsNullOrEmpty(labelled) && !ChannelTags.Contains(labelled.ToLowerInvariant())) return labelled;
            var build = Label("build_version");
            if (build is not null)
            {
                var m = System.Text.RegularExpressions.Regex.Match(build, @"version:-\s*(\S+)");
                if (m.Success) return m.Groups[1].Value;
            }
            var tag = ImageTag;
            if (tag is not null && !ChannelTags.Contains(tag.ToLowerInvariant())) return tag;
            return null;
        }
    }

    /// <summary>
    /// Shell commands that pull this container's image and recreate it from the
    /// compose project that made it, to paste into an SSH session on the NAS.
    /// Null for a container compose didn't make.
    /// </summary>
    public string? ComposeUpdateCommand
    {
        get
        {
            var project = Label("com.docker.compose.project");
            var service = Label("com.docker.compose.service");
            var directory = Label("com.docker.compose.project.working_dir");
            if (string.IsNullOrEmpty(project) || string.IsNullOrEmpty(service) || string.IsNullOrEmpty(directory))
                return null;

            var isV1 = Label("com.docker.compose.version")?.StartsWith("1.", StringComparison.Ordinal) == true;
            var compose = isV1 ? "sudo docker-compose" : "sudo docker compose";
            compose += $" -p {ShellQuoted(project)}";

            var files = (Label("com.docker.compose.project.config_files") ?? "")
                .Split(',')
                .Select(f => f.Trim())
                .Where(f => f.Length > 0)
                .ToList();
            string[] defaultNames = ["compose.yaml", "compose.yml", "docker-compose.yml", "docker-compose.yaml"];
            var isDefault = files.Count == 1 && defaultNames.Any(n => files[0] == directory + "/" + n);
            if (files.Count > 0 && !isDefault)
                compose += string.Concat(files.Select(f => $" -f {ShellQuoted(f)}"));

            var quotedService = ShellQuoted(service);
            return $"cd {ShellQuoted(directory)} && {compose} pull {quotedService} && {compose} up -d {quotedService}";
        }
    }

    /// <summary>Single-quoted for a POSIX shell, unless it plainly needs no quoting.</summary>
    public static string ShellQuoted(string s)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^[A-Za-z0-9_./@%+=:,-]+$")) return s;
        return "'" + s.Replace("'", @"'\''") + "'";
    }
}
