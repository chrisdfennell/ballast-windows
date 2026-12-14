// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/ServiceURL.swift.

namespace Ballast.Core;

/// <summary>A URL the menu can open for a container, plus whether it makes sense to HTTP-probe it.</summary>
public sealed record ServiceEndpoint(Uri Url, int? HostPort, bool IsProbeable);

/// <summary>
/// Turns a container into the URLs we can offer for it. Priority, highest first:
/// the ballast.url label; the ballast.port label; published non-loopback host
/// ports ranked by how likely each is to be a web UI; exposed ports for
/// host-network containers; and for a container sharing another's network, the
/// owner's published binding for a port this container exposes.
/// </summary>
public static class ServiceUrlResolver
{
    /// <summary>Ports well known to speak something other than HTTP.</summary>
    public static readonly HashSet<int> NonHttpPorts =
    [
        22, 25, 110, 143, 137, 138, 139, 389, 445, 465, 548, 587, 636, 873, 993, 995, 2049,
        53, 853, 5353, 5355, 5443,
        67, 68, 69, 111, 123,
        500, 1194, 1723, 3478, 4500, 51820,
        1900, 5060,
        3306, 5432, 5433, 6379, 11211, 27017,
        7359, 32469, 51413,
    ];

    /// <summary>Soft hints for picking a primary port. Earlier is preferred.</summary>
    public static readonly int[] PreferredWebPorts = [80, 443, 8080, 8443, 3000, 5000, 8000, 8081, 8096, 8123, 9000, 32400];

    private static readonly HashSet<int> HttpsPorts = [443, 8443, 9443];

    public static IReadOnlyList<ServiceEndpoint> Endpoints(
        Container container,
        string host,
        Container? networkOwner = null,
        IReadOnlySet<int>? claimedOwnerPorts = null)
    {
        claimedOwnerPorts ??= new HashSet<int>();

        // 1. An explicit URL wins outright, and ignores host by design.
        if (container.LabelUrl is { } raw
            && Uri.TryCreate(raw, UriKind.Absolute, out var labelled)
            && !string.IsNullOrEmpty(labelled.Host))
        {
            return [new ServiceEndpoint(labelled, labelled.IsDefaultPort ? null : labelled.Port, !container.ProbeOptOut)];
        }

        if (string.IsNullOrWhiteSpace(host)) return [];

        // 2. An explicitly nominated port.
        if (container.LabelPort is { } port)
            return [Endpoint(container, host, port)];

        // 3. Published host ports.
        var published = container.CandidateHostPorts;
        if (published.Count > 0)
            return Rank(published).Select(p => Endpoint(container, host, p)).ToList();

        // 4. Host-network containers: the container-side port is the NAS-side port.
        if (container.UsesHostNetwork && container.ExposedPorts.Count > 0)
            return Rank(container.ExposedPorts.Where(p => !NonHttpPorts.Contains(p)).Distinct())
                .Select(p => Endpoint(container, host, p)).ToList();

        // 5. Sharing another container's network.
        if (networkOwner is not null)
        {
            var matched = MatchedOwnerPorts(container, networkOwner);
            if (matched.Count > 0)
                return Rank(matched).Select(p => Endpoint(container, host, p)).ToList();

            // No exact match: fall back to the owner's published ports no sibling has claimed.
            // A guess, which ballast.port overrides.
            var unclaimed = networkOwner.PublishedPorts
                .Where(b => !b.IsLoopbackOnly && !claimedOwnerPorts.Contains(b.HostPort))
                .Select(b => b.HostPort).Distinct().ToList();
            if (unclaimed.Count > 0)
                return Rank(unclaimed).Select(p => Endpoint(container, host, p)).ToList();
        }

        return [];
    }

    /// <summary>Host ports of owner that this container's exposed ports match exactly.</summary>
    public static IReadOnlyList<int> MatchedOwnerPorts(Container container, Container owner) =>
        container.ExposedPorts
            .SelectMany(exposed => owner.PublishedPorts
                .Where(b => b.ContainerPort == exposed && !b.IsLoopbackOnly)
                .Select(b => b.HostPort))
            .Distinct().ToList();

    public static ServiceEndpoint? PrimaryEndpoint(Container container, string host, Container? networkOwner = null) =>
        Endpoints(container, host, networkOwner).FirstOrDefault();

    /// <summary>Likely web ports first, then everything else, each by preference then numerically.</summary>
    public static List<int> Rank(IEnumerable<int> ports) =>
        ports.OrderBy(p => NonHttpPorts.Contains(p) ? 1 : 0)
             .ThenBy(p => { var i = Array.IndexOf(PreferredWebPorts, p); return i < 0 ? PreferredWebPorts.Length : i; })
             .ThenBy(p => p)
             .ToList();

    private static ServiceEndpoint Endpoint(Container container, string host, int port)
    {
        var scheme = container.LabelScheme ?? (HttpsPorts.Contains(port) ? "https" : "http");
        var builder = new UriBuilder(scheme, host, port);
        if (container.Labels.TryGetValue("ballast.path", out var path))
            builder.Path = path.StartsWith('/') ? path : "/" + path;
        return new ServiceEndpoint(builder.Uri, port, !container.ProbeOptOut && !NonHttpPorts.Contains(port));
    }
}
