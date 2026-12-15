// Ballast for Windows — GPL-3.0.

using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Ballast.Windows;

/// <summary>The tray icon, the refresh loop and the windows hanging off them.</summary>
internal sealed class TrayApp : ApplicationContext, IExitNotifier
{
    public bool Demo { get; }
    public AppSettings Settings { get; }
    public ContainerStore Store { get; }

    private readonly NotifyIcon _tray;
    private readonly Notifier _notifier;
    private readonly System.Windows.Forms.Timer _poll = new();
    private readonly HotkeyWindow _hotkey = new();
    private readonly Control _ui = new();
    private readonly EventWaitHandle _showSignal;
    private readonly RegistryClient? _registry;
    private readonly HttpClient? _github;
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
    private DateTimeOffset? _extrasAfter;
    private bool _fetchingStats;
    /// <summary>CPU and memory by container id, read only while the popup is open.</summary>
    public IReadOnlyDictionary<string, ContainerStats> Stats { get; private set; } = new Dictionary<string, ContainerStats>();
    /// <summary>NAS filesystems at or over the warning threshold, from the last disk check.</summary>
    public IReadOnlyList<DiskUsage> FullDisks => _diskWatch.Full(Settings.Primary.Id, DiskThreshold);
    private int DiskThreshold => Math.Clamp(Settings.DiskWarningPercent, 50, 99);

    public TrayApp(bool demo)
    {
        Demo = demo;
        _ = _ui.Handle; // a hidden window to marshal background signals onto the UI thread

        var dir = AppSettings.DefaultDirectory(demo);
        AppSettings.ReportError = Log.Write;
        Settings = AppSettings.Load(Path.Combine(dir, "settings.json"));
        // The demo's containers need no connection, but its links and its first setup run want an address to show.
        if (demo && !Settings.IsConfigured) Settings.Primary.SshDestination = "demo@nas.local";

        IImageRegistry registry;
        if (demo) registry = new DemoImageRegistry();
        else
        {
            registry = _registry = new RegistryClient();
            _github = new HttpClient();
        }

        Store = new ContainerStore(
            Settings,
            demo ? _ => new DemoContainerSource() : ContainerStore.SshSourceFor,
            historyStore: demo
                ? new InMemoryDowntimeHistoryStore(DemoHistory.Events(DateTimeOffset.Now))
                : new FileDowntimeHistoryStore(Path.Combine(dir, Settings.Primary.HistoryFileName)),
            notifier: this,
            registry: registry,
            requiresSshConfiguration: !demo);
        Store.Changed += (_, _) => OnStoreChanged();

        _tray = new NotifyIcon { Text = "Ballast", Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) TogglePopup(); };
        _tray.BalloonTipClicked += (_, _) => ShowPopup();
        _tray.ContextMenuStrip = BuildTrayMenu();
        _notifier = new Notifier(_tray, OnNotificationClicked);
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
        }) { IsBackground = true, Name = "Ballast show signal" };
        waiter.Start();

        _ = Store.RefreshAsync();
        if (!Settings.IsConfigured || !Settings.HasCompletedOnboarding)
            _ui.BeginInvoke(ShowSetup);
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Ballast", null, (_, _) => ShowPopup()).Font = new Font(menu.Font, FontStyle.Bold);
        menu.Items.Add("Refresh now", null, async (_, _) => await Store.RefreshNowAsync());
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

    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;

    private async Task PollAsync()
    {
        _ = CheckForAppUpdateAsync();
        if (!Settings.AutoRefreshEnabled && _popup is not { Visible: true }) return;
        if (DateTimeOffset.Now < _nextPoll) return;
        // With the popup open, refresh at least every 10s so what you're looking at is current.
        var interval = Store.CurrentPollInterval;
        if (_popup is { Visible: true } && interval > TimeSpan.FromSeconds(10)) interval = TimeSpan.FromSeconds(10);
        _nextPoll = DateTimeOffset.Now + interval;
        await Store.RefreshAsync();
    }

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

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        // After sleep the network takes a moment; refresh soon rather than wait out the interval.
        if (e.Mode == PowerModes.Resume) _nextPoll = DateTimeOffset.Now + TimeSpan.FromSeconds(5);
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

    private void OnStoreChanged()
    {
        // Each refresh that worked, whoever started it, is followed by stats (popup open) and, now and then, disk.
        if (Store.LastRefresh is { } at && at != _extrasAfter && Store.LastError is null)
        {
            _extrasAfter = at;
            _ = RefreshExtrasAsync();
        }
        if (_pendingClick is { } click && FirstRefreshDone)
        {
            _pendingClick = null;
            OnNotificationClicked(click);
        }
        UpdateTrayIcon();
        _popup?.Render();
        _historyForm?.Reload();
    }

    /// <summary>Started and not awaited, so nothing may escape it.</summary>
    private async Task RefreshExtrasAsync()
    {
        try
        {
            await FetchStatsAsync();
            if (!_diskWatch.TryBegin(Settings.Primary.Id, DateTimeOffset.Now)) return;
            if (await _quiet.RunAsync(Store.DiskAsync) is not { } disks || _quitting) return;
            foreach (var full in _diskWatch.Update(Settings.Primary.Id, disks, DiskThreshold)) NotifyDiskFull(full);
            _popup?.Render();
        }
        catch (Exception e)
        {
            Log.Write("CPU, memory and disk", e);
        }
    }

    private async Task FetchStatsAsync()
    {
        if (_popup is not { Visible: true } || _fetchingStats || Store.LastError is not null) return;
        _fetchingStats = true;
        try
        {
            var stats = await _quiet.RunAsync(Store.StatsAsync);
            if (_quitting || _popup is not { Visible: true }) return;
            Stats = stats ?? new Dictionary<string, ContainerStats>(); // none shown rather than old figures
            _popup.Render();
        }
        catch (Exception e) { Log.Write("CPU and memory", e); } // ShowPopup doesn't await this either
        finally { _fetchingStats = false; }
    }

    /// <summary>"/share/CACHEDEV1_DATA is 93% full, 120 GB free"</summary>
    public static string DiskFullText(DiskUsage d) =>
        $"{d.Mount} is {Math.Round(d.Fraction * 100):0}% full, {ByteSize.Format(Math.Max(0, d.SizeBytes - d.UsedBytes))} free";

    private void UpdateTrayIcon()
    {
        ServiceStatus? status = Store.LastRefresh is null && Store.LastError is null ? null : Store.OverallStatus;
        if (Store.LastError is { Kind: BallastErrorKind.NotConfigured }) status = null;
        var size = SystemInformation.SmallIconSize.Width;
        var key = (status, Store.ProblemCount, Store.IsRefreshing && Store.LastRefresh is null, size);
        if (key != _iconKey)
        {
            _iconKey = key;
            var icon = TrayIconRenderer.Render(status, Store.ProblemCount, key.Item3, size);
            _tray.Icon = icon;
            _currentIcon?.Dispose();
            _currentIcon = icon;
        }
        _tray.Text = Truncate(TrayTooltip(), 127);
    }

    private string TrayTooltip()
    {
        if (Demo) return "Ballast (demo): " + Summary();
        return "Ballast: " + Summary();
    }

    public string Summary()
    {
        if (Store.LastError is { Kind: BallastErrorKind.NotConfigured }) return "Not set up yet";
        if (Store.LastRefresh is null) return "Connecting…";
        if (!Store.DataIsFresh) return Store.LastError?.Title ?? "Can't reach the NAS";
        var running = Store.ActiveContainers.Count;
        var problems = Store.ProblemCount;
        var text = problems switch
        {
            0 => $"{running} running, all healthy",
            1 => $"{running} running, 1 needs attention",
            _ => $"{running} running, {problems} need attention",
        };
        var updates = Store.AvailableUpdateCount;
        if (updates > 0) text += updates == 1 ? ", 1 update" : $", {updates} updates";
        return text;
    }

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
                Stats = new Dictionary<string, ContainerStats>(); // read afresh at the next open
            };
        }
        _popup.ShowNearTray();
        if (Store.LastRefresh is null || DateTimeOffset.Now - Store.LastRefresh > TimeSpan.FromSeconds(10))
            _ = Store.RefreshAsync(); // stats follow it
        else
            _ = FetchStatsAsync();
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

    public void ShowSetup()
    {
        _popup?.Hide();
        if (_setupForm is { IsDisposed: false })
        {
            _setupForm.Activate();
            return;
        }
        _setupForm = new SetupWizardForm(this);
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
    /// </summary>
    public SetupRunner NewSetupRunner(SetupRequest request)
    {
        if (!Demo)
            return new SetupRunner(
                new SshNetConnector(),
                new LocalSsh(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
                (settings, _) => ContainerStore.SshSourceFor(settings).CheckAsync(),
                async (settings, _) => (await ContainerStore.SshSourceFor(settings).FetchAsync()).Containers.Count);

        return new SetupRunner(
            new FakeNasConnector(wrongPassword: request.Password == "wrong") { Delay = DemoPace },
            _demoSsh,
            async (settings, ct) =>
            {
                await Task.Delay(DemoPace, ct);
                if (request.Password == "no-docker") throw new BallastException(BallastErrorKind.DockerNotFound, "sh: docker: not found");
                return new AgentCheck(AgentOutputParser.SupportedProtocolVersion, "/usr/bin/docker", "27.1", settings.AgentPath, 0);
            },
            (_, _) => Task.FromResult<int?>(10));
    }

    /// <summary>Called by the setup wizard once its check passed: keeps the connection it set up.</summary>
    public void SetupFinished(NasProfile found)
    {
        // Into the first NAS in place (same id): the store holds that object.
        var nas = Settings.Primary;
        nas.Name = found.Name;
        nas.NasType = found.NasType;
        nas.SshDestination = found.SshDestination;
        nas.AgentMode = found.AgentMode;
        nas.AgentPath = found.AgentPath;
        nas.UseSudo = found.UseSudo;
        nas.ReachabilityPort = found.ReachabilityPort;
        ForgetDisks(nas.Id); // it may be another NAS now
        Settings.HasCompletedOnboarding = true;
        Settings.Save();
        // An open Settings window still shows the old connection, and its Save would put that back.
        _settingsForm?.Close();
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
    public void ShowLogs(Container c)
    {
        _popup?.Hide();
        if (_logsForms.TryGetValue(c.Name, out var open) && !open.IsDisposed)
        {
            if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
            open.Activate();
            return;
        }
        var name = c.Name;
        var form = new LogsForm(Theme.Current(), c.DisplayName, () => Store.LogsAsync(name));
        form.FormClosed += (_, _) => _logsForms.Remove(name);
        _logsForms[name] = form;
        form.Show();
        form.Activate();
    }

    /// <summary>The NAS's docker path, asked once per session per destination.</summary>
    private (string Destination, string DockerPath)? _docker;
    private bool _openingShell;

    /// <summary>
    /// The user's own interactive ssh into the container, in Windows Terminal when it is there.
    /// Not an agent call: the agent never runs exec.
    /// </summary>
    public async Task OpenShellAsync(Container c)
    {
        _popup?.Hide();
        if (Demo)
        {
            MessageBox.Show("Demo mode has no NAS to open a shell on.", "Ballast", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var destination = Settings.Primary.SshDestination.Trim();
        if (_docker?.Destination != destination)
        {
            if (_openingShell) return; // a second click while the first one asks the NAS
            _openingShell = true;
            _tray.Text = "Ballast: connecting to open a shell…";
            try
            {
                var (check, error) = await Store.TestConnectionAsync();
                if (check is null) { ShowShellError(error!); return; }
                _docker = (destination, check.DockerPath);
            }
            finally
            {
                _openingShell = false;
                UpdateTrayIcon(); // the usual tooltip again
            }
        }
        try
        {
            var ssh = string.IsNullOrWhiteSpace(Settings.Primary.SshExecutable) ? SshContainerSource.DefaultSshExecutable() : Settings.Primary.SshExecutable.Trim();
            var terminal = WindowsTerminal();
            var (file, args) = ShellCommand.Build(ssh, destination, SshContainerSource.IdentityFiles(), Settings.Primary.UseSudo,
                _docker.Value.DockerPath, c.Name, terminal);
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

    /// <summary>Projects with a batch running, by NAS and project, so their header menu stays disabled for the whole batch.</summary>
    private readonly HashSet<string> _busyProjects = [];
    private string ProjectKey(string project) => $"{Settings.Primary.SshDestination.Trim()}\n{project}";
    public bool IsProjectBusy(string project) => _busyProjects.Contains(ProjectKey(project));

    /// <summary>
    /// The project's containers shown, one after another through the same per-container action
    /// (each row shows its own busy state); every failure in one message at the end.
    /// </summary>
    public async Task PerformAllAsync(string project, ContainerAction action, IReadOnlyList<Container> containers)
    {
        var key = ProjectKey(project);
        if (!_busyProjects.Add(key)) return;
        IReadOnlyList<string> failures;
        try { failures = await Store.PerformAllAsync(action, containers); }
        finally { _busyProjects.Remove(key); }
        if (failures.Count == 0) return;
        // The banner shows one failure; clear it only when it is one of these, which the message lists.
        if (Store.ActionError is { } shown && failures.Contains(shown)) Store.DismissActionError();
        MessageBox.Show(string.Join("\n", failures), "Ballast", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>Called by the Settings window after saving.</summary>
    public void SettingsChanged()
    {
        ApplyHotkey();
        ApplyStartWithWindows();
        ApplyKnownRelease();
        _nextPoll = DateTimeOffset.MinValue;
        _iconKey = (null, -1, false, 0);
        _ = Store.RefreshNowAsync();
        OnStoreChanged();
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

    public void Post(IReadOnlyList<DowntimeEvent> events)
    {
        if (!Settings.NotifyOnUnexpectedExit) return;
        var wanted = events.Where(e => e.IsNotifiable && !Store.IsMuted(e.ContainerName)).ToList();
        if (wanted.Count == 0) return;
        NotifyStopped(wanted);
    }

    /// <summary>One container gets Restart and Logs buttons; several get one to open Ballast.</summary>
    public void NotifyStopped(IReadOnlyList<DowntimeEvent> wanted)
    {
        var now = DateTimeOffset.Now;
        if (wanted.Count == 1)
        {
            var name = wanted[0].ContainerName;
            _notifier.Show($"{name} stopped", Truncate(wanted[0].NotificationBody(now), 250), ToolTipIcon.Warning,
                ("Restart", $"restart:{name}"), ("Logs", $"logs:{name}"));
        }
        else
        {
            _notifier.Show($"{wanted.Count} containers stopped", Truncate(string.Join(", ", wanted.Select(e => e.ContainerName)), 250), ToolTipIcon.Warning,
                ("Open Ballast", Notifier.OpenArgument));
        }
    }

    public void NotifyDiskFull(DiskUsage d) =>
        _notifier.Show("A disk on the NAS is almost full", DiskFullText(d) + ".", ToolTipIcon.Warning, ("Open Ballast", Notifier.OpenArgument));

    public void NotifyRelease(string version) =>
        _notifier.Show($"Ballast {version} is out", "Download it from GitHub, or open Ballast for the link.", ToolTipIcon.Info, ("Download", "update"));

    /// <summary>A click that started Ballast, held until the first refresh has found the containers.</summary>
    private string? _pendingClick;
    private bool FirstRefreshDone => Store.LastRefresh is not null || Store.LastError is not null;

    /// <summary>
    /// A click on a notification or one of its buttons. A container that is gone opens the popup instead,
    /// and so does Restart on one that is running and healthy again (an old notification).
    /// </summary>
    public void OnNotificationClicked(string argument)
    {
        if (_quitting) return;
        if (!FirstRefreshDone) { _pendingClick = argument; return; }
        var colon = argument.IndexOf(':');
        var (verb, name) = colon < 0 ? (argument, "") : (argument[..colon], argument[(colon + 1)..]);
        var container = Store.Containers.FirstOrDefault(c => c.Name == name);
        switch (verb)
        {
            case "restart" when container is not null && !(container.State == DockerState.Running && Store.AssessmentFor(container).Status == ServiceStatus.Healthy):
                _ = RestartFromNotificationAsync(container);
                break;
            case "logs" when container is not null:
                ShowLogs(container);
                break;
            case "update" when NewerRelease is not null:
                OpenNewerRelease();
                break;
            default:
                ShowPopup();
                break;
        }
    }

    private async Task RestartFromNotificationAsync(Container c)
    {
        // A failure shows in the popup's banner, as from the row menu.
        if (await Store.PerformAsync(ContainerAction.Restart, c) is not null) ShowPopup();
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
