// Ballast for Windows — GPL-3.0.

using System.Diagnostics;

namespace Ballast.Windows;

internal sealed class SettingsForm : Form
{
    private readonly TrayApp _app;
    private readonly bool _firstRun;

    private readonly ComboBox _nasType = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _steps = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true };
    private readonly TextBox _destination = new();
    private readonly TextBox _lanHost = new();
    private readonly TextBox _remoteHost = new();
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _agentPath = new();
    private readonly CheckBox _sudo = new() { Text = "Use sudo (needed unless you sign in as root or a docker-group user)", AutoSize = true };
    private readonly TextBox _sshExe = new();
    private readonly Button _test = new() { Text = "Test connection", AutoSize = true };
    private readonly Label _testResult = new() { AutoSize = true, MaximumSize = new Size(460, 0) };

    private readonly CheckBox _autoRefresh = new() { Text = "Refresh automatically every", AutoSize = true };
    private readonly NumericUpDown _interval = new() { Minimum = 10, Maximum = 3600, Increment = 5, Width = 70 };
    private readonly TextBox _hotkey = new() { Width = 160 };
    private readonly ComboBox _sort = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _shortNames = new() { Text = "Shorten names inside a compose stack (immich-server shows as server)", AutoSize = true };
    private readonly CheckBox _probe = new() { Text = "Also check that each web page answers (marks a container as degraded if not)", AutoSize = true };
    private readonly CheckBox _notify = new() { Text = "Notify me when a container stops unexpectedly", AutoSize = true };
    private readonly CheckBox _updates = new() { Text = "Check Docker Hub, GHCR and other registries for newer images", AutoSize = true };
    private readonly CheckBox _startup = new() { Text = "Start Ballast when I sign in to Windows", AutoSize = true };

    private readonly ListBox _hidden = new() { Height = 120, IntegralHeight = false };

    public SettingsForm(TrayApp app, bool firstRun)
    {
        _app = app;
        _firstRun = firstRun;
        Text = app.Demo ? "Ballast Settings (demo)" : "Ballast Settings";
        Icon = TrayIconRenderer.AppIcon();
        SuspendLayout();
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(560, 640);
        MinimumSize = new Size(520, 520);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(ConnectionPage());
        tabs.TabPages.Add(GeneralPage());
        tabs.TabPages.Add(HiddenPage());
        tabs.TabPages.Add(AboutPage());

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
        var save = new Button { Text = "Save", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        save.Click += (_, _) => { Save(); Close(); };
        cancel.Click += (_, _) => Close();
        buttons.Controls.AddRange([cancel, save]);
        AcceptButton = save;
        CancelButton = cancel;

        Controls.Add(tabs);
        Controls.Add(buttons);
        LoadValues();
        ResumeLayout(false);
        PerformLayout();
    }

    // ---- Pages ----

    private static TableLayoutPanel Grid()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true, Padding = new Padding(10) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return grid;
    }

    private static void Row(TableLayoutPanel grid, string? label, Control control, string? help = null)
    {
        var r = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (label is not null)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) }, 0, r);
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            grid.Controls.Add(control, 1, r);
        }
        else
        {
            if (control is TextBox or ListBox) control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            grid.Controls.Add(control, 0, r);
            grid.SetColumnSpan(control, 2);
        }
        if (help is not null)
        {
            var h = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var helpLabel = new Label { Text = help, AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(420, 0), Margin = new Padding(3, 0, 3, 6) };
            grid.Controls.Add(helpLabel, 1, h);
        }
    }

    private TabPage ConnectionPage()
    {
        var page = new TabPage("Connection");
        var grid = Grid();

        foreach (var p in NasPreset.All) _nasType.Items.Add(p.Name);
        _nasType.SelectedIndexChanged += (_, _) => OnNasTypeChanged();
        Row(grid, "NAS type", _nasType);
        _steps.Height = 150;
        Row(grid, null, _steps);

        Row(grid, "SSH destination", _destination, "user@host, or a Host name from your %USERPROFILE%\\.ssh\\config file.");
        Row(grid, "Hostname for links", _lanHost, "Optional. Used to build web UI links; taken from the destination if blank.");
        Row(grid, "Remote hostname", _remoteHost, "Optional, e.g. a Tailscale name. Used when the one above doesn't answer.");

        _mode.Items.Add("Send the script with each call (nothing installed)");
        _mode.Items.Add("Installed on the NAS (run deploy.ps1 once)");
        _mode.SelectedIndexChanged += (_, _) => _agentPath.Enabled = _mode.SelectedIndex == 1;
        Row(grid, "Agent", _mode);
        Row(grid, "Agent path", _agentPath);
        Row(grid, null, _sudo);
        Row(grid, "SSH program", _sshExe, "Blank uses Windows' built-in OpenSSH client.");

        var testRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        testRow.Controls.Add(_test);
        testRow.Controls.Add(_testResult);
        _test.Click += async (_, _) => await TestAsync();
        Row(grid, null, testRow);

        page.Controls.Add(grid);
        return page;
    }

    private TabPage GeneralPage()
    {
        var page = new TabPage("General");
        var grid = Grid();

        var refresh = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        refresh.Controls.Add(_autoRefresh);
        refresh.Controls.Add(_interval);
        refresh.Controls.Add(new Label { Text = "seconds", AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
        Row(grid, null, refresh);
        Row(grid, "Shortcut", _hotkey, "Opens Ballast from anywhere, e.g. Ctrl+Alt+B. Leave blank for none.");
        _sort.Items.AddRange(["Problems first", "Name"]);
        Row(grid, "Sort", _sort);
        Row(grid, null, _shortNames);
        Row(grid, null, _probe);
        Row(grid, null, _notify);
        Row(grid, null, _updates);
        Row(grid, null, _startup);

        var actions = new FlowLayoutPanel { AutoSize = true };
        var checkNow = new Button { Text = "Check for image updates now", AutoSize = true };
        checkNow.Click += async (_, _) => { checkNow.Enabled = false; await _app.Store.CheckForUpdatesAsync(); checkNow.Enabled = true; };
        var testNotification = new Button { Text = "Send a test notification", AutoSize = true };
        testNotification.Click += (_, _) =>
        {
            var was = _app.Settings.NotifyOnUnexpectedExit;
            _app.Settings.NotifyOnUnexpectedExit = true;
            _app.Store.SendTestNotification();
            _app.Settings.NotifyOnUnexpectedExit = was;
        };
        actions.Controls.AddRange([checkNow, testNotification]);
        Row(grid, null, actions);

        page.Controls.Add(grid);
        return page;
    }

    private TabPage HiddenPage()
    {
        var page = new TabPage("Hidden");
        var grid = Grid();
        Row(grid, null, new Label { Text = "Containers you've hidden from the list. They're still checked, just not shown.", AutoSize = true, MaximumSize = new Size(460, 0) });
        _hidden.Dock = DockStyle.Fill;
        Row(grid, null, _hidden);
        var unhide = new Button { Text = "Show again", AutoSize = true };
        unhide.Click += (_, _) =>
        {
            if (_hidden.SelectedItem is string name) { _app.Store.Unhide(name); LoadHidden(); }
        };
        Row(grid, null, unhide);
        page.Controls.Add(grid);
        return page;
    }

    private static TabPage AboutPage()
    {
        var page = new TabPage("About");
        var text = new LinkLabel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            Text = $"Ballast for Windows {typeof(SettingsForm).Assembly.GetName().Version?.ToString(3)}\n\n" +
                   "A Windows port of Ballast, the macOS menu bar app by Bryan Manio:\n" +
                   "https://github.com/bryanmanio/ballast\n\n" +
                   "Free software under the GNU General Public License, version 3. " +
                   "See LICENSE in the app folder. There is no warranty.\n\n" +
                   "Ballast reads your containers over SSH with your own key. It stores no passwords. " +
                   "The only thing it sends beyond your network is the image-update check, which you can turn off under General.",
        };
        var url = "https://github.com/bryanmanio/ballast";
        var start = text.Text.IndexOf(url, StringComparison.Ordinal);
        text.Links.Add(start, url.Length, url);
        text.LinkClicked += (_, e) => Process.Start(new ProcessStartInfo((string)e.Link!.LinkData!) { UseShellExecute = true });
        page.Controls.Add(text);
        return page;
    }

    // ---- Values ----

    private void LoadValues()
    {
        var s = _app.Settings;
        _nasType.SelectedIndex = NasPreset.All.ToList().FindIndex(p => p.Type == s.NasType);
        _destination.Text = s.SshDestination;
        _lanHost.Text = s.LanHost;
        _remoteHost.Text = s.RemoteHost;
        _mode.SelectedIndex = s.AgentMode == AgentMode.Inline ? 0 : 1;
        _agentPath.Text = s.AgentPath;
        _agentPath.Enabled = s.AgentMode == AgentMode.Installed;
        _sudo.Checked = s.UseSudo;
        _sshExe.Text = s.SshExecutable;
        _autoRefresh.Checked = s.AutoRefreshEnabled;
        _interval.Value = (decimal)Math.Clamp(s.RefreshIntervalSeconds, 10, 3600);
        _hotkey.Text = s.Hotkey;
        _sort.SelectedIndex = s.SortOrder == ContainerSortOrder.Status ? 0 : 1;
        _shortNames.Checked = s.HideProjectNames;
        _probe.Checked = s.ProbeEnabled;
        _notify.Checked = s.NotifyOnUnexpectedExit;
        _updates.Checked = s.ImageUpdateChecksEnabled;
        _startup.Checked = s.StartWithWindows;
        _startup.Enabled = !_app.Demo;
        LoadHidden();
        ShowSteps();
        if (_firstRun && !s.IsConfigured) _destination.PlaceholderText = NasPreset.For(s.NasType).ExampleDestination;
    }

    private void LoadHidden()
    {
        _hidden.Items.Clear();
        foreach (var name in _app.Store.HiddenContainerNames) _hidden.Items.Add(name);
    }

    private NasPreset SelectedPreset => NasPreset.All[Math.Max(0, _nasType.SelectedIndex)];

    private bool _loading = true;

    private void OnNasTypeChanged()
    {
        ShowSteps();
        _destination.PlaceholderText = SelectedPreset.ExampleDestination;
        if (_loading) { _loading = false; return; }
        _mode.SelectedIndex = SelectedPreset.Mode == AgentMode.Inline ? 0 : 1;
        _sudo.Checked = SelectedPreset.UseSudo;
    }

    private void ShowSteps()
    {
        var p = SelectedPreset;
        _steps.Text = p.Summary + "\r\n\r\n" + string.Join("\r\n", p.Steps.Select((s, i) => $"{i + 1}. {s}"))
                      + "\r\n\r\nThe scripts mentioned are in the nas folder next to Ballast.exe. Full notes are in README.md.";
    }

    private AppSettings Candidate()
    {
        var c = new AppSettings
        {
            NasType = SelectedPreset.Type,
            SshDestination = _destination.Text.Trim(),
            LanHost = _lanHost.Text.Trim(),
            RemoteHost = _remoteHost.Text.Trim(),
            AgentMode = _mode.SelectedIndex == 0 ? AgentMode.Inline : AgentMode.Installed,
            AgentPath = _agentPath.Text.Trim().Length > 0 ? _agentPath.Text.Trim() : SshContainerSource.DefaultAgentPath,
            UseSudo = _sudo.Checked,
            SshExecutable = _sshExe.Text.Trim(),
        };
        return c;
    }

    private async Task TestAsync()
    {
        _test.Enabled = false;
        _testResult.ForeColor = SystemColors.ControlText;
        _testResult.Text = "Connecting…";
        var candidate = Candidate();
        if (!candidate.IsConfigured && !_app.Demo)
        {
            _testResult.Text = "Enter the SSH destination first.";
            _test.Enabled = true;
            return;
        }
        var (check, error) = await _app.Store.TestConnectionAsync(candidate);
        if (IsDisposed) return;
        if (check is not null)
        {
            _testResult.ForeColor = Color.FromArgb(0x1e, 0x7e, 0x34);
            var who = check.EffectiveUid == 0 ? "as root" : $"as user id {check.EffectiveUid} (Docker access via the docker group)";
            _testResult.Text = $"Connected. Docker {check.DockerServerVersion} at {check.DockerPath}, running {who}.";
        }
        else
        {
            _testResult.ForeColor = Color.FromArgb(0xb0, 0x2a, 0x20);
            _testResult.Text = $"{error!.Title}.\n{error.Hint}" + (string.IsNullOrWhiteSpace(error.Detail) ? "" : $"\n\nDetails: {error.Detail}");
        }
        _test.Enabled = true;
    }

    private void Save()
    {
        var s = _app.Settings;
        var c = Candidate();
        s.NasType = c.NasType;
        s.SshDestination = c.SshDestination;
        s.LanHost = c.LanHost;
        s.RemoteHost = c.RemoteHost;
        s.AgentMode = c.AgentMode;
        s.AgentPath = c.AgentPath;
        s.UseSudo = c.UseSudo;
        s.SshExecutable = c.SshExecutable;
        s.AutoRefreshEnabled = _autoRefresh.Checked;
        s.RefreshIntervalSeconds = (double)_interval.Value;
        s.Hotkey = _hotkey.Text.Trim();
        s.SortOrder = _sort.SelectedIndex == 0 ? ContainerSortOrder.Status : ContainerSortOrder.Name;
        s.HideProjectNames = _shortNames.Checked;
        s.ProbeEnabled = _probe.Checked;
        s.NotifyOnUnexpectedExit = _notify.Checked;
        s.ImageUpdateChecksEnabled = _updates.Checked;
        s.StartWithWindows = _startup.Checked;
        if (s.IsConfigured) s.HasCompletedOnboarding = true;
        s.Save();
        _app.SettingsChanged();
    }
}
