// Ballast for Windows — GPL-3.0. New in the Windows port.

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ballast.Windows;

/// <summary>
/// Connects Ballast to a NAS, one question per page: which NAS, what to turn on there, the address
/// and password, then a live list of what setup does with them. The work itself is
/// <see cref="SetupRunner"/>'s. Nothing is saved until its check passes, and the password stays in
/// this window: it is cleared when the run is left or done, and when the window closes.
/// </summary>
internal sealed class SetupWizardForm : Form
{
    private const int Welcome = 0, PickNas = 1, GetReady = 2, SignIn = 3, Trust = 4, Running = 5, Done = 6;
    private const int ContentWidth = 504;
    private const string Spinner = "◐◓◑◒";

    private static readonly string[] Titles =
    [
        "Let's connect Ballast to your NAS.", "Which NAS do you have?", "Get it ready", "Sign in",
        "Is this your NAS?", "Setting up", "Done",
    ];

    /// <summary>The lines of the "Setting up" page: what each step is called before and after it is done.</summary>
    private static readonly (SetupStep Step, string ToDo, string Finished)[] StepTexts =
    [
        (SetupStep.SignIn, "Sign in", "Signed in"),
        (SetupStep.Key, "Make a key for Ballast on this PC", "Made a key for Ballast on this PC"),
        (SetupStep.AddKey, "Add the key to the NAS", "Added the key to the NAS"),
        (SetupStep.InstallAgent, "Install the Ballast agent", "Installed the Ballast agent"),
        (SetupStep.Check, "Check Docker", "Checked Docker"),
    ];

    /// <summary>Where the "Setting up" page stands: it has the same buttons for none of these.</summary>
    private enum Phase { Working, Pasting, Failed, Succeeded }

    private readonly TrayApp _app;
    /// <summary>The NAS set up again, or null for a new one (the first, or one added in Settings).</summary>
    private readonly NasProfile? _nas;
    private readonly Theme _theme = Theme.Current();
    private readonly Label _title = new() { AutoSize = true, UseMnemonic = false, Location = new Point(28, 26) };
    private readonly Control[] _pages;
    private readonly Button _back, _next, _cancel, _copy;

    private readonly List<RadioButton> _nasChoices = [];
    private readonly CheckBox[] _checklist = new CheckBox[3];

    private readonly TextBox _host = new() { AccessibleName = "NAS address" };
    private readonly TextBox _user = new() { AccessibleName = "User" };
    private readonly TextBox _password = new() { AccessibleName = "Password", UseSystemPasswordChar = true };
    private readonly TextBox _port = new() { AccessibleName = "Port", Text = "22", Width = 70, Visible = false };
    private readonly CheckBox _withKey = new() { Text = "I can already sign in to it with an SSH key", AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
    private readonly TextBox _destination = new() { AccessibleName = "SSH destination" };
    private readonly TextBox _lanHost = new() { AccessibleName = "Address for links" };
    private readonly Label _signInText = Words(), _demoText = Words();
    private readonly Label _portLabel = Words("Port");
    private readonly LinkLabel _otherPort = new() { Text = "Different SSH port", AutoSize = true, Margin = new Padding(0, 6, 0, 12) };
    private readonly Label _signInError = Words();
    private bool _otherPortShown;
    private string _suggestedUser = "";

    private readonly Label _trustText = Words();
    private readonly TextBox _fingerprint = new() { ReadOnly = true, Width = ContentWidth - 3, Margin = new Padding(3, 0, 0, 14) };

    private readonly Dictionary<SetupStep, (Control Row, Label Mark, Label Text)> _steps = [];
    private readonly System.Windows.Forms.Timer _spin = new() { Interval = 120 };
    private int _spinFrame;
    private readonly FlowLayoutPanel _paste = Stack(), _failure = Stack();
    private readonly Label _pasteText = Words(), _failureText = Words();
    private readonly TextBox _key = Output(64), _details = Output(120);
    private readonly LinkLabel _showDetails = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 8) };

    private readonly Label _connected = Words(), _found = Words();
    private readonly CheckBox _startup = new() { Text = "Start Ballast when I sign in to Windows", AutoSize = true, Margin = new Padding(0, 8, 0, 14) };

    private SetupRunner? _runner;
    private CancellationTokenSource? _cts;
    private SetupRequest? _request;
    /// <summary>Set in place of <see cref="_request"/> when the user signs in with a key that already works.</summary>
    private KeySetupRequest? _keyRequest;
    private TaskCompletionSource<bool>? _question;
    private Phase _phase;
    private bool _canRetry;

    /// <summary>The page on show, counted from 0.</summary>
    public int PageIndex { get; private set; }

    /// <summary>Next, Trust it, Try again: the button the smoke test presses as a user would.</summary>
    internal Button MainButton => _next;

    public SetupWizardForm(TrayApp app, NasProfile? nas)
    {
        _app = app;
        _nas = nas;
        Text = app.Demo ? "Set up Ballast (demo)" : "Set up Ballast";
        Icon = TrayIconRenderer.AppIcon();
        SuspendLayout();
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(560, 520);
        BackColor = _theme.Background;
        ForeColor = _theme.Text;

        _title.Font = new Font("Segoe UI Semibold", 15f);
        var header = new Panel { Dock = DockStyle.Top, Height = 78 };
        header.Controls.Add(_title);

        _back = NewButton("Back");
        _next = NewButton("Next", primary: true);
        _cancel = NewButton("Cancel");
        _copy = NewButton("Copy");
        _pages = [WelcomePage(), NasPage(), ReadyPage(), SignInPage(), TrustPage(), RunningPage(), DonePage()];
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(28, 0, 28, 0) };
        body.Controls.AddRange(_pages);

        _back.Click += (_, _) => GoTo(PageIndex is Trust or Running ? SignIn : PageIndex - 1);
        _next.Click += (_, _) => OnNext();
        _cancel.Click += (_, _) => Close();
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 60, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(20, 13, 20, 0) };
        footer.Paint += (_, e) =>
        {
            using var line = new Pen(_theme.Border);
            e.Graphics.DrawLine(line, 0, 0, footer.Width, 0);
        };
        footer.Controls.AddRange([_cancel, _next, _back]);
        (_back.TabIndex, _next.TabIndex, _cancel.TabIndex) = (0, 1, 2);
        AcceptButton = _next;
        CancelButton = _cancel;

        Controls.Add(body);
        Controls.Add(header);
        Controls.Add(footer);
        Style(this);
        _spin.Tick += (_, _) =>
        {
            _spinFrame++;
            foreach (var (_, mark, _) in _steps.Values)
                if (mark.Tag is StepState.Running) mark.Text = Spinner[_spinFrame % Spinner.Length].ToString();
        };
        ShowPage(Welcome);
        ResumeLayout(false);
        PerformLayout();
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr hwnd, string? app, string? ids);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!_theme.Dark) return;
        // A dark title bar to go with the dark window; ignored before Windows 10 2004.
        var dark = 1;
        try { DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); } catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            EndRun(); // closing cancels a run and forgets the password
            _spin.Dispose();
        }
        base.Dispose(disposing);
    }

    // ---- Pages ----

    private static FlowLayoutPanel Stack(params Control[] controls)
    {
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty, Visible = false };
        stack.Controls.AddRange(controls);
        return stack;
    }

    private static FlowLayoutPanel Page(params Control[] controls)
    {
        var page = Stack(controls);
        page.AutoSize = false;
        page.Dock = DockStyle.Fill;
        return page;
    }

    /// <summary>A paragraph that wraps at the page's width. "&amp;" is a plain character in it, as NAS menu names have one.</summary>
    private static Label Words(string text = "") => new()
    {
        Text = text,
        AutoSize = true,
        UseMnemonic = false,
        MaximumSize = new Size(ContentWidth, 0),
        Margin = new Padding(0, 0, 0, 12),
    };

    private Label Subtle(string text)
    {
        var label = Words(text);
        label.ForeColor = _theme.SubtleText;
        return label;
    }

    /// <summary>A box for text to read or copy: the key to paste, the details of a failure.</summary>
    private static TextBox Output(int height) => new()
    {
        ReadOnly = true,
        Multiline = true,
        ScrollBars = ScrollBars.Vertical,
        Size = new Size(ContentWidth - 3, height),
        Font = new Font("Consolas", 9f),
        Margin = new Padding(3, 0, 0, 8),
    };

    private Button NewButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(92, 32),
            Padding = new Padding(8, 0, 8, 0),
            Margin = new Padding(8, 0, 0, 0),
            FlatStyle = FlatStyle.Flat,
            UseMnemonic = false,
            BackColor = primary ? _theme.Accent : _theme.Surface,
            ForeColor = !primary ? _theme.Text : _theme.Dark ? Color.Black : Color.White,
        };
        button.FlatAppearance.BorderColor = primary ? _theme.Accent : _theme.Border;
        return button;
    }

    /// <summary>The colors the window's own don't reach: text boxes and links keep Windows' unless told.</summary>
    private void Style(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            if (control is TextBox box)
            {
                box.BorderStyle = BorderStyle.FixedSingle;
                box.BackColor = _theme.Surface;
                box.ForeColor = _theme.Text;
                // Windows draws a scroll bar light unless told the box is dark.
                if (_theme.Dark && box.Multiline) box.HandleCreated += (_, _) => SetWindowTheme(box.Handle, "DarkMode_Explorer", null);
            }
            else if (control is LinkLabel link)
            {
                link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = _theme.Accent;
            }
            Style(control);
        }
    }

    private Control WelcomePage()
    {
        var page = Page(
            Words("Ballast shows the Docker containers on your NAS, here in the Windows tray."),
            Words("Setup takes a minute or two. You pick your NAS, type its password once (or none, if you already sign in to it with an SSH key), and Ballast does the rest."),
            Subtle("The password is only used for this setup. Ballast never stores it."));
        if (_app.Demo)
        {
            page.Controls.Add(Subtle("This is the demo: setup talks to a pretend NAS, so you can try every step without one."));
            return page;
        }

        var look = new LinkLabel { Text = "Just look around (demo)", AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        look.LinkClicked += (_, _) =>
        {
            try { Process.Start(Environment.ProcessPath!, "--demo").Dispose(); }
            catch (Exception e) { Log.Write("Start the demo", e); return; }
            Close();
        };
        page.Controls.Add(look);
        return page;
    }

    /// <summary>The gray line under each NAS: what Docker is called there, so the right one is easy to spot.</summary>
    private static string Hint(NasType nas) => nas switch
    {
        NasType.Synology => "DiskStation or RackStation, with Container Manager.",
        NasType.Qnap => "With Container Station.",
        NasType.Unraid => "With Docker turned on.",
        NasType.TrueNas => "Version 24.10 (Electric Eel) or later.",
        NasType.OpenMediaVault => "With Docker from the omv-extras compose plugin.",
        NasType.Asustor => "With Docker Engine from App Central.",
        NasType.TerraMaster => "With Docker Manager.",
        _ => "Any Linux machine with SSH and Docker.",
    };

    private Control NasPage()
    {
        var page = Page();
        foreach (var preset in NasPreset.All)
        {
            var choice = new RadioButton
            {
                Text = preset.Name,
                Tag = preset.Type,
                Checked = preset.Type == (_nas?.NasType ?? NasType.Synology),
                AutoSize = true,
                UseMnemonic = false,
                Font = new Font(Font.FontFamily, 10.5f),
                Margin = Padding.Empty,
            };
            var hint = Subtle(Hint(preset.Type));
            hint.Margin = new Padding(20, 0, 0, 7);
            hint.Click += (_, _) => choice.Checked = true;
            _nasChoices.Add(choice);
            page.Controls.AddRange([choice, hint]);
        }
        return page;
    }

    private NasType SelectedNas => (NasType)_nasChoices.First(choice => choice.Checked).Tag!;

    private Control ReadyPage()
    {
        var page = Page(Words("On the NAS, make sure of these. Then press Next."));
        for (var i = 0; i < _checklist.Length; i++)
        {
            _checklist[i] = new WrappingCheckBox
            {
                AutoSize = true,
                UseMnemonic = false,
                MaximumSize = new Size(ContentWidth, 0),
                Margin = new Padding(0, 0, 0, 10),
                CheckAlign = ContentAlignment.TopLeft,
                TextAlign = ContentAlignment.TopLeft,
            };
            page.Controls.Add(_checklist[i]);
        }
        page.Controls.Add(Subtle("The boxes are only here to help you keep track. Next works with or without them."));
        return page;
    }

    /// <summary>A check box whose words wrap at its widest. Windows Forms measures them on one line and cuts them off there.</summary>
    private sealed class WrappingCheckBox : CheckBox
    {
        public override Size GetPreferredSize(Size proposed)
        {
            var oneLine = base.GetPreferredSize(proposed);
            if (MaximumSize.Width <= 0 || oneLine.Width < MaximumSize.Width) return oneLine;
            // The room the box itself takes is a guess on the wide side: words that wrap a little early still show in full.
            var words = TextRenderer.MeasureText(Text, Font, new Size(MaximumSize.Width - 2 * Font.Height, 0), TextFormatFlags.WordBreak);
            return new Size(MaximumSize.Width, Math.Max(oneLine.Height, words.Height + 4));
        }
    }

    private Control SignInPage()
    {
        var page = Page(_withKey, _signInText);

        if (Parts(_nas?.SshDestination ?? "") is { } now)
        {
            (_host.Text, _user.Text, _port.Text) = (now.Host, now.User, now.Port.ToString());
            _otherPortShown = now.Port != 22;
            _destination.Text = $"{now.User}@{now.Host}";
        }
        else if (_nas is { IsConfigured: true })
        {
            // A Host name from the SSH config: only the path for a key that already works can set that up again.
            _withKey.Checked = true;
            _destination.Text = _nas.SshDestination.Trim();
        }
        _lanHost.Text = _nas?.LanHost ?? "";

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        void Field(Label label, TextBox box)
        {
            label.Anchor = AnchorStyles.Left;
            label.Margin = new Padding(0, 0, 16, 0);
            box.Margin = new Padding(0, 5, 0, 5);
            if (box != _port) box.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            box.TextChanged += (_, _) => _signInError.Text = "";
            grid.Controls.Add(label, 0, grid.RowCount);
            grid.Controls.Add(box, 1, grid.RowCount++);
            box.Tag = label; // shown and hidden with its box
        }
        Field(Words("NAS address"), _host);
        Field(Words("User"), _user);
        Field(Words("Password"), _password);
        Field(Words("SSH destination"), _destination);
        Field(Words("Address for links"), _lanHost);
        Field(_portLabel, _port);
        _port.Anchor = AnchorStyles.Left;
        _portLabel.Visible = _port.Visible = _otherPortShown;
        _otherPort.Visible = !_otherPortShown;
        _otherPort.LinkClicked += (_, _) =>
        {
            _otherPortShown = _portLabel.Visible = _port.Visible = true;
            _otherPort.Visible = false;
            _port.Select();
        };
        _signInError.ForeColor = Theme.Down;
        _signInError.Margin = new Padding(0, 8, 0, 12);

        _demoText.ForeColor = _theme.SubtleText;
        _demoText.Visible = _app.Demo;
        page.Controls.AddRange([grid, _otherPort, _signInError, _demoText]);
        _withKey.CheckedChanged += (_, _) =>
        {
            _signInError.Text = "";
            ShowSignInFields();
            (_withKey.Checked ? _destination : _host).Select();
        };
        ShowSignInFields();
        return page;
    }

    /// <summary>The password setup's fields, or the ones for a key that already works.</summary>
    private void ShowSignInFields()
    {
        var key = _withKey.Checked;
        foreach (var (box, shown) in new[] { (_host, !key), (_user, !key), (_password, !key), (_destination, key), (_lanHost, key) })
            box.Visible = ((Control)box.Tag!).Visible = shown;
        _signInText.Text = key
            ? "Ballast signs in as you do, with your own key and SSH config, and needs no password. Address for links is only needed when the destination is a name from your SSH config. Nothing is installed on the NAS: Ballast sends its script with each refresh. To install its agent there, set up with a password instead."
            : "The account you sign in to the NAS with. Ballast uses the password once, for this setup, and doesn't keep it.";
        _demoText.Text = key
            ? "Demo: a pretend NAS answers, so any destination works. One with \"wrong\" in it shows a key the NAS refuses."
            : "Demo: a pretend NAS answers, so any address, user and password work. The password \"wrong\" shows a sign-in that fails, and \"no-docker\" a NAS without Docker.";
    }

    /// <summary>Host, user and port of a saved destination. Null for an ssh config name, which says none of them.</summary>
    private static (string Host, string User, int Port)? Parts(string destination)
    {
        destination = destination.Trim();
        if (destination.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(destination, UriKind.Absolute, out var uri) && uri.UserInfo.Length > 0 && uri.Host.Length > 0
                ? (uri.Host.Trim('[', ']'), uri.UserInfo, uri.Port > 0 ? uri.Port : 22)
                : null;
        var at = destination.LastIndexOf('@');
        return at > 0 && at < destination.Length - 1 ? (destination[(at + 1)..], destination[..at], 22) : null;
    }

    private Control TrustPage()
    {
        _fingerprint.Font = new Font("Consolas", 10f);
        return Page(
            _trustText,
            _fingerprint,
            Words("On your own network this is normal. Trust it, and this PC remembers the NAS from now on."),
            Subtle("Your password isn't sent until you do."));
    }

    private Control RunningPage()
    {
        var page = Page();
        foreach (var (step, _, _) in StepTexts)
        {
            var mark = new Label { Size = new Size(26, 24), TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI Symbol", 10.5f), Margin = Padding.Empty };
            var text = Words();
            text.Font = new Font(Font.FontFamily, 10f);
            text.MaximumSize = new Size(ContentWidth - 26, 0);
            text.Margin = new Padding(0, 2, 0, 0);
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
            row.Controls.AddRange([mark, text]);
            _steps[step] = (row, mark, text);
            page.Controls.Add(row);
        }

        _copy.Margin = new Padding(3, 0, 0, 0);
        _copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(_key.Text);
                _copy.Text = "Copied";
            }
            catch (ExternalException)
            {
                // Another app holds the clipboard. The key is selected, so Ctrl+C is all it takes.
                _key.Select();
                _key.SelectAll();
                _copy.Text = "Couldn't copy: press Ctrl+C";
            }
        };
        _paste.Margin = _failure.Margin = new Padding(0, 10, 0, 0);
        _paste.Controls.AddRange([_pasteText, _key, _copy]);

        _showDetails.LinkClicked += (_, _) => ShowDetails(!_details.Visible);
        _failure.Controls.AddRange([_failureText, _showDetails, _details]);

        page.Controls.AddRange([_paste, _failure]);
        return page;
    }

    private void ShowDetails(bool shown)
    {
        _details.Visible = shown;
        _showDetails.Text = shown ? "Hide details" : "Show details";
    }

    private Control DonePage()
    {
        _connected.Font = new Font(Font.FontFamily, 11f);
        _connected.Margin = new Padding(0, 0, 0, 4);
        _found.ForeColor = _theme.SubtleText;
        _startup.Checked = _app.Settings.StartWithWindows;
        if (_app.Demo)
        {
            // Off in the demo, as in Settings. Not with Enabled: that draws the words dark, which the dark theme can't show.
            _startup.AutoCheck = false;
            _startup.ForeColor = _theme.SubtleText;
        }
        _startup.CheckedChanged += (_, _) =>
        {
            _app.Settings.StartWithWindows = _startup.Checked;
            _app.Settings.Save();
            _app.SettingsChanged();
        };
        return Page(
            _connected,
            _found,
            _startup,
            Subtle("Ballast lives in the tray, next to the clock. If its icon isn't there, look under the ^ arrow."));
    }

    // ---- Moving between pages ----

    /// <summary>
    /// Opens a page directly, as Back does. Leaving a run this way ends it. The pages from
    /// "Is this your NAS?" on only have something to say during a run, which Next starts.
    /// </summary>
    public void GoTo(int page)
    {
        if (PageIndex is Trust or Running && page is not (Trust or Running)) EndRun();
        ShowPage(page);
    }

    private void ShowPage(int page)
    {
        if (page == GetReady)
        {
            var list = SetupPlan.For(SelectedNas).Checklist;
            for (var i = 0; i < _checklist.Length; i++)
            {
                var text = i < list.Count ? list[i] : "";
                if (_checklist[i].Text != text) _checklist[i].Checked = false; // another NAS, another list
                _checklist[i].Text = text;
                _checklist[i].Visible = text.Length > 0;
            }
        }
        else if (page == SignIn)
        {
            _host.PlaceholderText = NasPreset.For(SelectedNas).ExampleDestination.Split('@')[^1];
            // The usual account of this kind of NAS, unless the box holds a name the user typed.
            if (_user.Text == _suggestedUser) _user.Text = _suggestedUser = SetupPlan.For(SelectedNas).DefaultUser;
        }

        PageIndex = page;
        _title.Text = Titles[page];
        for (var i = 0; i < _pages.Length; i++) _pages[i].Visible = i == page;

        var working = page == Running && _phase == Phase.Working;
        var finished = page == Done || (page == Running && _phase == Phase.Succeeded);
        _back.Visible = page != Welcome && !working && !finished;
        _next.Visible = !working && !(page == Running && _phase == Phase.Failed && !_canRetry);
        // Enter mustn't trust a fingerprint nobody looked at: on that page only a click (or Tab, then Enter) does.
        AcceptButton = page == Trust ? null : _next;
        _cancel.Visible = !finished;
        _next.Text = page switch
        {
            Trust => "Trust it",
            Running when _phase == Phase.Pasting => "I've pasted it",
            Running when _phase == Phase.Failed => "Try again",
            Done => "Open Ballast",
            _ => "Next",
        };

        Control first = page switch
        {
            PickNas => _nasChoices.First(choice => choice.Checked),
            SignIn when _withKey.Checked => _destination,
            SignIn => _host.TextLength == 0 ? _host : _user.TextLength == 0 ? _user : _password,
            Trust => _fingerprint,
            _ => _next.Visible ? _next : _back,
        };
        first.Select();
    }

    private void OnNext()
    {
        switch (PageIndex)
        {
            case SignIn:
                var port = !_otherPortShown ? 22 : int.TryParse(_port.Text.Trim(), out var typed) ? typed : 0;
                var request = new SetupRequest(SelectedNas, _host.Text.Trim(), port, _user.Text.Trim(), _password.Text);
                var keyRequest = new KeySetupRequest(SelectedNas, _destination.Text.Trim(), port, _lanHost.Text.Trim());
                if ((_withKey.Checked ? SetupRunner.Validate(keyRequest) : SetupRunner.Validate(request)) is { } problem)
                {
                    _signInError.Text = problem;
                    return;
                }
                _request = _withKey.Checked ? null : request;
                _keyRequest = _withKey.Checked ? keyRequest : null;
                Run();
                break;
            case Trust:
                Answer();
                ShowPage(Running);
                break;
            case Running when _phase == Phase.Pasting:
                Answer();
                _paste.Visible = false;
                _phase = Phase.Working;
                ShowPage(Running);
                break;
            case Running when _phase == Phase.Failed:
                Run(); // the same answers again, after something was put right on the NAS
                break;
            case Done:
                Close();
                _app.ShowPopup();
                break;
            default:
                ShowPage(PageIndex + 1);
                break;
        }
    }

    // ---- The run ----

    private async void Run()
    {
        var (request, keyRequest) = (_request, _keyRequest);
        var nasType = request?.Nas ?? keyRequest!.Nas;
        var cts = _cts = new CancellationTokenSource();
        var runner = _runner = _app.NewSetupRunner(request);
        // A run that was left may still report. Only the window's current run gets to change it.
        runner.Progress += (step, state, found) => OnUi(() => { if (runner == _runner) ShowStep(step, state, found); });
        runner.ConfirmNewHost = key => Ask(runner, cts.Token, () =>
        {
            _trustText.Text = $"First time connecting to {request!.Host}. Its fingerprint is:";
            _fingerprint.Text = key.Sha256Fingerprint;
            ShowPage(Trust);
        });
        runner.ConfirmKeyPasted = publicKey => Ask(runner, cts.Token, () =>
        {
            _pasteText.Text = $"This NAS keeps keys in its own settings. Copy this one, paste it there under {SetupPlan.For(nasType).PasteLocation}, and save.";
            _key.Text = publicKey;
            _copy.Text = "Copy";
            _paste.Visible = true;
            _phase = Phase.Pasting;
            ShowPage(Running);
        });

        _phase = Phase.Working;
        _paste.Visible = _failure.Visible = false;
        foreach (var (step, _, _) in StepTexts) ShowStep(step, null);
        // The agent's line shows where this kind of NAS gets one, or once setup finds it has to install it after all.
        _steps[SetupStep.InstallAgent].Row.Visible = request is not null && SetupPlan.For(nasType).InstallAgent;
        _spin.Start();
        ShowPage(Running);
        try
        {
            var result = await (request is not null ? runner.RunAsync(request, _nas, cts.Token) : runner.RunWithKeyAsync(keyRequest!, _nas, cts.Token));
            if (runner != _runner) return; // left or closed while it ran
            EndRun();
            _app.SetupFinished(result.Profile);
            _connected.Text = $"Connected to {result.Profile.SshDestination}.";
            _phase = Phase.Succeeded;
        }
        catch (SetupException e)
        {
            if (runner != _runner) return;
            if (e.Kind is SetupErrorKind.WrongPassword or SetupErrorKind.SshNotAllowed or SetupErrorKind.HostKeyRejected or SetupErrorKind.BadInput)
            {
                // The same password again can't help, and each refused one counts toward the NAS's lockout (DSM's Auto Block).
                EndRun(); // clears the password box
                ShowPage(SignIn); // focuses it
                _signInError.Text = e.Message;
                return;
            }
            // A new fingerprint is for the user to sort out (see Details), not something a retry fixes.
            _canRetry = e.Kind is not (SetupErrorKind.HostKeyChanged or SetupErrorKind.HostKeyMismatch);
            _spin.Stop();
            _failureText.Text = e.Message;
            _details.Text = e.Details.ReplaceLineEndings("\r\n");
            _showDetails.Visible = e.Details.Length > 0;
            ShowDetails(false);
            _paste.Visible = false;
            _failure.Visible = true;
            _phase = Phase.Failed;
        }
        ShowPage(Running);
    }

    /// <summary>Stops being in a run: cancels it if it is still going, and forgets the password.</summary>
    private void EndRun()
    {
        _cts?.Cancel(); // a question the run is waiting on is answered no (see Ask)
        _cts = null;
        _runner = null;
        _request = null;
        _keyRequest = null;
        _question = null;
        _password.Clear();
        _spin.Stop();
    }

    /// <summary>Puts one of the run's two questions on the window. The answer is the main button, or no when the run is left.</summary>
    private Task<bool> Ask(SetupRunner runner, CancellationToken left, Action show)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        left.Register(() => answer.TrySetResult(false));
        OnUi(() =>
        {
            if (runner != _runner) return;
            _question = answer;
            show();
        });
        return answer.Task;
    }

    private void Answer()
    {
        _question?.TrySetResult(true);
        _question = null;
    }

    /// <summary>Runs on the window's own thread, as setup may report from another one. What arrives after the window closed is dropped.</summary>
    private void OnUi(Action action)
    {
        if (InvokeRequired)
        {
            try { BeginInvoke(() => { if (!IsDisposed) action(); }); }
            catch (InvalidOperationException) { /* the window closed in between */ }
        }
        else if (!IsDisposed) action();
    }

    /// <summary>One line of the list. A step can fail without having started, so every report sets the whole line.</summary>
    private void ShowStep(SetupStep step, StepState? state, string? found = null)
    {
        var (row, mark, text) = _steps[step];
        var (_, toDo, finished) = StepTexts.First(texts => texts.Step == step);
        mark.Tag = state;
        (mark.Text, mark.ForeColor) = state switch
        {
            StepState.Running => (Spinner[..1], _theme.Accent),
            StepState.Done => ("✓", Theme.Healthy),
            StepState.Failed => ("✗", Theme.Down),
            _ => ("○", _theme.Border),
        };
        text.Text = state != StepState.Done ? toDo : found is null ? finished : $"{finished}: {found}";
        text.ForeColor = state is null ? _theme.SubtleText : _theme.Text;
        if (state is not null) row.Visible = state != StepState.Skipped;
        if (step == SetupStep.Check && state == StepState.Done) _found.Text = found ?? "";
    }
}
