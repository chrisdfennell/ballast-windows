// Ballast for Windows — GPL-3.0.
// A Windows port of Ballast (https://github.com/bryanmanio/ballast) by Bryan Manio.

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

        Application.Run(new TrayApp(demo));
    }
}

/// <summary>
/// Used by the build: starts the app on sample data, opens each window, then quits.
/// With --screenshots DIR it also saves a PNG of each window there.
/// The exit code is 0 when nothing threw, 1 otherwise. It touches no NAS, and no registry but the notification registration it removes at the end:
/// setup runs on the demo's pretend NAS, and the one real connection is to a closed port on this PC.
/// </summary>
internal static class SmokeTest
{
    public static int Run(string? screenshotDir, string suffix)
    {
        var failures = 0;
        Application.ThreadException += (_, e) => { failures++; Log.Write("Smoke test", e.Exception); };
        if (screenshotDir is not null) Directory.CreateDirectory(screenshotDir);

        TrayApp? app = null;
        try
        {
            app = new TrayApp(demo: true);
            // As when a click starts Ballast: it arrives before the first refresh has found any container.
            app.OnNotificationClicked("logs:plex");
            var steps = new Queue<(string Name, Action Step)>();
            steps.Enqueue(("notification click at launch", () =>
            {
                Wait(() => Open<LogsForm>() is not null, "the logs a click at launch asked for");
                Open<LogsForm>()!.Close();
            }));
            void Shot(string name, Func<Form?> form)
            {
                if (screenshotDir is null) return;
                steps.Enqueue(($"screenshot {name}", () =>
                {
                    var f = form() ?? throw new InvalidOperationException($"No {name} window to capture");
                    Screenshot.Save(f, Path.Combine(screenshotDir, $"{name}{suffix}.png"));
                }));
            }

            steps.Enqueue(("popup", () => app.ShowPopup()));
            steps.Enqueue(("popup: CPU, memory and disk", () =>
            {
                Wait(() => app.Stats.Count > 0, "the demo's CPU and memory figures");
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
            steps.Enqueue(("close settings", () => Open<SettingsForm>()?.Close()));
            steps.Enqueue(("history", () => app.ShowHistory()));
            Shot("history", () => Open<HistoryForm>());

            steps.Enqueue(("logs", () =>
            {
                Wait(() => app.Store.Containers.Count > 0, "the demo containers");
                var plex = app.Store.Containers.First(c => c.Name == "plex");
                app.ShowLogs(plex);
                app.ShowLogs(plex); // asking again brings the same window forward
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
                    using var menu = ContainerList.ProjectMenu(app, group);
                    if (Items(menu) != items) throw new InvalidOperationException($"Project menu was \"{Items(menu)}\", expected \"{items}\"");
                }
                var groups = app.Store.GroupsOf(app.Store.ActiveContainers);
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
                app.NotifyStopped([Crash("plex")]);
                app.NotifyStopped([Crash("plex"), Crash("sonarr")]);
                app.NotifyRelease("9.9.9");
                app.NotifyDiskFull(app.FullDisks.Single());
                foreach (var form in Application.OpenForms.OfType<LogsForm>().ToList()) form.Close();
                app.OnNotificationClicked("logs:plex");
                if (Open<LogsForm>() is null) throw new InvalidOperationException("Logs from a notification opened no window");
                Open<LogsForm>()!.Close();
                void OpensPopup(string argument)
                {
                    Open<PopupForm>()?.Hide();
                    app.OnNotificationClicked(argument);
                    if (Open<PopupForm>() is not { Visible: true }) throw new InvalidOperationException($"The notification click \"{argument}\" didn't open the popup");
                }
                OpensPopup("restart:no-such-container");
                OpensPopup("update"); // no newer release in demo mode
                OpensPopup("restart:plex"); // running and healthy: an old notification restarts nothing
                // Restart through the demo source, as the row menu does: the container is busy at once, then done.
                var sick = app.Store.Containers.First(c => c.Name == "homeassistant");
                if (app.Store.AssessmentFor(sick).Status == ServiceStatus.Healthy) throw new InvalidOperationException("The demo's homeassistant should be degraded");
                app.OnNotificationClicked("restart:homeassistant");
                if (!app.Store.IsBusy(sick)) throw new InvalidOperationException("Restart from a notification didn't start");
                Wait(() => !app.Store.IsBusy(sick), "homeassistant's restart");
                if (app.Store.ActionError is { } error) throw new InvalidOperationException($"Restart from a notification failed: {error}");
            }));
            steps.Enqueue(("popup again", () => app.ShowPopup()));
            steps.Enqueue(("quit", () => app.Quit()));

            var timer = new System.Windows.Forms.Timer { Interval = 1500 };
            timer.Tick += (_, _) =>
            {
                if (steps.Count == 0) { timer.Stop(); return; }
                var (name, step) = steps.Dequeue();
                timer.Stop(); // a step may wait with messages still handled, and the next one mustn't start meanwhile
                try { step(); }
                catch (Exception e)
                {
                    // A settings tab that doesn't exist is not a failure; anything else is.
                    if (!name.StartsWith("screenshot settings-")) failures++;
                    Log.Write($"Smoke test: {name}", e);
                }
                if (steps.Count > 0) timer.Start();
            };
            timer.Start();
            Application.Run(app);
        }
        catch (Exception e)
        {
            failures++;
            Log.Write("Smoke test: start", e);
        }
        finally
        {
            Notifier.Cleanup(); // the run's notifications, and the registration they needed for this copy of Ballast.exe
        }
        return failures == 0 ? 0 : 1;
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
