// Ballast for Windows — GPL-3.0.

namespace Ballast.Core;

/// <summary>What the tray and the popup say about all the NASes together.</summary>
public static class NasOverview
{
    /// <summary>The worst of these states, ignoring nulls; null when there is none.</summary>
    public static ServiceStatus? Worst(IEnumerable<ServiceStatus?> statuses) => statuses.Max();

    /// <summary>
    /// The tray dot: the worst state of the NASes that report (fresh data). A NAS that can't be reached doesn't
    /// change it while another one reports; it shows in its section and the tooltip. Only when none reports
    /// does the dot take every NAS's state, gray for one that can't be reached, as with a single NAS.
    /// </summary>
    public static ServiceStatus? TrayStatus(IReadOnlyList<ContainerStore> stores)
    {
        var reporting = stores.Where(s => s.DataIsFresh && s.TrayStatus is not null).ToList();
        return Worst((reporting.Count > 0 ? reporting : stores).Select(s => s.TrayStatus));
    }

    /// <summary>
    /// One NAS: its own summary, as before. Several: the containers of every NAS that answers, counted together,
    /// and how many can't be reached.
    /// </summary>
    public static string Summary(IReadOnlyList<ContainerStore> stores)
    {
        if (stores.Count == 1) return stores[0].Summary();
        var answering = stores.Where(s => s.LastRefresh is not null && s.DataIsFresh).ToList();
        var down = stores.Count(s => s.LastRefresh is not null && !s.DataIsFresh);
        if (answering.Count == 0)
            return stores.Any(s => s.LastRefresh is null && s.LastError is null) ? "Connecting…"
                : stores.All(s => s.LastError is { Kind: BallastErrorKind.NotConfigured }) ? "Not set up yet"
                : "Can't reach any NAS";
        var text = ContainerStore.CountsText(answering.Sum(s => s.ActiveContainers.Count), answering.Sum(s => s.ProblemCount),
            answering.Sum(s => s.AvailableUpdateCount));
        if (down > 0) text += down == 1 ? ", 1 NAS can't be reached" : $", {down} NASes can't be reached";
        return text;
    }

    /// <summary>
    /// The tray icon's tooltip: "Ballast: 10 running, all healthy" for one NAS, a line per NAS for several.
    /// Cut to <paramref name="max"/> characters, the most Windows takes.
    /// </summary>
    public static string Tooltip(bool demo, IReadOnlyList<(string Name, string Summary)> nases, int max = 127)
    {
        var app = demo ? "Ballast (demo)" : "Ballast";
        var text = nases.Count switch
        {
            0 => $"{app}: Not set up yet",
            1 => $"{app}: {nases[0].Summary}",
            _ => app + string.Concat(nases.Select(n => $"\n{n.Name}: {n.Summary}")),
        };
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }
}

/// <summary>
/// What a notification button hands back: <c>restart:&lt;NAS id&gt;/&lt;container&gt;</c>. Ballast 1.2's
/// <c>restart:&lt;container&gt;</c>, from a notification still in Action Center, means the first NAS (NasId null).
/// Docker names can't contain a slash, so the first one ends the id.
/// </summary>
public sealed record NotificationArgument(string Verb, string? NasId, string Name)
{
    public static string Format(string verb, string nasId, string name) => $"{verb}:{nasId}/{name}";

    public static NotificationArgument Parse(string argument)
    {
        var colon = argument.IndexOf(':');
        if (colon < 0) return new(argument, null, "");
        var rest = argument[(colon + 1)..];
        var slash = rest.IndexOf('/');
        return slash < 0 ? new(argument[..colon], null, rest) : new(argument[..colon], rest[..slash], rest[(slash + 1)..]);
    }
}
