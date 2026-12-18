// Ballast for Windows — GPL-3.0.
// A Windows port of Ballast (https://github.com/bryanmanio/ballast) by Bryan Manio.

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Ballast.Windows;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // The uninstaller's: Ballast's notifications and their Windows registration go too.
        if (args.Any(a => a.Equals("--cleanup-notifications", StringComparison.OrdinalIgnoreCase)))
        {
            Notifier.Cleanup();
            return;
        }

        var smoke = args.Any(a => a.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase));
        var demo = smoke || args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase));

        // One copy per user: a second launch just opens the first one's popup.
        var mutexName = smoke ? @"Local\Ballast.Smoke" : demo ? @"Local\Ballast.Demo" : @"Local\Ballast";
        using var mutex = new Mutex(true, mutexName, out var first);
        if (!first)
        {
            // Windows starts Ballast for a notification click only when no copy was running; one that just started takes it.
            if (!args.Contains("-ToastActivated")) SingleInstance.SignalFirst(demo);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("UI error", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Fatal error", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write("Background error", e.Exception); e.SetObserved(); };

        if (smoke)
        {
            var dirIndex = Array.FindIndex(args, a => a.Equals("--screenshots", StringComparison.OrdinalIgnoreCase));
            var dir = dirIndex >= 0 && dirIndex + 1 < args.Length ? args[dirIndex + 1] : null;
            var suffix = Theme.Current().Dark ? "-dark" : "";
            Environment.ExitCode = SmokeTest.Run(dir, suffix);
            return;
        }

        // --demo --two adds a second demo NAS, for the popup's sections.
        Application.Run(new TrayApp(demo, twoNases: demo && args.Any(a => a.Equals("--two", StringComparison.OrdinalIgnoreCase))));
    }
}

/// <summary>
/// Used by the build: starts the app on sample data, opens each window, then quits; then again with two demo NASes.
/// With --screenshots DIR it also saves a PNG of each window there.
/// The exit code is 0 when nothing threw, 1 otherwise. It touches no NAS, and no registry but the notification registration it removes at the end:
/// setup runs on the demo's pretend NAS, and the only real connections are to a closed port on this PC and to its own
/// listener on 127.0.0.1, which takes the one Home Assistant post.
/// </summary>
internal static class SmokeTest
{
    private static int _failures;

    public static int Run(string? screenshotDir, string suffix)
    {
        _failures = 0;
        Application.ThreadException += (_, e) => { _failures++; Log.Write("Smoke test", e.Exception); };
        if (screenshotDir is not null) Directory.CreateDirectory(screenshotDir);

        try
        {
            Pass(new TrayApp(demo: true), OneNas, screenshotDir, suffix);
            Pass(new TrayApp(demo: true, twoNases: true), TwoNases, screenshotDir, suffix);
        }
        catch (Exception e)
        {
            _failures++;
            Log.Write("Smoke test: start", e);
        }
        finally
        {
            Notifier.Cleanup(); // the run's notifications, and the registration they needed for this copy of Ballast.exe
        }
        return _failures == 0 ? 0 : 1;
    }

    private delegate void Steps(TrayApp app, Queue<(string Name, Action Step)> steps, Action<string, Func<Form?>> shot);

    /// <summary>Runs one app through its steps, 1.5 seconds apart, the last of which quits it.</summary>
    private static void Pass(TrayApp app, Steps build, string? screenshotDir, string suffix)
    {
        var steps = new Queue<(string Name, Action Step)>();
        void Shot(string name, Func<Form?> form)
        {
            if (screenshotDir is null) return;
            steps.Enqueue(($"screenshot {name}", () =>
            {
                var f = form() ?? throw new InvalidOperationException($"No {name} window to capture");
                Screenshot.Save(f, Path.Combine(screenshotDir, $"{name}{suffix}.png"));
            }));
        }
        build(app, steps, Shot);
        steps.Enqueue(("quit", () => app.Quit()));

        using var timer = new System.Windows.Forms.Timer { Interval = 1500 };
        timer.Tick += (_, _) =>
        {
            if (steps.Count == 0) { timer.Stop(); return; }
            var (name, step) = steps.Dequeue();
            timer.Stop(); // a step may wait with messages still handled, and the next one mustn't start meanwhile
            try { step(); }
            catch (Exception e)
            {
                // A settings tab that doesn't exist is not a failure; anything else is.
                if (!name.StartsWith("screenshot settings-")) _failures++;
                Log.Write($"Smoke test: {name}", e);
            }
            if (steps.Count > 0) timer.Start();
        };
        timer.Start();
        Application.Run(app);
    }

    private static void OneNas(TrayApp app, Queue<(string Name, Action Step)> steps, Action<string, Func<Form?>> Shot)
    {
        var nas = app.Sessions[0];
        // As when a click starts Ballast: it arrives before the first refresh has found any container.
        // In 1.2's form, without a NAS, as a notification still in Action Center after the update has it.
        app.OnNotificationClicked("logs:plex");
        steps.Enqueue(("notification click at launch", () =>
        {
            Wait(() => Open<LogsForm>() is not null, "the logs a click at launch asked for");
            Open<LogsForm>()!.Close();
        }));

        steps.Enqueue(("popup", () => app.ShowPopup()));
        steps.Enqueue(("popup: CPU, memory and disk", () =>
        {
            Wait(() => nas.Stats.Count > 0, "the demo's CPU and memory figures");
            Wait(() => Open<PopupForm>()?.DiskBannerText == "/share/CACHEDEV1_DATA is 93% full, 120 GB free", "the demo's full disk in the popup");
        }));
        Shot("popup", () => { var p = Open<PopupForm>(); if (p is { Visible: false }) app.ShowPopup(); return Open<PopupForm>(); });

        steps.Enqueue(("settings", () => app.ShowSettings()));
        for (var i = 0; i < 6; i++)
        {
            var tab = i;
            steps.Enqueue(($"settings tab {tab}", () => SelectTab(Open<SettingsForm>(), tab)));
            Shot($"settings-{tab + 1}", () => TabCount(Open<SettingsForm>()) > tab ? Open<SettingsForm>() : null);
        }
        steps.Enqueue(("settings: Home Assistant", () =>
        {
            var form = Open<SettingsForm>() ?? throw new InvalidOperationException("Settings closed");
            SelectTab(form, "Home Assistant");
            form.HomeAssistantUrlBox.Text = "http://homeassistant.local:8123/api/states";
            if (form.HomeAssistantUrlError.Length == 0) throw new InvalidOperationException("No message for a URL that isn't a webhook");
            form.HomeAssistantUrlBox.Text = "http://homeassistant.local:8123/api/webhook/ballast-demo";
            if (form.HomeAssistantUrlError.Length > 0) throw new InvalidOperationException($"A webhook URL got \"{form.HomeAssistantUrlError}\"");
            app.SendHomeAssistantTestAsync(form.HomeAssistantUrlBox.Text).GetAwaiter().GetResult(); // demo mode: answers at once
            if (!form.HomeAssistantStatusText.StartsWith("Demo mode doesn't send", StringComparison.Ordinal))
                throw new InvalidOperationException($"Send a test in demo mode said \"{form.HomeAssistantStatusText}\"");
        }));
        Shot("settings-home-assistant", () => Open<SettingsForm>());
        steps.Enqueue(("close settings", () => Open<SettingsForm>()?.Close())); // closed, not saved: the demo keeps no URL
        steps.Enqueue(("Home Assistant payload", () =>
        {
            Wait(() => app.FullDisks(nas).Count > 0, "the demo's disk reading");
            var payload = app.HomeAssistantPayload();
            var n = JsonDocument.Parse(payload).RootElement.GetProperty("nases").EnumerateArray().Single();
            var counts = (n.GetProperty("running").GetInt32(), n.GetProperty("attention").GetInt32(), n.GetProperty("stopped").GetInt32());
            var store = nas.Store;
            if (counts != (store.ActiveContainers.Count, store.ProblemCount, store.StoppedContainers.Count) || counts.Item2 == 0)
                throw new InvalidOperationException($"The payload counts {counts} aren't the tray's");
            if (n.GetProperty("containers").GetArrayLength() != store.VisibleContainers.Count()) throw new InvalidOperationException("The payload's containers aren't the list's");
            if (!n.GetProperty("disks").EnumerateArray().Any(d => d.GetProperty("mount").GetString() == "/share/CACHEDEV1_DATA" && d.GetProperty("percent").GetInt32() == 93))
                throw new InvalidOperationException("The payload lacks the demo's 93% disk");
            // Demo mode never sends, so the send path is proved here: one POST to a listener on this PC.
            var (head, body) = PostToLocalListener(payload);
            if (!head.StartsWith("POST /api/webhook/ballast-smoke HTTP/1.1\r\n", StringComparison.Ordinal)
                || !head.Contains("Content-Type: application/json", StringComparison.OrdinalIgnoreCase) || body != payload)
                throw new InvalidOperationException($"The webhook got \"{head}\" with {body.Length} characters");
        }));
        steps.Enqueue(("history", () => app.ShowHistory()));
        Shot("history", () => Open<HistoryForm>());

        steps.Enqueue(("logs", () =>
        {
            Wait(() => nas.Store.Containers.Count > 0, "the demo containers");
            var plex = nas.Store.Containers.First(c => c.Name == "plex");
            app.ShowLogs(nas, plex);
            app.ShowLogs(nas, plex); // asking again brings the same window forward
            if (Application.OpenForms.OfType<LogsForm>().Count() != 1) throw new InvalidOperationException("A second logs window opened for plex");
            Wait(() => Open<LogsForm>()!.ShownText.Split('\n').Length == 40, "plex's demo log");
        }));
        Shot("logs", () => Open<LogsForm>());
        steps.Enqueue(("logs: old agent, removed container", () =>
        {
            Open<LogsForm>()?.Close();
            // The errors as the agent words them, through the same classification a real run uses.
            foreach (var (stderr, code, text) in new[]
            {
                ("ballast: usage: ballast-agent {list|images|check|version|start|stop|restart <container>}", 2, LogsForm.AgentOutdatedText),
                ("ballast: no-such-container", 6, LogsForm.GoneText),
            })
            {
                using var form = new LogsForm(Theme.Current(), "test", () => Task.FromException<IReadOnlyList<LogLine>>(BallastException.Classify(code, stderr, false)));
                form.Show();
                Wait(() => form.ShownText == text, $"\"{text}\"");
            }
        }));

        steps.Enqueue(("project menu", () =>
        {
            // Built, never clicked: the smoke test runs no actions.
            static string Items(ContextMenuStrip? m) => m is null ? "(none)" : string.Join(", ", m.Items.Cast<ToolStripItem>().Select(i => i.Text));
            void Expect(IReadOnlyList<Container> group, string items)
            {
                using var menu = ContainerList.ProjectMenu(nas, group);
                if (Items(menu) != items) throw new InvalidOperationException($"Project menu was \"{Items(menu)}\", expected \"{items}\"");
            }
            var groups = nas.Store.GroupsOf(nas.Store.ActiveContainers);
            var immich = groups.First(g => g.Name == "immich").Containers;
            Expect(immich, "Restart all, Stop all…");
            Expect(immich.Select(c => c with { State = DockerState.Exited }).ToList(), "Start all");
            Expect(groups.First(g => g.Name == "Other").Containers, "(none)");
        }));

        // The setup wizard. Its first pages open directly. The rest only have something to show during
        // a run, so the demo NAS gets three, with the wizard's own main button pressed as a user would:
        // one with the password it refuses (back to Sign in), one with no Docker (the failure page), one
        // that goes through. A QNAP and typed answers, so the run (and the README's pictures) are the
        // same whatever an earlier demo left in its settings.
        SetupWizardForm Wizard() => Open<SetupWizardForm>() ?? throw new InvalidOperationException("No setup window");
        void Ready() => Wait(() => Wizard().MainButton.CanSelect, "the setup window's main button");
        void Press(int page)
        {
            Ready();
            Wizard().MainButton.PerformClick();
            Wait(() => Wizard().PageIndex == page, $"setup page {page + 1}");
        }
        void Type(string box, string text) => All(Wizard()).OfType<TextBox>().First(b => b.AccessibleName == box).Text = text;
        // The check box for a key that already works. A demo set up before may have left a name from the SSH config, which opens with it on.
        void WithKey(bool on) => All(Wizard()).OfType<CheckBox>().First(c => c.Text.Contains("SSH key")).Checked = on;

        steps.Enqueue(("setup", () => app.ShowSetup()));
        for (var i = 0; i < 4; i++)
        {
            var page = i;
            steps.Enqueue(($"setup page {page + 1}", () =>
            {
                Wizard().GoTo(page);
                if (page == 1) All(Wizard()).OfType<RadioButton>().First(r => Equals(r.Tag, NasType.Qnap)).Checked = true;
                if (page == 3)
                {
                    WithKey(false);
                    Type("NAS address", "192.168.1.50");
                    Type("User", "admin");
                    Type("Password", "wrong");
                }
            }));
            Shot($"setup-{page + 1}", () => Open<SetupWizardForm>());
        }
        steps.Enqueue(("setup: sign in, wrong password", () => Press(4)));
        Shot("setup-5", () => Open<SetupWizardForm>());
        steps.Enqueue(("setup: trust the NAS, refused", () =>
        {
            Press(3);
            if (All(Wizard()).OfType<TextBox>().First(b => b.AccessibleName == "Password").TextLength != 0)
                throw new InvalidOperationException("The refused password is still in its box");
        }));
        Shot("setup-4-refused", () => Open<SetupWizardForm>());
        steps.Enqueue(("setup: no Docker", () =>
        {
            Type("Password", "no-docker");
            Press(5);
            Ready();
        }));
        Shot("setup-6-failed", () => Open<SetupWizardForm>());
        steps.Enqueue(("setup: back, right password", () =>
        {
            Wizard().GoTo(3);
            Type("Password", "right");
            Press(5);
            Ready(); // the picture is of the finished list, the same every time
        }));
        Shot("setup-6", () => Open<SetupWizardForm>());
        steps.Enqueue(("setup: done", () => Press(6)));
        Shot("setup-7", () => Open<SetupWizardForm>());
        steps.Enqueue(("close setup", () => Open<SetupWizardForm>()?.Close()));

        // Set up again with a key that already works: no password, and the destination a name from the SSH config.
        steps.Enqueue(("setup with a key", () =>
        {
            app.ShowSetup();
            Wizard().GoTo(3);
            WithKey(true);
            if (All(Wizard()).OfType<TextBox>().First(b => b.AccessibleName == "Password").Visible)
                throw new InvalidOperationException("The password box shows for a key that already works");
            Type("SSH destination", "wrong-host");
            Type("Address for links", "192.168.1.60");
        }));
        Shot("setup-4-key", () => Open<SetupWizardForm>());
        steps.Enqueue(("setup with a key: refused", () =>
        {
            Press(5);
            Ready();
            if (Wizard().MainButton.Text != "Try again") throw new InvalidOperationException("A refused key didn't end on Try again");
        }));
        steps.Enqueue(("setup with a key: accepted", () =>
        {
            Wizard().GoTo(3);
            Type("SSH destination", "docker-host");
            Press(5);
            Ready();
            Press(6);
            var saved = app.Settings.Nases[0];
            if (saved is not { SshDestination: "docker-host", LanHost: "192.168.1.60", AgentMode: AgentMode.Inline, UseSudo: false })
                throw new InvalidOperationException($"Setup with a key saved {saved.SshDestination}, {saved.LanHost}, {saved.AgentMode}, sudo {saved.UseSudo}");
        }));
        steps.Enqueue(("close setup with a key", () => Open<SetupWizardForm>()?.Close()));
        steps.Enqueue(("ssh library", () =>
        {
            // The real connector, at a port of this PC nothing listens on. SSH.NET has to load from the
            // single file to find that out, which is the proof it will be there when a real setup runs.
            try
            {
                Task.Run(() => new SshNetConnector().ConnectAsync("127.0.0.1", 1, "smoke", "", [], _ => Task.FromResult(false), default))
                    .GetAwaiter().GetResult();
            }
            catch (SetupException e) when (e.Kind is SetupErrorKind.SshOff or SetupErrorKind.Unreachable)
            {
                return;
            }
            catch (SetupException e)
            {
                throw new InvalidOperationException($"{e.Message} {e.Details}", e);
            }
            throw new InvalidOperationException("Something answered as an SSH server on port 1 of this PC.");
        }));
        steps.Enqueue(("notifications", () =>
        {
            // Shown, never clicked; a click is handed over as its argument, as these are.
            var now = DateTimeOffset.Now;
            DowntimeEvent Crash(string name) => new() { ContainerName = name, Kind = DowntimeKind.Exited, At = now, ExitCode = 137, OomKilled = true };
            app.NotifyStopped(nas, [Crash("plex")]);
            Expect(app.LastNotification, "plex stopped", $"restart:{nas.Profile.Id}/plex", $"logs:{nas.Profile.Id}/plex");
            app.NotifyStopped(nas, [Crash("plex"), Crash("sonarr")]);
            app.NotifyRelease("9.9.9");
            app.NotifyDiskFull(nas, app.FullDisks(nas).Single());
            Expect(app.LastNotification, "A disk on the NAS is almost full", Notifier.OpenArgument);
            foreach (var form in Application.OpenForms.OfType<LogsForm>().ToList()) form.Close();
            app.OnNotificationClicked(NotificationArgument.Format("logs", nas.Profile.Id, "plex"));
            if (Open<LogsForm>() is null) throw new InvalidOperationException("Logs from a notification opened no window");
            Open<LogsForm>()!.Close();
            void OpensPopup(string argument)
            {
                Open<PopupForm>()?.Hide();
                app.OnNotificationClicked(argument);
                if (Open<PopupForm>() is not { Visible: true }) throw new InvalidOperationException($"The notification click \"{argument}\" didn't open the popup");
            }
            OpensPopup("restart:no-such-container");
            OpensPopup("logs:no-such-nas/plex");
            OpensPopup("update"); // no newer release in demo mode
            OpensPopup("restart:plex"); // running and healthy: an old notification restarts nothing
            // Restart through the demo source, as the row menu does: the container is busy at once, then done.
            var sick = nas.Store.Containers.First(c => c.Name == "homeassistant");
            if (nas.Store.AssessmentFor(sick).Status == ServiceStatus.Healthy) throw new InvalidOperationException("The demo's homeassistant should be degraded");
            app.OnNotificationClicked(NotificationArgument.Format("restart", nas.Profile.Id, "homeassistant"));
            if (!nas.Store.IsBusy(sick)) throw new InvalidOperationException("Restart from a notification didn't start");
            Wait(() => !nas.Store.IsBusy(sick), "homeassistant's restart");
            if (nas.Store.ActionError is { } error) throw new InvalidOperationException($"Restart from a notification failed: {error}");
        }));
        steps.Enqueue(("popup again", () => app.ShowPopup()));
    }

    /// <summary>
    /// Review focus 5: with two NASes each has a section, and the second one switched off shows its error there
    /// while the first one's rows, the tray dot and the notifications go on as before.
    /// </summary>
    private static void TwoNases(TrayApp app, Queue<(string Name, Action Step)> steps, Action<string, Func<Form?>> Shot)
    {
        var first = app.Sessions[0];
        var backup = app.Sessions.Single(s => s.Profile.Id == TrayApp.DemoBackupId);
        PopupForm Popup()
        {
            if (Open<PopupForm>() is not { Visible: true }) app.ShowPopup();
            return Open<PopupForm>()!;
        }
        steps.Enqueue(("two NASes: popup", () =>
        {
            if (app.Sessions.Count != 2) throw new InvalidOperationException($"{app.Sessions.Count} NASes, expected 2");
            app.ShowPopup();
            Wait(() => app.Sessions.All(s => s.Store.LastRefresh is not null && s.Store.LastError is null), "both demo NASes");
            Wait(() => first.Stats.Count > 0 && backup.Stats.Count == 3, "both NASes' CPU and memory figures");
            var titles = string.Join(", ", Popup().List.NasTitles);
            if (titles != $"{first.Name}, backup-nas") throw new InvalidOperationException($"The popup's sections were \"{titles}\"");
            if (Popup().List.ContainerRowsOf(backup) != 3) throw new InvalidOperationException("backup-nas's three containers aren't listed");
            Wait(() => Popup().DiskBannerText == $"{first.Name}: /share/CACHEDEV1_DATA is 93% full, 120 GB free", "the full disk, with its NAS's name");
            app.NotifyDiskFull(first, app.FullDisks(first).Single());
            Expect(app.LastNotification, $"A disk on {first.Name} is almost full", Notifier.OpenArgument);
        }));
        Shot("popup-two-nas", () =>
        {
            var popup = Popup();
            popup.List.ScrollToEnd(); // where one NAS's section ends and the next begins
            return popup;
        });

        // Two failed refreshes, as with one NAS, before a list counts as out of date.
        void SwitchOff(NasSession nas)
        {
            app.DemoSource(nas.Profile).Unreachable = true;
            Wait(() =>
            {
                if (!nas.Store.IsRefreshing) _ = nas.Store.RefreshAsync();
                return !nas.Store.DataIsFresh;
            }, $"{nas.Name} to be unreachable");
            var line = $"Can't reach the NAS. ssh: connect to host {(nas == backup ? "backup-nas" : "nas.local")} port 22: Connection timed out";
            Wait(() => Popup().List.LineOf(nas) == line, $"{nas.Name}'s error in its section");
            if (Popup().List.ContainerRowsOf(nas) != 0) throw new InvalidOperationException($"{nas.Name}'s old containers are still listed");
            if (!app.TrayText.Contains($"\n{nas.Name}: Can't reach the NAS")) throw new InvalidOperationException($"Tooltip \"{app.TrayText}\"");
        }
        // The NAS that still answers: no error, the same rows, its own dot, and its notifications go out as before.
        void Unaffected(NasSession nas, int rows)
        {
            if (nas.Store.LastError is not null || !nas.Store.DataIsFresh) throw new InvalidOperationException($"{nas.Name} caught the other's error");
            if (Popup().List.ContainerRowsOf(nas) != rows) throw new InvalidOperationException($"{nas.Name}'s rows changed");
            if (app.TrayStatus != nas.Store.TrayStatus || app.TrayProblems != nas.Store.ProblemCount)
                throw new InvalidOperationException($"The tray dot is {app.TrayStatus} ({app.TrayProblems}), {nas.Name} is {nas.Store.TrayStatus} ({nas.Store.ProblemCount})");
            var was = app.Settings.NotifyOnUnexpectedExit;
            app.Settings.NotifyOnUnexpectedExit = true;
            nas.Store.SendTestNotification(); // through the store's own notifier, as a real exit is
            app.Settings.NotifyOnUnexpectedExit = was;
            var id = nas.Profile.Id;
            Expect(app.LastNotification, $"ballast-test stopped on {nas.Name}", $"restart:{id}/ballast-test", $"logs:{id}/ballast-test");
        }

        steps.Enqueue(("two NASes: backup-nas unreachable", () =>
        {
            var rows = Popup().List.ContainerRowsOf(first);
            if (rows == 0 || rows != first.Store.ActiveContainers.Count) throw new InvalidOperationException($"{rows} rows for the first NAS");
            var (dot, problems) = (app.TrayStatus, app.TrayProblems);
            SwitchOff(backup);
            Unaffected(first, rows);
            if ((app.TrayStatus, app.TrayProblems) != (dot, problems)) throw new InvalidOperationException($"The tray dot went from {dot} ({problems}) to {app.TrayStatus} ({app.TrayProblems})");
            app.OnNotificationClicked(NotificationArgument.Format("logs", first.Profile.Id, "plex"));
            if (Open<LogsForm>() is not { } logs || logs.Text != $"Logs for plex on {first.Name}") throw new InvalidOperationException("Logs from the first NAS's notification");
            logs.Close();
            // Home Assistant hears the same: backup-nas unreachable with its error and nothing else, the first as it is.
            var nases = JsonDocument.Parse(app.HomeAssistantPayload()).RootElement.GetProperty("nases").EnumerateArray().ToList();
            var down = nases.Single(n => n.GetProperty("name").GetString() == "backup-nas");
            var up = nases.Single(n => n.GetProperty("name").GetString() == first.Name);
            if (down.GetProperty("reachable").GetBoolean() || down.GetProperty("error").ValueKind != JsonValueKind.String
                || down.GetProperty("containers").GetArrayLength() != 0 || down.GetProperty("disks").GetArrayLength() != 0)
                throw new InvalidOperationException($"The payload's backup-nas: {down}");
            if (!up.GetProperty("reachable").GetBoolean() || up.GetProperty("attention").GetInt32() != first.Store.ProblemCount)
                throw new InvalidOperationException($"The payload's {first.Name}: {up}");
        }));
        // The first demo NAS has problems of its own, which would hide a gray dot: the healthy one must stay green.
        steps.Enqueue(("two NASes: the first one unreachable", () =>
        {
            app.DemoSource(backup.Profile).Unreachable = false;
            Wait(() =>
            {
                if (!backup.Store.IsRefreshing) _ = backup.Store.RefreshAsync();
                return backup.Store.DataIsFresh && backup.Store.LastError is null && Popup().List.ContainerRowsOf(backup) == 3;
            }, "backup-nas back");
            SwitchOff(first);
            if (app.TrayStatus != ServiceStatus.Healthy) throw new InvalidOperationException($"The tray dot is {app.TrayStatus}, backup-nas is healthy");
            Unaffected(backup, 3);
        }));
        steps.Enqueue(("two NASes: none reachable", () =>
        {
            SwitchOff(backup);
            if (app.TrayStatus != ServiceStatus.Unknown) throw new InvalidOperationException($"With no NAS answering the tray dot is {app.TrayStatus}, not gray");
        }));

        steps.Enqueue(("two NASes: history", () =>
        {
            app.ShowHistory();
            var columns = string.Join(", ", Open<HistoryForm>()!.ColumnNames);
            if (columns != "When, NAS, Container, What happened, Down for") throw new InvalidOperationException($"History columns \"{columns}\"");
            Open<HistoryForm>()!.Close();
        }));
        steps.Enqueue(("two NASes: settings", () =>
        {
            app.ShowSettings();
            var names = string.Join(", ", Open<SettingsForm>()!.NasNames);
            if (names != $"{first.Name}, backup-nas") throw new InvalidOperationException($"Settings listed \"{names}\"");
            Open<SettingsForm>()!.Close();
        }));
        steps.Enqueue(("two NASes: history while one is removed", () =>
        {
            // History kept open while backup-nas is removed (the demo's settings saved without it, as each demo start does): the NAS column goes.
            app.ShowHistory();
            app.RemoveNas(backup.Profile);
            var columns = string.Join(", ", Open<HistoryForm>()!.ColumnNames);
            if (columns != "When, Container, What happened, Down for") throw new InvalidOperationException($"History columns after removing a NAS \"{columns}\"");
            Open<HistoryForm>()!.Close();
        }));
    }

    private static void Expect((string Title, string[] Arguments) shown, string title, params string[] arguments)
    {
        if (shown.Title != title || !shown.Arguments.SequenceEqual(arguments))
            throw new InvalidOperationException($"Notification \"{shown.Title}\" [{string.Join(", ", shown.Arguments)}], expected \"{title}\" [{string.Join(", ", arguments)}]");
    }

    private static T? Open<T>() where T : Form => Application.OpenForms.OfType<T>().FirstOrDefault(f => !f.IsDisposed);

    /// <summary>Lets the app go on working until something is so, for at most 20 seconds.</summary>
    private static void Wait(Func<bool> done, string what)
    {
        var until = Environment.TickCount64 + 20_000;
        while (!done())
        {
            if (Environment.TickCount64 > until) throw new TimeoutException($"Waited too long for {what}");
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }

    private static IEnumerable<Control> All(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var d in All(c)) yield return d;
        }
    }

    /// <summary>
    /// Accepts one HTTP request on a free port of 127.0.0.1, answers 200, and returns its head and body:
    /// the request HomeAssistantBridge.SendAsync makes for this payload.
    /// </summary>
    private static (string Head, string Body) PostToLocalListener(string payload)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var received = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                using var stream = client.GetStream();
                var bytes = new List<byte>();
                var chunk = new byte[8192];
                while (true)
                {
                    var n = await stream.ReadAsync(chunk);
                    if (n == 0) break;
                    bytes.AddRange(chunk.Take(n));
                    var text = Encoding.ASCII.GetString(bytes.ToArray());
                    var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    var length = System.Text.RegularExpressions.Regex.Match(text, @"Content-Length: (\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (end >= 0 && length.Success && bytes.Count >= end + 4 + int.Parse(length.Groups[1].Value)) break;
                }
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                var all = bytes.ToArray();
                var split = Encoding.ASCII.GetString(all).IndexOf("\r\n\r\n", StringComparison.Ordinal);
                return (Encoding.ASCII.GetString(all, 0, split + 2), Encoding.UTF8.GetString(all, split + 4, all.Length - split - 4));
            });
            using var http = new HttpClient();
            Task.Run(() => HomeAssistantBridge.SendAsync(http, $"http://127.0.0.1:{port}/api/webhook/ballast-smoke", payload)).GetAwaiter().GetResult();
            return received.Wait(TimeSpan.FromSeconds(10)) ? received.Result : throw new TimeoutException("The local webhook got nothing");
        }
        finally
        {
            listener.Stop();
        }
    }

    private static void SelectTab(Form? f, string text)
    {
        var tabs = f is null ? null : All(f).OfType<TabControl>().FirstOrDefault();
        tabs!.SelectedTab = tabs.TabPages.Cast<TabPage>().FirstOrDefault(p => p.Text == text) ?? throw new InvalidOperationException($"No {text} tab");
    }

    private static int TabCount(Form? f) => f is null ? 0 : All(f).OfType<TabControl>().FirstOrDefault()?.TabCount ?? 0;

    private static void SelectTab(Form? f, int index)
    {
        var tabs = f is null ? null : All(f).OfType<TabControl>().FirstOrDefault();
        if (tabs is not null && index < tabs.TabCount) tabs.SelectedIndex = index;
    }
}

/// <summary>Saves a window as it looks on screen, falling back to drawing it off screen.</summary>
internal static class Screenshot
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    public static void Save(Form form, string path)
    {
        if (!form.Visible) form.Show();
        // Keep the pointer, and any tooltip it raises, out of the picture.
        Cursor.Position = new Point(0, 0);
        var wasTopMost = form.TopMost;
        form.TopMost = true;
        form.Activate();
        form.Refresh();
        Application.DoEvents();
        Thread.Sleep(400);
        Application.DoEvents();

        var window = form.Bounds;
        var bounds = window;
        // Leave out the invisible resize border that Windows 10 and 11 add around sizable windows.
        if (DwmGetWindowAttribute(form.Handle, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var r, System.Runtime.InteropServices.Marshal.SizeOf<Rect>()) == 0
            && r.Right > r.Left && r.Bottom > r.Top)
            bounds = Rectangle.Intersect(window, Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));

        // PrintWindow draws just this window, so a tooltip or another window on top can't get in.
        using var whole = new Bitmap(window.Width, window.Height);
        bool printed;
        using (var g = Graphics.FromImage(whole))
        {
            var hdc = g.GetHdc();
            try { printed = PrintWindow(form.Handle, hdc, 2 /* PW_RENDERFULLCONTENT */); }
            finally { g.ReleaseHdc(hdc); }
        }
        var crop = new Rectangle(bounds.X - window.X, bounds.Y - window.Y, bounds.Width, bounds.Height);
        using var bmp = whole.Clone(crop, whole.PixelFormat);
        if (!printed || IsBlank(bmp))
        {
            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        }
        if (IsBlank(bmp))
        {
            using var drawn = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(drawn, new Rectangle(Point.Empty, form.Size));
            drawn.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        else
        {
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        form.TopMost = wasTopMost;
    }

    private static bool IsBlank(Bitmap bmp)
    {
        var first = bmp.GetPixel(0, 0);
        for (var y = 0; y < bmp.Height; y += 7)
            for (var x = 0; x < bmp.Width; x += 7)
                if (bmp.GetPixel(x, y) != first) return false;
        return true;
    }
}

/// <summary>Lets a second launch wake the first through a named event.</summary>
internal static class SingleInstance
{
    public static string EventName(bool demo) => demo ? @"Local\Ballast.Demo.Show" : @"Local\Ballast.Show";

    public static void SignalFirst(bool demo)
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(EventName(demo));
            handle.Set();
        }
        catch
        {
            // The first copy is still starting; nothing to wake yet.
        }
    }
}

internal static class Log
{
    public static void Write(string what, Exception? e)
    {
        try
        {
            var dir = AppSettings.DefaultDirectory();
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "ballast.log"), $"{DateTimeOffset.Now:u} {what}: {e}\r\n");
        }
        catch
        {
        }
    }
}
