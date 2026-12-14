// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/DowntimeDetector.swift,
// DowntimeEvent.swift and DowntimeHistoryStore.swift.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ballast.Core;

/// <summary>The part of a container's state that matters for spotting a transition.</summary>
public sealed record ContainerSnapshot(DockerState State, int ExitCode, bool OomKilled, int RestartCount,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt);

[JsonConverter(typeof(JsonStringEnumConverter<DowntimeKind>))]
public enum DowntimeKind { Exited, CrashRestarted, Started, Updated }

/// <summary>Something that happened to a container between two polls.</summary>
public sealed record DowntimeEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>The name, not the id: an id changes whenever a container is recreated.</summary>
    public required string ContainerName { get; init; }
    public DowntimeKind Kind { get; init; }
    /// <summary>When it happened according to Docker, not when we noticed.</summary>
    public DateTimeOffset At { get; init; }
    public int? ExitCode { get; init; }
    public bool OomKilled { get; init; }
    public string? Image { get; init; }
    /// <summary>The user asked for this stop from Ballast; docker stop can end in exit 137.</summary>
    public bool UserInitiated { get; init; }
    /// <summary>How many restarts this entry stands for, when a crash loop is collapsed.</summary>
    public int? Occurrences { get; init; }
    public string? FromVersion { get; init; }
    public string? ToVersion { get; init; }

    [JsonIgnore] public bool IsExit => Kind is DowntimeKind.Exited or DowntimeKind.CrashRestarted;
    [JsonIgnore] public int OccurrenceCount => Math.Max(1, Occurrences ?? 1);

    /// <summary>Worth interrupting someone for: an unexpected, non-clean exit.</summary>
    [JsonIgnore]
    public bool IsNotifiable => Kind == DowntimeKind.Exited && !UserInitiated && (OomKilled || (ExitCode ?? 0) != 0);

    [JsonIgnore]
    public string Summary
    {
        get
        {
            switch (Kind)
            {
                case DowntimeKind.Started: return "Started";
                case DowntimeKind.Exited:
                    return UserInitiated ? "Stopped" : StatusResolver.ExitReason(ExitCode ?? 0, OomKilled);
                case DowntimeKind.Updated:
                    var from = FromVersion is null ? null : ImageUpdateResolver.AppVersion(FromVersion);
                    var to = ToVersion is null ? null : ImageUpdateResolver.AppVersion(ToVersion);
                    if (to is null) return "Updated to a new image";
                    if (from is null) return $"Updated to {to}";
                    return from != to ? $"Updated {from} → {to}" : $"Updated to a new build of {to}";
                default:
                    var reason = OomKilled || (ExitCode ?? 0) != 0
                        ? StatusResolver.ExitReason(ExitCode ?? 0, OomKilled) + ", then restarted"
                        : "Crashed and restarted";
                    return OccurrenceCount > 1 ? $"{reason} · {OccurrenceCount}×" : reason;
            }
        }
    }

    public const double FreshWindowSeconds = 120;

    /// <summary>Worded from when the exit actually happened, since we may find out hours late.</summary>
    public string NotificationBody(DateTimeOffset now) =>
        (now - At).TotalSeconds > FreshWindowSeconds ? $"{Summary}, {RelativeTime.Format(At, now)}" : Summary;

    /// <summary>For each exit followed by a start of the same container, how long it was down.</summary>
    public static Dictionary<Guid, TimeSpan> Downtimes(IEnumerable<DowntimeEvent> events)
    {
        var result = new Dictionary<Guid, TimeSpan>();
        foreach (var group in events.Where(e => e.Kind != DowntimeKind.Updated).GroupBy(e => e.ContainerName))
        {
            var ordered = group.OrderBy(e => e.At).ToList();
            for (var i = 0; i + 1 < ordered.Count; i++)
                if (ordered[i].Kind == DowntimeKind.Exited && ordered[i + 1].Kind == DowntimeKind.Started)
                    result[ordered[i].Id] = ordered[i + 1].At - ordered[i].At < TimeSpan.Zero ? TimeSpan.Zero : ordered[i + 1].At - ordered[i].At;
        }
        return result;
    }

    /// <summary>"4m", "1h 5m", "2d 3h".</summary>
    public static string FormatDuration(TimeSpan d)
    {
        var parts = new List<string>();
        if (d.Days > 0) parts.Add($"{d.Days}d");
        if (d.Hours > 0) parts.Add($"{d.Hours}h");
        if (d.Minutes > 0) parts.Add($"{d.Minutes}m");
        if (d.Seconds > 0 || parts.Count == 0) parts.Add($"{d.Seconds}s");
        return string.Join(" ", parts.Take(2));
    }
}

public static class RelativeTime
{
    /// <summary>"6 hours ago", relative to now.</summary>
    public static string Format(DateTimeOffset at, DateTimeOffset now)
    {
        var d = now - at;
        if (d.TotalSeconds < 0) return "just now";
        if (d.TotalSeconds < 60) return "just now";
        if (d.TotalMinutes < 60) return Plural((int)d.TotalMinutes, "minute");
        if (d.TotalHours < 24) return Plural((int)d.TotalHours, "hour");
        if (d.TotalDays < 7) return Plural((int)d.TotalDays, "day");
        return Plural((int)(d.TotalDays / 7), "week");

        static string Plural(int n, string unit) => n == 1 ? $"1 {unit} ago" : $"{n} {unit}s ago";
    }
}

/// <summary>Turns two consecutive views of the NAS into the events between them.</summary>
public static class DowntimeDetector
{
    /// <summary>Keyed by name: the id changes whenever a container is recreated.</summary>
    public static Dictionary<string, ContainerSnapshot> Snapshot(IEnumerable<Container> containers)
    {
        var result = new Dictionary<string, ContainerSnapshot>();
        foreach (var c in containers)
            result.TryAdd(c.Name, new ContainerSnapshot(c.State, c.ExitCode, c.OomKilled, c.RestartCount, c.StartedAt, c.FinishedAt));
        return result;
    }

    public static List<DowntimeEvent> Events(
        IReadOnlyDictionary<string, ContainerSnapshot> previous,
        IEnumerable<Container> current,
        IReadOnlySet<string> suppressed,
        DateTimeOffset now)
    {
        var events = new List<DowntimeEvent>();
        // Nothing to compare against on the first poll.
        if (previous.Count == 0) return events;

        foreach (var container in current)
        {
            if (!previous.TryGetValue(container.Name, out var before)) continue;
            var wasUp = before.State.IsUp();
            var isUp = container.State.IsUp();

            if (wasUp && !isUp)
            {
                if (container.State is not (DockerState.Exited or DockerState.Dead)) continue;
                events.Add(Event(container, DowntimeKind.Exited, container.FinishedAt ?? now, suppressed.Contains(container.Name)));
            }
            else if (wasUp && isUp && container.RestartCount > before.RestartCount)
            {
                events.Add(Event(container, DowntimeKind.CrashRestarted, container.FinishedAt ?? now));
            }
            else if (!wasUp && isUp && before.State is DockerState.Exited or DockerState.Dead)
            {
                events.Add(Event(container, DowntimeKind.Started, container.StartedAt ?? now));
            }
        }
        return events;
    }

    private static DowntimeEvent Event(Container c, DowntimeKind kind, DateTimeOffset at, bool userInitiated = false) => new()
    {
        ContainerName = c.Name,
        Kind = kind,
        At = at,
        ExitCode = c.ExitCode,
        OomKilled = c.OomKilled,
        Image = c.Image,
        UserInitiated = userInitiated,
    };
}

public static class DowntimeRetention
{
    public const int MaxEvents = 200;
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromHours(1);

    /// <summary>Drops anything too old, collapses crash loops, keeps the newest MaxEvents. Oldest first.</summary>
    public static List<DowntimeEvent> Trim(IEnumerable<DowntimeEvent> events, DateTimeOffset now, int maxEvents = MaxEvents, TimeSpan? maxAge = null)
    {
        var cutoff = now - (maxAge ?? MaxAge);
        var recent = events.Where(e => e.At >= cutoff).OrderBy(e => e.At).ToList();
        var coalesced = Coalesce(recent);
        return coalesced.Skip(Math.Max(0, coalesced.Count - maxEvents)).ToList();
    }

    /// <summary>Collapses a run of crash-restarts of one container into a single counted entry.</summary>
    public static List<DowntimeEvent> Coalesce(IEnumerable<DowntimeEvent> events)
    {
        var result = new List<DowntimeEvent>();
        foreach (var e in events)
        {
            var last = result.FindLastIndex(r => r.ContainerName == e.ContainerName);
            if (e.Kind != DowntimeKind.CrashRestarted || last < 0
                || result[last].Kind != DowntimeKind.CrashRestarted
                || e.At - result[last].At > CoalesceWindow)
            {
                result.Add(e);
                continue;
            }
            var merged = result[last] with
            {
                At = e.At,
                ExitCode = e.ExitCode,
                OomKilled = e.OomKilled,
                Occurrences = result[last].OccurrenceCount + e.OccurrenceCount,
            };
            result.RemoveAt(last);
            result.Add(merged);
        }
        return result;
    }
}

public interface IDowntimeHistoryStore
{
    /// <summary>Oldest first, with retention already applied.</summary>
    List<DowntimeEvent> Load();
    void Append(IEnumerable<DowntimeEvent> events);
    void Clear();
}

/// <summary>An append-only log in a JSON file under %APPDATA%\Ballast.</summary>
public sealed class FileDowntimeHistoryStore(string path) : IDowntimeHistoryStore
{
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public List<DowntimeEvent> Load()
    {
        try
        {
            if (!File.Exists(path)) return [];
            var events = JsonSerializer.Deserialize<List<DowntimeEvent>>(File.ReadAllText(path), Options) ?? [];
            return DowntimeRetention.Trim(events, Now());
        }
        catch
        {
            // A missing or unreadable log is an empty history, never a crash.
            return [];
        }
    }

    public void Append(IEnumerable<DowntimeEvent> events) => Write(DowntimeRetention.Trim(Load().Concat(events), Now()));

    public void Clear()
    {
        try { File.Delete(path); } catch { }
    }

    private void Write(List<DowntimeEvent> events)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(events, Options));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            // Losing a history entry is better than interrupting polling.
        }
    }
}

/// <summary>Keeps history for the life of the process only.</summary>
public sealed class InMemoryDowntimeHistoryStore(IEnumerable<DowntimeEvent>? events = null, Func<DateTimeOffset>? now = null) : IDowntimeHistoryStore
{
    private readonly object _lock = new();
    private List<DowntimeEvent> _events = events?.ToList() ?? [];
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.Now);

    public List<DowntimeEvent> Load() { lock (_lock) return DowntimeRetention.Trim(_events, _now()); }
    public void Append(IEnumerable<DowntimeEvent> e) { lock (_lock) _events = DowntimeRetention.Trim(_events.Concat(e), _now()); }
    public void Clear() { lock (_lock) _events = []; }
}
