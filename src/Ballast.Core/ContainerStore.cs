// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/ContainerStore.swift.

namespace Ballast.Core;

/// <summary>A section in the menu: one compose stack, or the loose containers.</summary>
public sealed record ContainerGroup(string Name, IReadOnlyList<Container> Containers);

/// <summary>Posts what it is given; deciding what deserves a notification is the caller's job.</summary>
public interface IExitNotifier
{
    void Post(IReadOnlyList<DowntimeEvent> events);
}

public sealed class NullExitNotifier : IExitNotifier
{
    public void Post(IReadOnlyList<DowntimeEvent> events) { }
}

/// <summary>
/// The app's single source of truth for one NAS: fetches, probes, assesses and holds the
/// result for the UI. One store per NAS, so one that doesn't answer leaves the others alone.
/// Not thread-safe by design — like the original's
/// @MainActor store, every call is made from the UI thread, and awaits resume there.
/// </summary>
public sealed class ContainerStore
{
    public IReadOnlyList<Container> Containers { get; private set; } = [];
    public IReadOnlyDictionary<string, StatusAssessment> Assessments { get; private set; } = new Dictionary<string, StatusAssessment>();
    public IReadOnlyDictionary<string, IReadOnlyList<ServiceEndpoint>> Endpoints { get; private set; } = new Dictionary<string, IReadOnlyList<ServiceEndpoint>>();
    private Dictionary<string, ProbeOutcome> _probes = [];
    public HostSelection? HostSelection { get; private set; }
    public DateTimeOffset? LastRefresh { get; private set; }
    public BallastException? LastError { get; private set; }
    public bool IsRefreshing { get; private set; }
    public int ConsecutiveFailures { get; private set; }
    public IReadOnlyList<string> Warnings { get; private set; } = [];
    private readonly HashSet<string> _busy = [];
    public string? ActionError { get; private set; }
    /// <summary>False once we've lost confidence that the list reflects reality.</summary>
    public bool DataIsFresh { get; private set; } = true;
    public IReadOnlyList<DowntimeEvent> History { get; private set; }
    public IReadOnlyDictionary<string, ImageUpdateStatus> ImageUpdates { get; private set; } = new Dictionary<string, ImageUpdateStatus>();
    public DateTimeOffset? LastUpdateCheck { get; private set; }
    public BallastException? UpdateCheckError { get; private set; }
    public bool IsCheckingForUpdates { get; private set; }

    /// <summary>Raised on the calling (UI) thread whenever anything visible changes.</summary>
    public event EventHandler? Changed;

    private const int StaleAfterFailures = 2;
    private static readonly TimeSpan UserActionWindow = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);
    public static readonly TimeSpan UpdateRetryInterval = TimeSpan.FromMinutes(15);

    private readonly AppSettings _settings;
    private readonly NasProfile _profile;
    private readonly Func<NasProfile, IContainerSource> _makeSource;
    private readonly IServiceProbe _probe;
    private readonly IDowntimeHistoryStore _historyStore;
    private readonly IExitNotifier _notifier;
    private readonly IImageRegistry _registry;
    private readonly bool _requiresSshConfiguration;

    private Task? _inFlightRefresh;
    private Task? _updateCheckTask;
    private Dictionary<string, ContainerSnapshot> _previousSnapshot = [];
    private Dictionary<string, DateTimeOffset> _recentActions = [];
    private Dictionary<ImageReference, RegistryResult> _remoteImages = [];
    private HashSet<string> _updateCheckedIds = [];
    private DateTimeOffset _nextUpdateCheck = DateTimeOffset.MinValue;
    private readonly Dictionary<string, (string ImageId, string? Version)> _knownImages = [];

    public ContainerStore(
        AppSettings settings,
        Func<NasProfile, IContainerSource> makeSource,
        IServiceProbe? probe = null,
        IDowntimeHistoryStore? historyStore = null,
        IExitNotifier? notifier = null,
        IImageRegistry? registry = null,
        bool requiresSshConfiguration = true,
        NasProfile? profile = null)
    {
        _settings = settings;
        _profile = profile ?? settings.Nases.FirstOrDefault() ?? new NasProfile();
        _makeSource = makeSource;
        _probe = probe ?? new ServiceProbe();
        _historyStore = historyStore ?? new InMemoryDowntimeHistoryStore();
        _notifier = notifier ?? new NullExitNotifier();
        _registry = registry ?? new DisabledImageRegistry();
        _requiresSshConfiguration = requiresSshConfiguration;
        History = _historyStore.Load();
    }

    public static IContainerSource SshSourceFor(NasProfile s) => new SshContainerSource
    {
        Destination = s.SshDestination.Trim(),
        AgentPath = s.AgentPath.Trim(),
        Mode = s.AgentMode,
        UseSudo = s.UseSudo,
        SshExecutable = string.IsNullOrWhiteSpace(s.SshExecutable) ? SshContainerSource.DefaultSshExecutable() : s.SshExecutable.Trim(),
    };

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);

    // ---- Derived state ----

    public IEnumerable<Container> VisibleContainers =>
        Containers.Where(c => !c.IsHidden && !_settings.HiddenContainers.Contains(_profile.Key(c.Name)));

    public IReadOnlyList<string> HiddenContainerNames => Names(_settings.HiddenContainers);

    public void Hide(Container c) { _settings.HiddenContainers.Add(_profile.Key(c.Name)); _settings.Save(); OnChanged(); }
    public void Unhide(string name) { _settings.HiddenContainers.Remove(_profile.Key(name)); _settings.Save(); OnChanged(); }

    /// <summary>This NAS's container names in a hidden or muted set.</summary>
    private List<string> Names(HashSet<string> keys)
    {
        var prefix = _profile.Key("");
        return keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Select(k => k[prefix.Length..])
            .Order(StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public IReadOnlyList<DowntimeEvent> EventsFor(string name) => History.Where(e => e.ContainerName == name).Reverse().ToList();
    public DowntimeEvent? LastExit(string name) => History.LastOrDefault(e => e.ContainerName == name && e.IsExit);

    public void ClearHistory() { _historyStore.Clear(); History = []; OnChanged(); }

    public IReadOnlyList<string> MutedContainerNames => Names(_settings.MutedContainers);
    public bool IsMuted(string name) => _settings.MutedContainers.Contains(_profile.Key(name));
    public void Mute(Container c) { _settings.MutedContainers.Add(_profile.Key(c.Name)); _settings.Save(); OnChanged(); }
    public void Unmute(string name) { _settings.MutedContainers.Remove(_profile.Key(name)); _settings.Save(); OnChanged(); }

    public void SendTestNotification() => _notifier.Post([new DowntimeEvent
    {
        ContainerName = "ballast-test",
        Kind = DowntimeKind.Exited,
        At = DateTimeOffset.Now,
        ExitCode = 137,
        Image = "ballast/test:latest",
    }]);

    public IReadOnlyList<Container> ActiveContainers => Sorted(VisibleContainers.Where(c => c.State.IsUp()));
    public IReadOnlyList<Container> StoppedContainers => Sorted(VisibleContainers.Where(c => !c.State.IsUp()));

    /// <summary>Compose stacks of containers that are meant to be up, loose ones last.</summary>
    public IReadOnlyList<ContainerGroup> GroupsOf(IEnumerable<Container> containers) =>
        containers.GroupBy(c => c.ComposeProject ?? "")
            .Select(g => new ContainerGroup(g.Key.Length == 0 ? "Other" : g.Key, Sorted(g)))
            .OrderBy(g => g.Name == "Other" ? 1 : 0)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>Status sorting puts whatever needs attention first, alphabetical within each status.</summary>
    public IReadOnlyList<Container> Sorted(IEnumerable<Container> containers) =>
        (_settings.SortOrder == ContainerSortOrder.Status
            ? containers.OrderByDescending(c => AssessmentFor(c).Status).ThenBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            : containers.OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        .ToList();

    public StatusAssessment AssessmentFor(Container c) =>
        Assessments.TryGetValue(c.Id, out var a) ? a : new StatusAssessment(ServiceStatus.Unknown, "No data yet");

    public ServiceEndpoint? PrimaryEndpoint(Container c) => Endpoints.TryGetValue(c.Id, out var e) ? e.FirstOrDefault() : null;
    public IReadOnlyList<ServiceEndpoint> AllEndpoints(Container c) => Endpoints.TryGetValue(c.Id, out var e) ? e : [];

    /// <summary>Worst status across everything that should be up; deliberately stopped containers don't count.</summary>
    public ServiceStatus OverallStatus =>
        !DataIsFresh ? ServiceStatus.Unknown : StatusResolver.Aggregate(VisibleContainers.Where(c => c.State.IsUp()).Select(AssessmentFor));

    public int ProblemCount => VisibleContainers.Count(c => NeedsAttention(c, AssessmentFor(c)));

    /// <summary>What the tray's problem count counts: a container meant to be up that isn't healthy.</summary>
    public static bool NeedsAttention(Container c, StatusAssessment a) => c.State.IsUp() && a.Status >= ServiceStatus.Degraded;

    /// <summary>This NAS's part of the tray dot: null before anything is known, and while it isn't set up.</summary>
    public ServiceStatus? TrayStatus =>
        LastError is { Kind: BallastErrorKind.NotConfigured } || (LastRefresh is null && LastError is null) ? null : OverallStatus;

    /// <summary>One line on where this NAS stands: "10 running, 2 need attention, 3 updates".</summary>
    public string Summary()
    {
        if (LastError is { Kind: BallastErrorKind.NotConfigured }) return "Not set up yet";
        if (LastRefresh is null) return "Connecting…";
        if (!DataIsFresh) return LastError?.Title ?? "Can't reach the NAS";
        return CountsText(ActiveContainers.Count, ProblemCount, AvailableUpdateCount);
    }

    public static string CountsText(int running, int problems, int updates)
    {
        var text = problems switch
        {
            0 => $"{running} running, all healthy",
            1 => $"{running} running, 1 needs attention",
            _ => $"{running} running, {problems} need attention",
        };
        if (updates > 0) text += updates == 1 ? ", 1 update" : $", {updates} updates";
        return text;
    }

    public bool IsBusy(Container c) => _busy.Contains(c.Id);

    // ---- Image updates ----

    public ImageUpdateStatus? UpdateStatusFor(Container c) =>
        _settings.ImageUpdateChecksEnabled && ImageUpdates.TryGetValue(c.Id, out var s) ? s : null;

    public int AvailableUpdateCount =>
        _settings.ImageUpdateChecksEnabled ? VisibleContainers.Count(c => ImageUpdates.TryGetValue(c.Id, out var s) && s.IsUpdate) : 0;

    /// <summary>Asks the registries about every image now, for the Settings button.</summary>
    public async Task CheckForUpdatesAsync()
    {
        if (!_settings.ImageUpdateChecksEnabled) return;
        await RunUpdateCheckAsync(askRegistries: true);
    }

    private async Task CheckForUpdatesIfDueAsync()
    {
        var due = _settings.ImageUpdateChecksEnabled && DateTimeOffset.Now >= _nextUpdateCheck;
        var recreated = !Containers.Select(c => c.Id).ToHashSet().SetEquals(_updateCheckedIds);
        if (!due && !recreated) return;
        await RunUpdateCheckAsync(askRegistries: due);
    }

    private async Task RunUpdateCheckAsync(bool askRegistries)
    {
        if (IsCheckingForUpdates) return;
        if (!_profile.IsConfigured && _requiresSshConfiguration) return;
        IsCheckingForUpdates = true;
        OnChanged();
        try
        {
            Dictionary<string, ContainerImage> images;
            try
            {
                images = await _makeSource(_profile).ImagesAsync();
                UpdateCheckError = null;
            }
            catch (Exception e)
            {
                UpdateCheckError = e as BallastException ?? new BallastException(BallastErrorKind.AgentFailed, e.Message, -1);
                _nextUpdateCheck = DateTimeOffset.Now + UpdateRetryInterval;
                _updateCheckedIds = Containers.Select(c => c.Id).ToHashSet();
                return;
            }

            RecordImageChanges(images);
            if (!_settings.ImageUpdateChecksEnabled)
            {
                _updateCheckedIds = Containers.Select(c => c.Id).ToHashSet();
                return;
            }

            var wanted = new Dictionary<ImageReference, HashSet<string>>();
            foreach (var c in Containers.Where(c => !c.UpdateCheckOptOut))
            {
                if (ImageReference.Parse(c.Image) is not { } reference) continue;
                if (!images.TryGetValue(c.Id, out var img) || img.Digests.Count == 0) continue;
                if (!wanted.TryGetValue(reference, out var set)) wanted[reference] = set = [];
                set.UnionWith(img.Digests);
            }

            if (askRegistries)
            {
                _remoteImages = await _registry.LookUpAsync(wanted);
                var now = DateTimeOffset.Now;
                LastUpdateCheck = now;
                var reachedAny = _remoteImages.Values.Any(r => r.Error is not { Kind: RegistryErrorKind.Network });
                _nextUpdateCheck = now + (reachedAny || wanted.Count == 0 ? UpdateCheckInterval : UpdateRetryInterval);
            }
            else
            {
                var unasked = wanted.Where(w => !_remoteImages.ContainsKey(w.Key)).ToDictionary(w => w.Key, w => w.Value);
                if (unasked.Count > 0)
                    foreach (var (k, v) in await _registry.LookUpAsync(unasked)) _remoteImages[k] = v;
            }

            var statuses = new Dictionary<string, ImageUpdateStatus>();
            foreach (var c in Containers.Where(c => !c.UpdateCheckOptOut))
            {
                if (ImageReference.Parse(c.Image) is not { } reference)
                {
                    statuses[c.Id] = ImageUpdateStatus.Unavailable("pinned to a digest");
                    continue;
                }
                if (!images.TryGetValue(c.Id, out var img)) continue;
                if (img.Digests.Count == 0)
                {
                    statuses[c.Id] = ImageUpdateStatus.Unavailable("built locally, so no registry digest");
                    continue;
                }
                if (!_remoteImages.TryGetValue(reference, out var remote)) continue;
                statuses[c.Id] = remote.Image is { } r
                    ? ImageUpdateResolver.Status(img.Digests.ToList(), r, c.RunningImageVersion)
                    : ImageUpdateStatus.Unavailable(remote.Error?.Reason ?? "unknown");
            }
            ImageUpdates = statuses;
            _updateCheckedIds = Containers.Select(c => c.Id).ToHashSet();
        }
        finally
        {
            IsCheckingForUpdates = false;
            OnChanged();
        }
    }

    /// <summary>Logs each container that's back under the same name on a different image.</summary>
    private void RecordImageChanges(Dictionary<string, ContainerImage> images)
    {
        var events = new List<DowntimeEvent>();
        foreach (var c in Containers)
        {
            if (!images.TryGetValue(c.Id, out var image)) continue;
            var version = c.RunningImageVersion;
            if (_knownImages.TryGetValue(c.Name, out var before) && before.ImageId != image.ImageId)
            {
                events.Add(new DowntimeEvent
                {
                    ContainerName = c.Name,
                    Kind = DowntimeKind.Updated,
                    At = c.StartedAt ?? DateTimeOffset.Now,
                    Image = c.Image,
                    FromVersion = before.Version,
                    ToVersion = version,
                });
            }
            _knownImages[c.Name] = (image.ImageId, version);
        }
        if (events.Count == 0) return;
        _historyStore.Append(events);
        History = _historyStore.Load();
    }

    // ---- Polling ----

    /// <summary>Backs off after repeated failures so a sleeping NAS isn't hammered all night.</summary>
    public TimeSpan CurrentPollInterval =>
        !_settings.AutoRefreshEnabled ? TimeSpan.FromSeconds(5)
        : TimeSpan.FromSeconds(ConsecutiveFailures >= 3 ? Math.Min(120, _settings.RefreshIntervalSeconds * 4) : _settings.RefreshIntervalSeconds);

    /// <summary>A refresh nobody asked for by hand. One already running is left to finish alone.</summary>
    public async Task RefreshAsync()
    {
        if (IsRefreshing) return;
        if (!_profile.IsConfigured && _requiresSshConfiguration)
        {
            LastError = new BallastException(BallastErrorKind.NotConfigured);
            DataIsFresh = false;
            OnChanged();
            return;
        }

        IsRefreshing = true;
        OnChanged();
        var task = PerformRefreshAsync();
        _inFlightRefresh = task;
        try { await task; }
        finally
        {
            _inFlightRefresh = null;
            IsRefreshing = false;
            OnChanged();
        }
    }

    /// <summary>A refresh the user asked for: waits out one in flight, then fetches again.</summary>
    public async Task RefreshNowAsync()
    {
        while (_inFlightRefresh is { } running)
        {
            try { await running; } catch { }
        }
        await RefreshAsync();
    }

    private async Task PerformRefreshAsync()
    {
        var source = _makeSource(_profile);
        var resolver = new HostResolver(_profile.EffectiveLanHost, _profile.RemoteHost, _profile.ReachabilityPort);
        var selectionTask = resolver.ResolveAsync();

        try
        {
            var output = await source.FetchAsync();
            HostSelection = await selectionTask;
            var notifiable = RecordTransitions(output.Containers);
            Containers = output.Containers;
            Warnings = output.Warnings;
            DataIsFresh = true;
            LastError = null;
            ConsecutiveFailures = 0;
            LastRefresh = DateTimeOffset.Now;

            RecomputeEndpoints();
            RecomputeAssessments();
            OnChanged();

            if (notifiable.Count > 0) _notifier.Post(notifiable);

            // Not awaited: asking a dozen registries shouldn't hold up the refresh.
            if (_updateCheckTask is null)
            {
                _updateCheckTask = RunDetached(async () =>
                {
                    try { await CheckForUpdatesIfDueAsync(); }
                    finally { _updateCheckTask = null; }
                });
            }

            await RunProbesAsync();
        }
        catch (Exception e)
        {
            HostSelection = await selectionTask;
            LastError = e as BallastException ?? new BallastException(BallastErrorKind.AgentFailed, e.Message, -1);
            ConsecutiveFailures++;
            LastRefresh = DateTimeOffset.Now;
            if (ConsecutiveFailures >= StaleAfterFailures)
            {
                DataIsFresh = false;
                _probes.Clear();
            }
            RecomputeAssessments();
        }
    }

    private static Task RunDetached(Func<Task> work) => work();

    /// <summary>
    /// Starts, stops or restarts a container, then refreshes so the result is seen, not inferred.
    /// Returns this action's own failure (null when it worked or was already busy): ActionError is shared,
    /// and another action may have reset it by the time this one finishes.
    /// </summary>
    public async Task<string?> PerformAsync(ContainerAction action, Container container)
    {
        if (!_busy.Add(container.Id)) return null;
        ActionError = null;
        _recentActions[container.Name] = DateTimeOffset.Now;
        OnChanged();
        string? error = null;
        try
        {
            await _makeSource(_profile).PerformAsync(action, container.Id);
        }
        catch (BallastException e)
        {
            ActionError = error = $"{action.Verb()} {container.DisplayName} failed — {e.Hint}";
        }
        catch (Exception e)
        {
            ActionError = error = $"{action.Verb()} {container.DisplayName} failed — {e.Message}";
        }
        finally
        {
            _busy.Remove(container.Id);
        }
        _recentActions[container.Name] = DateTimeOffset.Now;
        await RefreshNowAsync();
        return error;
    }

    /// <summary>
    /// One action on several containers in turn, such as a whole project. Before each turn every container not yet
    /// handled is stamped as the user's own, so a dependent that exits while an earlier one stops is a stop, not a crash.
    /// Returns each container's own failure.
    /// </summary>
    public async Task<IReadOnlyList<string>> PerformAllAsync(ContainerAction action, IReadOnlyList<Container> containers)
    {
        var failures = new List<string>();
        for (var i = 0; i < containers.Count; i++)
        {
            var now = DateTimeOffset.Now; // stamped again each turn: a long batch outlasts UserActionWindow
            foreach (var c in containers.Skip(i)) _recentActions[c.Name] = now;
            if (await PerformAsync(action, containers[i]) is { } error) failures.Add(error); // null when it worked or was already busy
        }
        return failures;
    }

    public void DismissActionError() { ActionError = null; OnChanged(); }

    /// <summary>A container's last log lines, by name, so a window follows it across a recreate.</summary>
    public Task<IReadOnlyList<LogLine>> LogsAsync(string containerName) => _makeSource(_profile).LogsAsync(containerName);

    public Task<Dictionary<string, ContainerStats>> StatsAsync() => _makeSource(_profile).StatsAsync();
    public Task<IReadOnlyList<DiskUsage>> DiskAsync() => _makeSource(_profile).DiskAsync();

    /// <summary>Runs the agent's check, for the Settings "Test connection" button.</summary>
    public async Task<(AgentCheck? Check, BallastException? Error)> TestConnectionAsync(NasProfile? candidate = null)
    {
        try { return (await _makeSource(candidate ?? _profile).CheckAsync(), null); }
        catch (BallastException e) { return (null, e); }
        catch (Exception e) { return (null, new BallastException(BallastErrorKind.AgentFailed, e.Message, -1)); }
    }

    // ---- Internals ----

    /// <summary>
    /// Diffs the fetched list against the last successful one, records what
    /// changed, and returns the events that should notify.
    /// </summary>
    private List<DowntimeEvent> RecordTransitions(IReadOnlyList<Container> fetched)
    {
        var now = DateTimeOffset.Now;
        _recentActions = _recentActions.Where(p => now - p.Value < UserActionWindow).ToDictionary(p => p.Key, p => p.Value);
        var events = DowntimeDetector.Events(_previousSnapshot, fetched, _recentActions.Keys.ToHashSet(), now);
        _previousSnapshot = DowntimeDetector.Snapshot(fetched);
        if (events.Count == 0) return [];

        _historyStore.Append(events);
        History = _historyStore.Load();

        if (!_settings.NotifyOnUnexpectedExit) return [];
        var optedOut = fetched.Where(c => c.NotifyOptOut).Select(c => c.Name).ToHashSet();
        return events.Where(e => e.IsNotifiable && !IsMuted(e.ContainerName) && !optedOut.Contains(e.ContainerName)).ToList();
    }

    private void RecomputeEndpoints()
    {
        var host = HostSelection?.Host ?? _profile.EffectiveLanHost;
        var byId = new Dictionary<string, Container>();
        foreach (var c in Containers) byId.TryAdd(c.Id, c);

        // First pass: sharers that match an owner's published port exactly claim it.
        var claimed = new Dictionary<string, HashSet<int>>();
        foreach (var c in Containers)
        {
            if (c.NetworkOwnerId is not { } ownerId || !byId.TryGetValue(ownerId, out var owner)) continue;
            var matched = ServiceUrlResolver.MatchedOwnerPorts(c, owner);
            if (matched.Count == 0) continue;
            if (!claimed.TryGetValue(ownerId, out var set)) claimed[ownerId] = set = [];
            set.UnionWith(matched);
        }

        var endpoints = new Dictionary<string, IReadOnlyList<ServiceEndpoint>>();
        foreach (var c in Containers)
        {
            var ownerId = c.NetworkOwnerId;
            var owner = ownerId is not null && byId.TryGetValue(ownerId, out var o) ? o : null;
            endpoints[c.Id] = ServiceUrlResolver.Endpoints(c, host, owner,
                ownerId is not null && claimed.TryGetValue(ownerId, out var set) ? set : null);
        }
        Endpoints = endpoints;
    }

    private void RecomputeAssessments()
    {
        var result = new Dictionary<string, StatusAssessment>();
        foreach (var c in Containers)
            result[c.Id] = StatusResolver.Assess(c, _probes.GetValueOrDefault(c.Id), DataIsFresh);
        Assessments = result;
    }

    private async Task RunProbesAsync()
    {
        if (!_settings.ProbeEnabled || !DataIsFresh)
        {
            _probes.Clear();
            RecomputeAssessments();
            OnChanged();
            return;
        }

        var targets = new Dictionary<string, Uri>();
        foreach (var c in Containers.Where(c => c.State.IsUp() && !c.IsHidden))
        {
            if (PrimaryEndpoint(c) is not { IsProbeable: true } endpoint)
            {
                _probes[c.Id] = ProbeOutcome.Skipped("no HTTP endpoint");
                continue;
            }
            targets[c.Id] = endpoint.Url;
        }

        var results = await _probe.ProbeAsync(targets);
        foreach (var (id, outcome) in results)
            if (Containers.Any(c => c.Id == id)) _probes[id] = outcome;
        RecomputeAssessments();
        OnChanged();
    }
}
