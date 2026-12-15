// Ballast for Windows — GPL-3.0.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ballast.Core;

/// <summary>
/// One NAS as Home Assistant hears about it. <paramref name="Error"/> set means it can't be reached: it is sent
/// with no containers or disks, not the last ones it had.
/// </summary>
public sealed record NasSnapshot(string Name, string? Error, IReadOnlyList<Container> Containers, IReadOnlyList<DiskUsage> Disks)
{
    /// <summary>The store's assessments by container id; one missing is judged from Docker's state alone.</summary>
    public IReadOnlyDictionary<string, StatusAssessment> Assessments { get; init; } = new Dictionary<string, StatusAssessment>();
    /// <summary>Ids of the containers with a newer image.</summary>
    public IReadOnlySet<string> UpdateIds { get; init; } = new HashSet<string>();

    /// <summary>What the store shows: the containers that aren't hidden, judged as the tray judges them.</summary>
    public static NasSnapshot Of(string name, ContainerStore store, IReadOnlyList<DiskUsage> disks)
    {
        var shown = store.VisibleContainers.ToList();
        return new(name, store.LastRefresh is null || !store.DataIsFresh ? store.Summary() : null, shown, disks)
        {
            Assessments = shown.ToDictionary(c => c.Id, store.AssessmentFor),
            UpdateIds = shown.Where(c => store.UpdateStatusFor(c)?.IsUpdate == true).Select(c => c.Id).ToHashSet(),
        };
    }

    internal StatusAssessment AssessmentFor(Container c) =>
        Assessments.TryGetValue(c.Id, out var a) ? a : StatusResolver.Assess(c, null, dataIsFresh: true);
}

/// <summary>
/// Sends the containers' state to a Home Assistant webhook. Off by default; it goes only to the URL the user gives.
/// </summary>
public static class HomeAssistantBridge
{
    public static readonly TimeSpan Heartbeat = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private const string WebhookPath = "/api/webhook/";

    /// <summary>An absolute http or https URL with a webhook id after /api/webhook/, and no user name or password in it.</summary>
    public static bool IsValidWebhookUrl(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (uri.UserInfo.Length > 0) return false;
        var at = uri.AbsolutePath.IndexOf(WebhookPath, StringComparison.Ordinal);
        return at >= 0 && uri.AbsolutePath.Length > at + WebhookPath.Length;
    }

    /// <summary>
    /// Whether every NAS has had its first answer (containers or an error). Before that a NAS is only connecting,
    /// and sending would tell Home Assistant it can't be reached; the routine sends wait for this.
    /// </summary>
    public static bool AllAnswered(IEnumerable<ContainerStore> stores) => stores.All(s => s.LastRefresh is not null || s.LastError is not null);

    /// <summary>ok, attention or stopped, by the rules of the tray's problem count.</summary>
    public static string Status(Container c, StatusAssessment a) =>
        !c.State.IsUp() ? "stopped" : ContainerStore.NeedsAttention(c, a) ? "attention" : "ok";

    public static string BuildPayload(IEnumerable<NasSnapshot> nases, DateTimeOffset now, string version) =>
        JsonSerializer.Serialize(new
        {
            source = "ballast",
            version,
            sent_at = now.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture), // what Home Assistant's as_datetime reads
            nases = nases.Select(Nas).ToList(),
        });

    private static object Nas(NasSnapshot n)
    {
        var reachable = n.Error is null;
        var containers = reachable ? n.Containers : [];
        var status = containers.Select(c => Status(c, n.AssessmentFor(c))).ToList();
        return new
        {
            name = n.Name,
            reachable,
            error = n.Error,
            running = containers.Count(c => c.State.IsUp()),
            attention = status.Count(s => s == "attention"),
            stopped = status.Count(s => s == "stopped"),
            disks = (reachable ? n.Disks : []).Select(d => new { mount = d.Mount, percent = (int)Math.Round(d.Fraction * 100) }),
            containers = containers.Select((c, i) => new
            {
                name = c.Name,
                project = c.ComposeProject,
                state = c.State.ToString().ToLowerInvariant(),
                health = c.Health == HealthState.Undefined ? "none" : c.Health.ToString().ToLowerInvariant(),
                status = status[i],
                update_available = n.UpdateIds.Contains(c.Id),
            }),
        };
    }

    /// <summary>The payload without sent_at: the same state twice has the same signature.</summary>
    public static string Signature(string payload)
    {
        var json = JsonNode.Parse(payload)!.AsObject();
        json.Remove("sent_at");
        return json.ToJsonString();
    }

    /// <summary>Send when the state changed, and at least every <see cref="Heartbeat"/> so Home Assistant can tell Ballast went away.</summary>
    public static bool IsDue(string? lastSignature, DateTimeOffset? lastSent, string signature, DateTimeOffset now) =>
        signature != lastSignature || lastSent is null || now - lastSent >= Heartbeat;

    /// <summary>POSTs the payload as JSON; throws on a failure or an answer that isn't a success.</summary>
    public static async Task SendAsync(HttpClient client, string url, string payload, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(url.Trim(), content, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }
}
