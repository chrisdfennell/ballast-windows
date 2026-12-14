// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/ServiceStatus.swift and ServiceProbe.swift.

using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;

namespace Ballast.Core;

public enum ProbeKind { Skipped, Responded, TlsUntrusted, Refused, TimedOut, Failed }

/// <summary>What happened when this PC tried to reach a service's URL.</summary>
public sealed record ProbeOutcome(ProbeKind Kind, int StatusCode = 0, string Detail = "")
{
    public bool IsAlive => Kind is ProbeKind.Responded or ProbeKind.TlsUntrusted;
    public bool WasAttempted => Kind != ProbeKind.Skipped;

    public static ProbeOutcome Skipped(string reason) => new(ProbeKind.Skipped, Detail: reason);
}

/// <summary>The single state shown per row, ordered by severity.</summary>
public enum ServiceStatus { Healthy = 0, Unknown = 1, Degraded = 2, Down = 3 }

public sealed record StatusAssessment(ServiceStatus Status, string Reason);

public static class StatusResolver
{
    /// <summary>Why a container that isn't running stopped.</summary>
    public static string ExitReason(int exitCode, bool oomKilled)
    {
        if (oomKilled) return "Killed — out of memory";
        if (exitCode == 0) return "Stopped";
        return $"Exited with code {exitCode}";
    }

    /// <summary>
    /// Merges Docker's state, the image's healthcheck and our own HTTP probe
    /// into one status. Docker state dominates; a probe only ever downgrades a
    /// running container. When the NAS can no longer be read, everything
    /// becomes unknown rather than showing a remembered "healthy".
    /// </summary>
    public static StatusAssessment Assess(Container container, ProbeOutcome? probe, bool dataIsFresh)
    {
        if (!dataIsFresh) return new(ServiceStatus.Unknown, "Status unknown");

        return container.State switch
        {
            DockerState.Running => AssessRunning(container, probe),
            DockerState.Restarting => new(ServiceStatus.Degraded,
                container.RestartCount > 0 ? $"Restarting ({container.RestartCount} restarts)" : "Restarting"),
            DockerState.Paused => new(ServiceStatus.Down, "Paused"),
            DockerState.Created => new(ServiceStatus.Down, "Created but never started"),
            DockerState.Removing => new(ServiceStatus.Down, "Being removed"),
            DockerState.Dead => new(ServiceStatus.Down, "Dead"),
            DockerState.Exited => new(ServiceStatus.Down, ExitReason(container.ExitCode, container.OomKilled)),
            _ => new(ServiceStatus.Unknown, "Unrecognised state"),
        };
    }

    private static StatusAssessment AssessRunning(Container container, ProbeOutcome? probe)
    {
        switch (container.Health)
        {
            case HealthState.Unhealthy: return new(ServiceStatus.Degraded, "Running, healthcheck failing");
            case HealthState.Starting: return new(ServiceStatus.Degraded, "Starting up");
        }

        if (probe is null || !probe.WasAttempted) return new(ServiceStatus.Healthy, RunningReason(container));

        return probe.Kind switch
        {
            ProbeKind.Responded => new(ServiceStatus.Healthy, $"Running, responding (HTTP {probe.StatusCode})"),
            ProbeKind.TlsUntrusted => new(ServiceStatus.Healthy, "Running, responding (untrusted certificate)"),
            ProbeKind.Refused => new(ServiceStatus.Degraded, "Running, but connection refused"),
            ProbeKind.TimedOut => new(ServiceStatus.Degraded, "Running, but not answering"),
            ProbeKind.Failed => new(ServiceStatus.Degraded, $"Running, but unreachable: {probe.Detail}"),
            _ => new(ServiceStatus.Healthy, RunningReason(container)),
        };
    }

    private static string RunningReason(Container c) => c.Health == HealthState.Healthy ? "Running, healthy" : "Running";

    /// <summary>Worst status across a set, for the tray icon.</summary>
    public static ServiceStatus Aggregate(IEnumerable<StatusAssessment> assessments)
    {
        var list = assessments.ToList();
        return list.Count == 0 ? ServiceStatus.Unknown : list.Max(a => a.Status);
    }
}

public interface IServiceProbe
{
    Task<Dictionary<string, ProbeOutcome>> ProbeAsync(IReadOnlyDictionary<string, Uri> targets);
}

/// <summary>
/// Asks each service's own URL whether it is answering. Any HTTP response at
/// all counts as alive — a 401 or a 500 still proves something is listening.
/// Off by default, as in the original.
/// </summary>
public sealed class ServiceProbe : IServiceProbe
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMilliseconds(2500);
    public int MaxConcurrent { get; init; } = 6;

    public async Task<Dictionary<string, ProbeOutcome>> ProbeAsync(IReadOnlyDictionary<string, Uri> targets)
    {
        var results = new Dictionary<string, ProbeOutcome>();
        if (targets.Count == 0) return results;

        using var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            ConnectTimeout = Timeout,
        };
        using var client = new HttpClient(handler) { Timeout = Timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Ballast-Windows/1.0 (status probe)");

        using var gate = new SemaphoreSlim(MaxConcurrent);
        var tasks = targets.Select(async pair =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try { return (pair.Key, await ProbeOne(client, pair.Value).ConfigureAwait(false)); }
            finally { gate.Release(); }
        });
        foreach (var (id, outcome) in await Task.WhenAll(tasks).ConfigureAwait(false))
            results[id] = outcome;
        return results;
    }

    private static async Task<ProbeOutcome> ProbeOne(HttpClient client, Uri url)
    {
        try
        {
            // GET rather than HEAD: plenty of self-hosted apps answer HEAD with 405 or hang on it.
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            return new ProbeOutcome(ProbeKind.Responded, (int)response.StatusCode);
        }
        catch (Exception ex)
        {
            return Classify(ex);
        }
    }

    public static ProbeOutcome Classify(Exception error)
    {
        if (error is TaskCanceledException or TimeoutException) return new(ProbeKind.TimedOut);
        for (Exception? e = error; e is not null; e = e.InnerException)
        {
            if (e is AuthenticationException) return new(ProbeKind.TlsUntrusted);
            if (e is SocketException se)
            {
                return se.SocketErrorCode switch
                {
                    SocketError.ConnectionRefused => new(ProbeKind.Refused),
                    SocketError.TimedOut => new(ProbeKind.TimedOut),
                    SocketError.HostNotFound or SocketError.NoData => new(ProbeKind.Failed, Detail: "host not found"),
                    SocketError.NetworkUnreachable or SocketError.HostUnreachable => new(ProbeKind.Failed, Detail: "network unavailable"),
                    _ => new(ProbeKind.Failed, Detail: se.SocketErrorCode.ToString()),
                };
            }
        }
        return new(ProbeKind.Failed, Detail: error.Message);
    }
}
