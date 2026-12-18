// Ballast for Windows — GPL-3.0.

using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Ballast.Windows;

/// <summary>One NAS while Ballast runs: its store, and what the app keeps about it besides.</summary>
internal sealed class NasSession(NasProfile profile)
{
    public NasProfile Profile { get; } = profile;
    public ContainerStore Store { get; set; } = null!;
    public string Name => Profile.DisplayName;
    /// <summary>CPU and memory by container id, read only while the popup is open.</summary>
    public IReadOnlyDictionary<string, ContainerStats> Stats { get; set; } = new Dictionary<string, ContainerStats>();
    public DateTimeOffset NextPoll { get; set; } = DateTimeOffset.MinValue;
    public DateTimeOffset? ExtrasAfter { get; set; }
    public bool FetchingStats { get; set; }
    /// <summary>The NAS's docker path, asked once per session per destination.</summary>
    public (string Destination, string DockerPath)? Docker { get; set; }
    public bool OpeningShell { get; set; }
    /// <summary>Projects with a batch running, so their header menu stays disabled for the whole batch.</summary>
    public HashSet<string> BusyProjects { get; } = [];
}

/// <summary>The tray icon, the refresh loop and the windows hanging off them.</summary>
internal sealed class TrayApp : ApplicationContext
{
    public bool Demo { get; }
    public AppSettings Settings { get; }
    /// <summary>A session per NAS, in the settings' order. Never empty: a blank one stands in before the first setup.</summary>
    public IReadOnlyList<NasSession> Sessions => _sessions;
    /// <summary>With more than one NAS, the popup has a section per NAS and texts say which NAS they mean.</summary>
    public bool SeveralNases => _sessions.Count > 1;
    public const string DemoBackupId = "demobackupnas";
    private readonly bool _twoNases;
    private readonly Dictionary<string, DemoContainerSource> _demoSources = [];

    /// <summary>A demo NAS's one source, so the smoke test can switch it off: <c>--demo --two</c>'s backup-nas, or the usual one.</summary>
    public DemoContainerSource DemoSource(NasProfile nas)
    {
        if (!_demoSources.TryGetValue(nas.Id, out var source))
            _demoSources[nas.Id] = source = nas.Id == DemoBackupId && _twoNases ? DemoContainerSource.Backup() : new DemoContainerSource();
        return source;
    }

    private readonly List<NasSession> _sessions = [];
    private NasProfile? _blank; // stands in while there is no NAS yet; never saved
    private readonly string _dir;
    private readonly IImageRegistry _imageRegistry;
    private readonly NotifyIcon _tray;
    private readonly Notifier _notifier;
    private readonly System.Windows.Forms.Timer _poll = new();
    private readonly HotkeyWindow _hotkey = new();
    private readonly Control _ui = new();
    private readonly EventWaitHandle _showSignal;
    private readonly RegistryClient? _registry;
    private readonly HttpClient? _github;
    private readonly HttpClient? _homeAssistant; // null in demo mode, which never sends
    private readonly ToolStripMenuItem _downloadItem = new() { Visible = false };
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private bool _checkingApp;
    /// <summary>A Ballast release newer than this one, once GitHub has said so.</summary>
    public AppRelease? NewerRelease { get; private set; }
    private PopupForm? _popup;
    private SettingsForm? _settingsForm;
    private SetupWizardForm? _setupForm;
    private HistoryForm? _historyForm;
    private readonly Dictionary<string, LogsForm> _logsForms = [];
    private Icon? _currentIcon;
    private (ServiceStatus? Status, int Problems, bool Busy, int Size) _iconKey = (null, -1, false, 0);
    private bool _quitting;
    private DateTime _popupClosedAt;
    // Demo mode's known_hosts. It lasts as long as the app, so a second run finds the pretend NAS already trusted.
    private readonly FakeLocalSsh _demoSsh = new() { Delay = DemoPace };
    private static readonly TimeSpan DemoPace = TimeSpan.FromMilliseconds(350); // slow enough to watch each step
    private readonly DiskWatch _diskWatch = new();
    // An agent from before 1.3 answers stats and disk with usage: logged once, never a banner.
    private readonly QuietFetch _quiet = new(e => Log.Write("CPU, memory and disk", e));
    private int DiskThreshold => Math.Clamp(Settings.DiskWarningPercent, 50, 99);

    /// <summary>The tray dot as last drawn, for the smoke test.</summary>
    public ServiceStatus? TrayStatus => _iconKey.Status;
    public int TrayProblems => _iconKey.Problems;
    public string TrayText => _tray.Text;
    public (string Title, string[] Arguments) LastNotification => _notifier.Last;

    public TrayApp(bool demo, bool twoNases = false)
    {
        Demo = demo;
        _ = _ui.Handle; // a hidden window to marshal background signals onto the UI thread

        _dir = AppSettings.DefaultDirectory(demo);
        AppSettings.ReportError = Log.Write;
        Settings = AppSettings.Load(Path.Combine(_dir, "settings.json"));
        if (demo)
        {
            // The demo's containers need no connection, but its links and its first setup run want an address to show.
            if (!Settings.IsConfigured) Settings.Nases = [new NasProfile { SshDestination = "demo@nas.local" }];
            // --two's second NAS is for that run only: a later --demo has one again.
            Settings.Nases.RemoveAll(n => n.Id == DemoBackupId);
            if (twoNases)
            {
                Settings.Nases.Add(new NasProfile { Id = DemoBackupId, Name = "backup-nas", SshDestination = "demo@backup-nas", NasType = NasType.Synology });
                _twoNases = true;
            }
            _imageRegistry = new DemoImageRegistry();
        }
        else
        {
            _imageRegistry = _registry = new RegistryClient();
            _github = new HttpClient();
            _homeAssistant = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }); // the payload goes to that URL only
        }

        _tray = new NotifyIcon { Text = "Ballast", Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) TogglePopup(); };
        _tray.BalloonTipClicked += (_, _) => ShowPopup();
        _tray.ContextMenuStrip = BuildTrayMenu();
        _notifier = new Notifier(_tray, OnNotificationClicked);
        SyncSessions();
        ApplyKnownRelease();
        UpdateTrayIcon();

        _poll.Tick += async (_, _) => await PollAsync();
        _poll.Interval = 1000;
        _poll.Start();

        _hotkey.Pressed += (_, _) => TogglePopup();
        ApplyHotkey();
        ApplyStartWithWindows();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, SingleInstance.EventName(demo));
        var waiter = new Thread(() =>
        {
            while (_showSignal.WaitOne())
            {
                if (_quitting) return;
                try { _ui.BeginInvoke(ShowPopup); } catch { return; }
            }
        })
        { IsBackground = true, Name = "Ballast show signal" };
        waiter.Start();

        if (!Settings.IsConfigured || !Settings.HasCompletedOnboarding)
            _ui.BeginInvoke(() => ShowSetup());
    }

    /// <summary>
    /// A session per NAS in the settings, in their order, each started with a refresh. Sessions of NASes
    /// that are gone stop, with their disk state and their log windows.
    /// </summary>
    private void SyncSessions()
    {
        if (Settings.Nases.Count > 0) _blank = null;
        List<NasProfile> profiles = Settings.Nases.Count > 0 ? Settings.Nases : [_blank ??= new NasProfile()];
        var old = _sessions.ToDictionary(s => s.Profile); // by reference: the store holds that object
        _sessions.Clear();
        foreach (var p in profiles) _sessions.Add(old.Remove(p, out var kept) ? kept : NewSession(p));
        foreach (var gone in old.Values)
        {
            _diskWatch.Forget(gone.Profile.Id);
            foreach (var (_, form) in _logsForms.Where(l => l.Key.StartsWith(gone.Profile.Key(""), StringComparison.Ordinal)).ToList()) form.Close();
        }
    }

    private NasSession NewSession(NasProfile profile)
    {
        var session = new NasSession(profile);
        session.Store = new ContainerStore(
            Settings,
            Demo ? DemoSource : ContainerStore.SshSourceFor,
            historyStore: Demo
                ? new InMemoryDowntimeHistoryStore(profile.Id == DemoBackupId ? DemoHistory.Backup(DateTimeOffset.Now) : DemoHistory.Events(DateTimeOffset.Now))
                : new FileDowntimeHistoryStore(Path.Combine(_dir, profile.HistoryFileName)),
            notifier: new ExitRelay(events => Post(session, events)),
            registry: _imageRegistry,
            requiresSshConfiguration: !Demo,
            profile: profile);
        session.Store.Changed += (_, _) => OnStoreChanged(session);
        _ = session.Store.RefreshAsync();
        return session;
    }

    /// <summary>Hands a store's notifications to the app with the NAS they came from.</summary>
    private sealed class ExitRelay(Action<IReadOnlyList<DowntimeEvent>> post) : IExitNotifier
    {
        public void Post(IReadOnlyList<DowntimeEvent> events) => post(events);
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Ballast", null, (_, _) => ShowPopup()).Font = new Font(menu.Font, FontStyle.Bold);
        menu.Items.Add("Refresh now", null, async (_, _) => await RefreshAllNowAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("History…", null, (_, _) => ShowHistory());
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add("Set up…", null, (_, _) => ShowSetup());
        _downloadItem.Click += (_, _) => OpenNewerRelease();
        menu.Items.Add(_downloadItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Demo ? "Quit Ballast (demo)" : "Quit Ballast", null, (_, _) => Quit());
        return menu;
    }

    // ---- Refresh loop ----

    /// <summary>Each NAS on its own clock, so one that doesn't answer backs off alone.</summary>
    private async Task PollAsync()
    {
        _ = CheckForAppUpdateAsync();
        if (!Settings.AutoRefreshEnabled && _popup is not { Visible: true })
        {
            _ = HomeAssistantAfterPollAsync(refreshed: false); // the heartbeat goes on
            return;
        }
        var now = DateTimeOffset.Now;
        var due = _sessions.Where(s => now >= s.NextPoll).ToList();
        foreach (var s in due)
        {
            // With the popup open, refresh at least every 10s so what you're looking at is current.
            var interval = s.Store.CurrentPollInterval;
            if (_popup is { Visible: true } && interval > TimeSpan.FromSeconds(10)) interval = TimeSpan.FromSeconds(10);
            s.NextPoll = now + interval;
        }
        await Task.WhenAll(due.Select(s => s.Store.RefreshAsync()));
        _ = HomeAssistantAfterPollAsync(refreshed: due.Count > 0);
    }

    /// <summary>A refresh of every NAS the user asked for.</summary>
    public Task RefreshAllNowAsync() => Task.WhenAll(_sessions.ToList().Select(s => s.Store.RefreshNowAsync()));

    private static Version RunningVersion => typeof(TrayApp).Assembly.GetName().Version ?? new Version(0, 0);

    /// <summary>A minute after start at the earliest, then once a day. Never in demo mode.</summary>
    private async Task CheckForAppUpdateAsync()
    {
        if (_github is null || !Settings.CheckForAppUpdates || _checkingApp) return;
        var now = DateTimeOffset.Now;
        if (now - _startedAt < TimeSpan.FromSeconds(60)) return;
        if (Settings.LastAppUpdateCheck is { } last && now - last < TimeSpan.FromHours(24)) return;

        _checkingApp = true;
        try
        {
            var latest = await AppUpdateCheck.FetchLatestAsync(_github, CancellationToken.None);
            if (_quitting) return;
            // A failed check waits for the next day too, rather than asking again every second.
            Settings.LastAppUpdateCheck = now;
            if (latest is not null)
            {
                Settings.KnownAppReleaseTag = latest.Tag;
                Settings.KnownAppReleaseUrl = latest.PageUrl.AbsoluteUri;
            }
            ApplyKnownRelease();
            if (NewerRelease is { } release && Settings.NotifiedAppVersion != release.Version.ToString(3))
            {
                var version = release.Version.ToString(3);
                Settings.NotifiedAppVersion = version;
                NotifyRelease(version);
            }
            Settings.Save();
        }
        catch (Exception e)
        {
            Log.Write("Check for a new Ballast", e);
        }
        finally
        {
            _checkingApp = false;
        }
    }

    /// <summary>Shows the saved latest release in the tray menu and popup, if it's newer than this Ballast and the check is on.</summary>
    private void ApplyKnownRelease()
    {
        var known = Demo || !Settings.CheckForAppUpdates ? null : AppUpdateCheck.Create(Settings.KnownAppReleaseTag, Settings.KnownAppReleaseUrl);
        NewerRelease = known is not null && AppUpdateCheck.IsNewer(RunningVersion, known) ? known : null;
        _downloadItem.Visible = NewerRelease is not null;
        if (NewerRelease is not null) _downloadItem.Text = $"Download Ballast {NewerRelease.Version.ToString(3)}…";
        _popup?.Render();
    }

    public void OpenNewerRelease()
    {
        if (NewerRelease is null) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(NewerRelease.PageUrl.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception e) { Log.Write("Open the release page", e); }
    }

    // ---- Home Assistant ----

    private bool _haSending;
    private string? _haSignature;
    private DateTimeOffset? _haSent;
    private DateTimeOffset _haTried = DateTimeOffset.MinValue;
    private string? _haLoggedFailure;

    private string? _haStatus;

    /// <summary>The one line the Home Assistant tab shows: the last try, or why nothing is sent.</summary>
    public string HomeAssistantStatus
    {
        get => _haStatus ?? (Settings.HomeAssistantEnabled && !HomeAssistantBridge.IsValidWebhookUrl(Settings.HomeAssistantWebhookUrl)
            ? "Not sending: the webhook URL isn't valid" : "Nothing sent yet");
        private set => _haStatus = value;
    }

    /// <summary>What the webhook gets: every NAS that is set up, as the tray and the popup see it.</summary>
    public string HomeAssistantPayload() => HomeAssistantBridge.BuildPayload(
        _sessions.Where(s => s.Profile.IsConfigured).Select(s => NasSnapshot.Of(s.Name, s.Store, _diskWatch.Disks(s.Profile.Id))).ToList(),
        DateTimeOffset.Now, RunningVersion.ToString(3));

    /// <summary>After a refresh round, and every 5 minutes without one: sent when the state changed or for the heartbeat.</summary>
    private async Task HomeAssistantAfterPollAsync(bool refreshed)
    {
        if (_homeAssistant is null || !Settings.HomeAssistantEnabled || !Settings.IsConfigured) return;
        if (!HomeAssistantBridge.IsValidWebhookUrl(Settings.HomeAssistantWebhookUrl)) return;
        if (!refreshed && DateTimeOffset.Now - _haTried < HomeAssistantBridge.Heartbeat) return;
        // A NAS still on its first refresh (after start, or just added) would go out as unreachable.
        if (!HomeAssistantBridge.AllAnswered(_sessions.Where(s => s.Profile.IsConfigured).Select(s => s.Store))) return;
        await SendToHomeAssistantAsync(Settings.HomeAssistantWebhookUrl.Trim(), force: false);
    }

    /// <summary>Settings' "Send a test": now, to the URL typed there. Demo mode says why it doesn't.</summary>
    public async Task SendHomeAssistantTestAsync(string url)
    {
        if (_homeAssistant is null)
            HomeAssistantStatus = "Demo mode doesn't send anything; with a real NAS, this sends your containers' state to the webhook now";
        else if (!HomeAssistantBridge.IsValidWebhookUrl(url))
            HomeAssistantStatus = "Enter the webhook URL first";
        else
        {
            await SendToHomeAssistantAsync(url.Trim(), force: true);
            return;
        }
        _settingsForm?.ShowHomeAssistantStatus();
    }

    /// <summary>Started and not awaited, so nothing may escape it. One at a time; the network part off the UI thread.</summary>
    private async Task SendToHomeAssistantAsync(string url, bool force)
    {
        if (_haSending)
        {
            if (!force) return;
            HomeAssistantStatus = "A send is already under way"; // the test button deserves an answer
            _settingsForm?.ShowHomeAssistantStatus();
            return;
        }
        _haSending = true;
        try
        {
            var payload = HomeAssistantPayload(); // the stores are read here, on the UI thread
            var signature = HomeAssistantBridge.Signature(payload);
            var now = DateTimeOffset.Now;
            if (!force && !HomeAssistantBridge.IsDue(_haSignature, _haSent, signature, now)) return;
            if (!force) _haTried = now;
            var client = _homeAssistant!;
            await Task.Run(() => HomeAssistantBridge.SendAsync(client, url, payload));
            // A test may go to a URL not saved yet: it doesn't stand in for a send to the saved one.
            if (!force) (_haSignature, _haSent) = (signature, now);
            _haLoggedFailure = null;
            HomeAssistantStatus = $"Last sent {now.LocalDateTime:t}";
        }
        catch (Exception e)
        {
            var reason = e switch
            {
                OperationCanceledException => "no answer within 10 seconds",
                HttpRequestException { StatusCode: { } code } => $"Home Assistant answered {(int)code} ({code})",
                HttpRequestException { InnerException: { } inner } => inner.Message,
                _ => e.Message,
            };
            HomeAssistantStatus = $"Last try failed: {reason}";
            if (reason != _haLoggedFailure) Log.Write("Send to Home Assistant", e); // once per reason, not every refresh
            _haLoggedFailure = reason;
        }
        finally
        {
            _haSending = false;
            _settingsForm?.ShowHomeAssistantStatus();
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        // After sleep the network takes a moment; refresh soon rather than wait out the interval.
        if (e.Mode != PowerModes.Resume) return;
        _ui.BeginInvoke(() => { foreach (var s in _sessions) s.NextPoll = DateTimeOffset.Now + TimeSpan.FromSeconds(5); });
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        _ui.BeginInvoke(() =>
        {
            _iconKey = (null, -1, false, 0);
            UpdateTrayIcon();
            _popup?.ApplyTheme();
        });
    }

    private void OnStoreChanged(NasSession session)
    {
        if (!_sessions.Contains(session)) return; // a removed NAS's last refresh finishing
        // Each refresh that worked, whoever started it, is followed by stats (popup open) and, now and then, disk.
        var store = session.Store;
        if (store.LastRefresh is { } at && at != session.ExtrasAfter && store.LastError is null)
        {
            session.ExtrasAfter = at;
            _ = RefreshExtrasAsync(session);
        }
        if (_pendingClick is { } click && (SessionFor(NotificationArgument.Parse(click).NasId) is not { } target || FirstRefreshDone(target)))
        {
            _pendingClick = null;
            OnNotificationClicked(click);
        }
        ShowChanges();
    }

    private void ShowChanges()
    {
        UpdateTrayIcon();
        _popup?.Render();
        _historyForm?.Reload();
    }

    /// <summary>Started and not awaited, so nothing may escape it.</summary>
    private async Task RefreshExtrasAsync(NasSession session)
    {
        try
        {
            await FetchStatsAsync(session);
            var id = session.Profile.Id;
            if (!_diskWatch.TryBegin(id, DateTimeOffset.Now)) return;
            if (await _quiet.RunAsync(session.Store.DiskAsync) is not { } disks || _quitting || !_sessions.Contains(session)) return;
            foreach (var full in _diskWatch.Update(id, disks, DiskThreshold)) NotifyDiskFull(session, full);
            _popup?.Render();
        }
        catch (Exception e)
        {
            Log.Write("CPU, memory and disk", e);
        }
    }

    private async Task FetchStatsAsync(NasSession session)
    {
        if (_popup is not { Visible: true } || session.FetchingStats || session.Store.LastError is not null) return;
        session.FetchingStats = true;
        try
        {
            var stats = await _quiet.RunAsync(session.Store.StatsAsync);
            if (_quitting || _popup is not { Visible: true }) return;
            session.Stats = stats ?? new Dictionary<string, ContainerStats>(); // none shown rather than old figures
            _popup.Render();
        }
        catch (Exception e) { Log.Write("CPU and memory", e); } // ShowPopup doesn't await this either
        finally { session.FetchingStats = false; }
    }

    /// <summary>A NAS's filesystems at or over the warning threshold, from its last disk check.</summary>
    public IReadOnlyList<DiskUsage> FullDisks(NasSession session) => _diskWatch.Full(session.Profile.Id, DiskThreshold);

    /// <summary>The popup's disk lines, each with its NAS's name when there is more than one.</summary>
    public IReadOnlyList<string> FullDiskLines =>
        _sessions.SelectMany(s => FullDisks(s).Select(d => SeveralNases ? $"{s.Name}: {DiskFullText(d)}" : DiskFullText(d))).ToList();

    /// <summary>"/share/CACHEDEV1_DATA is 93% full, 120 GB free"</summary>
    public static string DiskFullText(DiskUsage d) =>
        $"{d.Mount} is {Math.Round(d.Fraction * 100):0}% full, {ByteSize.Format(Math.Max(0, d.SizeBytes - d.UsedBytes))} free";

    private void UpdateTrayIcon()
    {
        var status = NasOverview.TrayStatus(_sessions.Select(s => s.Store).ToList());
        var busy = status is null && _sessions.Any(s => s.Store.IsRefreshing && s.Store.LastRefresh is null);
        var size = SystemInformation.SmallIconSize.Width;
        var key = (status, _sessions.Sum(s => s.Store.ProblemCount), busy, size);
        if (key != _iconKey)
        {
            _iconKey = key;
            var icon = TrayIconRenderer.Render(status, key.Item2, busy, size);
            _tray.Icon = icon;
            _currentIcon?.Dispose();
            _currentIcon = icon;
        }
        _tray.Text = NasOverview.Tooltip(Demo, _sessions.Select(s => (s.Name, s.Store.Summary())).ToList());
    }

    /// <summary>All NASes in one line, for the popup.</summary>
    public string Summary() => NasOverview.Summary(_sessions.Select(s => s.Store).ToList());

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    // ---- Windows ----

    public void TogglePopup()
    {
        if (_popup is { Visible: true }) { _popup.Hide(); return; }
        // A click on the tray icon first deactivates (and hides) the popup; don't reopen it at once.
        if ((DateTime.Now - _popupClosedAt).TotalMilliseconds < 300) return;
        ShowPopup();
    }

    public void ShowPopup()
    {
        if (_popup is null || _popup.IsDisposed)
        {
            _popup = new PopupForm(this);
            _popup.VisibleChanged += (_, _) =>
            {
                if (_popup is { Visible: true }) return;
                _popupClosedAt = DateTime.Now;
                foreach (var s in _sessions) s.Stats = new Dictionary<string, ContainerStats>(); // read afresh at the next open
            };
        }
        _popup.ShowNearTray();
        foreach (var s in _sessions)
        {
            if (s.Store.LastRefresh is null || DateTimeOffset.Now - s.Store.LastRefresh > TimeSpan.FromSeconds(10))
                _ = s.Store.RefreshAsync(); // stats follow it
            else
                _ = FetchStatsAsync(s);
        }
    }

    public void ShowSettings()
    {
        _popup?.Hide();
        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.Activate();
            return;
        }
        _settingsForm = new SettingsForm(this);
        _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        _settingsForm.Show();
        _settingsForm.Activate();
    }

    /// <summary>Setup for the first NAS, or for a new one when there is none yet.</summary>
    public void ShowSetup() => ShowSetup(Settings.Nases.FirstOrDefault());

    /// <summary>Setup for this NAS; null sets up a new one, which is added when it finishes.</summary>
    public void ShowSetup(NasProfile? nas)
    {
        _popup?.Hide();
        if (_setupForm is { IsDisposed: false })
        {
            _setupForm.Activate();
            return;
        }
        _setupForm = new SetupWizardForm(this, nas);
        _setupForm.FormClosed += (_, _) =>
        {
            _setupForm = null;
            // The demo shows its sample containers next time, set up or not. Its settings are its own.
            if (Demo && !Settings.HasCompletedOnboarding)
            {
                Settings.HasCompletedOnboarding = true;
                Settings.Save();
            }
        };
        _setupForm.Show();
        _setupForm.Activate();
    }

    /// <summary>
    /// What one run of the setup wizard works with: Windows' own OpenSSH files and the check a refresh
    /// makes, or in demo mode a NAS that isn't there, which refuses the password "wrong" and has no Docker for "no-docker".
    /// The request is null when the user signs in with a key that already works; the demo NAS then refuses a destination with "wrong" in it.
    /// </summary>
    public SetupRunner NewSetupRunner(SetupRequest? request)
    {
        if (!Demo)
            return new SetupRunner(
                new SshNetConnector(),
                new LocalSsh(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
                (settings, _) => ContainerStore.SshSourceFor(settings).CheckAsync(),
                async (settings, _) => (await ContainerStore.SshSourceFor(settings).FetchAsync()).Containers.Count);

        return new SetupRunner(
            new FakeNasConnector(wrongPassword: request?.Password == "wrong") { Delay = DemoPace },
            _demoSsh,
            async (settings, ct) =>
            {
                await Task.Delay(DemoPace, ct);
                if (request is null && settings.SshDestination.Contains("wrong", StringComparison.OrdinalIgnoreCase))
                    throw new BallastException(BallastErrorKind.SshAuthFailed, $"{settings.SshDestination}: Permission denied (publickey).");
                if (request?.Password == "no-docker") throw new BallastException(BallastErrorKind.DockerNotFound, "sh: docker: not found");
                return new AgentCheck(AgentOutputParser.SupportedProtocolVersion, "/usr/bin/docker", "27.1", settings.AgentPath, 0);
            },
            (_, _) => Task.FromResult<int?>(10))
        {
            Resolves = (_, _) => Task.FromResult(true), // the demo looks nothing up
        };
    }

    /// <summary>
    /// Called by the setup wizard once its check passed: keeps the connection it set up. A NAS set up again
    /// changes in place (same id: its store holds that object); a new one joins the list.
    /// </summary>
    public void SetupFinished(NasProfile found)
    {
        if (Settings.Nases.FirstOrDefault(n => n.Id == found.Id) is { } nas)
        {
            nas.Name = found.Name;
            nas.NasType = found.NasType;
            nas.SshDestination = found.SshDestination;
            nas.LanHost = found.LanHost;
            nas.AgentMode = found.AgentMode;
            nas.AgentPath = found.AgentPath;
            nas.UseSudo = found.UseSudo;
            nas.ReachabilityPort = found.ReachabilityPort;
            ForgetDisks(nas.Id); // it may be another NAS now
        }
        else Settings.Nases.Add(found);
        Settings.HasCompletedOnboarding = true;
        Settings.Save();
        // An open Settings window still shows the old connection, and its Save would put that back.
        _settingsForm?.Close();
        SettingsChanged();
    }

    /// <summary>Takes a NAS off the list, with its hidden and muted containers. Its history file stays on disk.</summary>
    public void RemoveNas(NasProfile nas)
    {
        Settings.Nases.Remove(nas);
        var prefix = nas.Key("");
        Settings.HiddenContainers.RemoveWhere(k => k.StartsWith(prefix, StringComparison.Ordinal));
        Settings.MutedContainers.RemoveWhere(k => k.StartsWith(prefix, StringComparison.Ordinal));
        Settings.Save();
        SettingsChanged();
    }

    /// <summary>Drops a NAS's disk readings and notified mounts, for a connection that now points elsewhere.</summary>
    public void ForgetDisks(string nasId) => _diskWatch.Forget(nasId);

    public void ShowHistory()
    {
        _popup?.Hide();
        if (_historyForm is { IsDisposed: false })
        {
            _historyForm.Activate();
            return;
        }
        _historyForm = new HistoryForm(this);
        _historyForm.FormClosed += (_, _) => _historyForm = null;
        _historyForm.Show();
        _historyForm.Activate();
    }

    /// <summary>One log window per container: asking again brings the open one forward.</summary>
    public void ShowLogs(NasSession nas, Container c)
    {
        _popup?.Hide();
        var key = nas.Profile.Key(c.Name);
        if (_logsForms.TryGetValue(key, out var open) && !open.IsDisposed)
        {
            if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
            open.Activate();
            return;
        }
        var name = c.Name;
        var store = nas.Store;
        var form = new LogsForm(Theme.Current(), SeveralNases ? $"{c.DisplayName} on {nas.Name}" : c.DisplayName, () => store.LogsAsync(name));
        form.FormClosed += (_, _) => _logsForms.Remove(key);
        _logsForms[key] = form;
        form.Show();
        form.Activate();
    }

    /// <summary>
    /// The user's own interactive ssh into the container, in Windows Terminal when it is there.
    /// Not an agent call: the agent never runs exec.
    /// </summary>
    public async Task OpenShellAsync(NasSession nas, Container c)
    {
        _popup?.Hide();
        if (Demo)
        {
            MessageBox.Show("Demo mode has no NAS to open a shell on.", "Ballast", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var profile = nas.Profile;
        var destination = profile.SshDestination.Trim();
        if (nas.Docker?.Destination != destination)
        {
            if (nas.OpeningShell) return; // a second click while the first one asks the NAS
            nas.OpeningShell = true;
            _tray.Text = "Ballast: connecting to open a shell…";
            try
            {
                var (check, error) = await nas.Store.TestConnectionAsync();
                if (check is null) { ShowShellError(error!); return; }
                nas.Docker = (destination, check.DockerPath);
            }
            finally
            {
                nas.OpeningShell = false;
                UpdateTrayIcon(); // the usual tooltip again
            }
        }
        try
        {
            var ssh = string.IsNullOrWhiteSpace(profile.SshExecutable) ? SshContainerSource.DefaultSshExecutable() : profile.SshExecutable.Trim();
            var terminal = WindowsTerminal();
            var (file, args) = ShellCommand.Build(ssh, destination, SshContainerSource.IdentityFiles(), profile.UseSudo,
                nas.Docker!.Value.DockerPath, c.Name, terminal);
            // Shell execute, so plain ssh gets a console window of its own; through cmd, so a failure stays readable.
            var keepOpen = terminal is null ? ShellCommand.KeepOpenCommandLine(file, args) : null;
            var start = keepOpen is not null
                ? new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), keepOpen) { UseShellExecute = true }
                : new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true };
            if (keepOpen is null) foreach (var a in args) start.ArgumentList.Add(a);
            System.Diagnostics.Process.Start(start);
        }
        catch (BallastException e) { ShowShellError(e); }
        catch (Exception e)
        {
            Log.Write("Open a shell", e);
            MessageBox.Show($"Couldn't start ssh.\n\nDetails: {e.Message}", "Ballast", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // Worded like Settings' Test connection.
    private static void ShowShellError(BallastException e) =>
        MessageBox.Show($"{e.Title}.\n{e.Hint}" + (string.IsNullOrWhiteSpace(e.Detail) ? "" : $"\n\nDetails: {e.Detail}"),
            "Ballast", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static string? WindowsTerminal()
    {
        var wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
        return File.Exists(wt) ? wt : null;
    }

    public static bool IsProjectBusy(NasSession nas, string project) => nas.BusyProjects.Contains(project);

    /// <summary>
    /// The project's containers shown, one after another through the same per-container action
    /// (each row shows its own busy state); every failure in one message at the end.
    /// </summary>
    public static async Task PerformAllAsync(NasSession nas, string project, ContainerAction action, IReadOnlyList<Container> containers)
    {
        if (!nas.BusyProjects.Add(project)) return;
        IReadOnlyList<string> failures;
        try { failures = await nas.Store.PerformAllAsync(action, containers); }
        finally { nas.BusyProjects.Remove(project); }
        if (failures.Count == 0) return;
        // The banner shows one failure; clear it only when it is one of these, which the message lists.
        if (nas.Store.ActionError is { } shown && failures.Contains(shown)) nas.Store.DismissActionError();
        MessageBox.Show(string.Join("\n", failures), "Ballast", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>Called by the Settings window after saving, and after setup or a NAS removed.</summary>
    public void SettingsChanged()
    {
        ApplyHotkey();
        ApplyStartWithWindows();
        ApplyKnownRelease();
        SyncSessions();
        foreach (var s in _sessions) s.NextPoll = DateTimeOffset.MinValue;
        _haSignature = null; // a new URL, or one just turned on, hears from the next refresh
        if (Settings.HomeAssistantEnabled && !HomeAssistantBridge.IsValidWebhookUrl(Settings.HomeAssistantWebhookUrl)) _haStatus = null; // says why nothing goes
        _iconKey = (null, -1, false, 0);
        _ = RefreshAllNowAsync();
        ShowChanges();
    }

    private void ApplyHotkey()
    {
        if (!_hotkey.Register(Settings.Hotkey) && !string.IsNullOrWhiteSpace(Settings.Hotkey))
            _tray.ShowBalloonTip(4000, "Ballast", $"The shortcut {Settings.Hotkey} is taken by another app. Pick another in Settings.", ToolTipIcon.Warning);
    }

    private void ApplyStartWithWindows()
    {
        if (Demo) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (Settings.StartWithWindows) key.SetValue("Ballast", $"\"{Environment.ProcessPath}\"");
            else if (key.GetValue("Ballast") is not null) key.DeleteValue("Ballast");
        }
        catch (Exception e)
        {
            Log.Write("Start with Windows", e);
        }
    }

    // ---- Notifications ----

    private void Post(NasSession nas, IReadOnlyList<DowntimeEvent> events)
    {
        if (!Settings.NotifyOnUnexpectedExit || !_sessions.Contains(nas)) return; // not for a removed NAS's last refresh
        var wanted = events.Where(e => e.IsNotifiable && !nas.Store.IsMuted(e.ContainerName)).ToList();
        if (wanted.Count == 0) return;
        NotifyStopped(nas, wanted);
    }

    /// <summary>One container gets Restart and Logs buttons; several get one to open Ballast.</summary>
    public void NotifyStopped(NasSession nas, IReadOnlyList<DowntimeEvent> wanted)
    {
        var now = DateTimeOffset.Now;
        var on = SeveralNases ? $" on {nas.Name}" : "";
        if (wanted.Count == 1)
        {
            var name = wanted[0].ContainerName;
            _notifier.Show($"{name} stopped{on}", Truncate(wanted[0].NotificationBody(now), 250), ToolTipIcon.Warning,
                ("Restart", NotificationArgument.Format("restart", nas.Profile.Id, name)),
                ("Logs", NotificationArgument.Format("logs", nas.Profile.Id, name)));
        }
        else
        {
            _notifier.Show($"{wanted.Count} containers stopped{on}", Truncate(string.Join(", ", wanted.Select(e => e.ContainerName)), 250), ToolTipIcon.Warning,
                ("Open Ballast", Notifier.OpenArgument));
        }
    }

    public void NotifyDiskFull(NasSession nas, DiskUsage d) =>
        _notifier.Show(SeveralNases ? $"A disk on {nas.Name} is almost full" : "A disk on the NAS is almost full", DiskFullText(d) + ".",
            ToolTipIcon.Warning, ("Open Ballast", Notifier.OpenArgument));

    public void NotifyRelease(string version) =>
        _notifier.Show($"Ballast {version} is out", "Download it from GitHub, or open Ballast for the link.", ToolTipIcon.Info, ("Download", "update"));

    /// <summary>A click that started Ballast, held until the first refresh of its NAS has found the containers.</summary>
    private string? _pendingClick;
    private static bool FirstRefreshDone(NasSession s) => s.Store.LastRefresh is not null || s.Store.LastError is not null;

    /// <summary>The NAS a notification names; no id is the first NAS (1.2's notifications, and the ones without a NAS).</summary>
    private NasSession? SessionFor(string? nasId) =>
        nasId is null ? _sessions.FirstOrDefault() : _sessions.FirstOrDefault(s => s.Profile.Id == nasId);

    /// <summary>
    /// A click on a notification or one of its buttons. A container that is gone, or a NAS that is, opens the popup
    /// instead, and so does Restart on one that is running and healthy again (an old notification).
    /// </summary>
    public void OnNotificationClicked(string argument)
    {
        if (_quitting) return;
        var arg = NotificationArgument.Parse(argument);
        var nas = SessionFor(arg.NasId);
        if (nas is not null && !FirstRefreshDone(nas)) { _pendingClick = argument; return; }
        var container = nas?.Store.Containers.FirstOrDefault(c => c.Name == arg.Name);
        switch (arg.Verb)
        {
            case "restart" when container is not null && !(container.State == DockerState.Running && nas!.Store.AssessmentFor(container).Status == ServiceStatus.Healthy):
                _ = RestartFromNotificationAsync(nas!, container);
                break;
            case "logs" when container is not null:
                ShowLogs(nas!, container);
                break;
            case "update" when NewerRelease is not null:
                OpenNewerRelease();
                break;
            default:
                ShowPopup();
                break;
        }
    }

    private async Task RestartFromNotificationAsync(NasSession nas, Container c)
    {
        // A failure shows in the popup's banner, as from the row menu.
        if (await nas.Store.PerformAsync(ContainerAction.Restart, c) is not null) ShowPopup();
    }

    // ---- Shutdown ----

    public void Quit()
    {
        _quitting = true;
        _poll.Stop();
        _hotkey.Dispose();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _tray.Visible = false;
        _tray.Dispose();
        _popup?.Dispose();
        _settingsForm?.Dispose();
        _setupForm?.Dispose();
        _historyForm?.Dispose();
        foreach (var logs in _logsForms.Values.ToList()) logs.Dispose();
        _registry?.Dispose();
        _github?.Dispose();
        _homeAssistant?.Dispose();
        _showSignal.Set();
        ExitThread();
    }
}

/// <summary>A system-wide shortcut, via RegisterHotKey.</summary>
internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const int WM_HOTKEY = 0x0312;
    private const int Id = 0xB0A1;
    private bool _registered;

    public event EventHandler? Pressed;

    public HotkeyWindow() => CreateHandle(new CreateParams());

    /// <summary>Parses "Ctrl+Alt+B" style text. Returns false only if Windows refused it.</summary>
    public bool Register(string? text)
    {
        if (_registered) { UnregisterHotKey(Handle, Id); _registered = false; }
        if (!TryParse(text, out var mods, out var key)) return true;
        _registered = RegisterHotKey(Handle, Id, mods | 0x4000 /* MOD_NOREPEAT */, (uint)key);
        return _registered;
    }

    public static bool TryParse(string? text, out uint modifiers, out Keys key)
    {
        modifiers = 0;
        key = Keys.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= 0x2; break;
                case "alt": modifiers |= 0x1; break;
                case "shift": modifiers |= 0x4; break;
                case "win" or "windows": modifiers |= 0x8; break;
                default:
                    if (raw.Length == 1 && char.IsLetterOrDigit(raw[0])) key = (Keys)char.ToUpperInvariant(raw[0]);
                    else if (!Enum.TryParse(raw, true, out key)) return false;
                    break;
            }
        }
        return modifiers != 0 && key != Keys.None;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && m.WParam == Id) Pressed?.Invoke(this, EventArgs.Empty);
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_registered) UnregisterHotKey(Handle, Id);
        DestroyHandle();
    }
}
