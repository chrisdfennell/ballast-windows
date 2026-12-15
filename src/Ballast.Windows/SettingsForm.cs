// Ballast for Windows — GPL-3.0.

using System.Diagnostics;

namespace Ballast.Windows;

internal sealed class SettingsForm : Form
{
    private readonly TrayApp _app;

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
    private readonly NumericUpDown _diskWarning = new() { Minimum = 50, Maximum = 99, Width = 60 };
    private readonly ComboBox _sort = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _shortNames = new() { Text = "Shorten names inside a compose stack (immich-server shows as server)", AutoSize = true };
    private readonly CheckBox _probe = new() { Text = "Also check that each web page answers (marks a container as degraded if not)", AutoSize = true };
    private readonly CheckBox _notify = new() { Text = "Notify me when a container stops unexpectedly", AutoSize = true };
    private readonly CheckBox _updates = new() { Text = "Check Docker Hub, GHCR and other registries for newer images", AutoSize = true };
    private readonly CheckBox _appUpdates = new() { Text = "Check for new versions of Ballast (asks GitHub once a day)", AutoSize = true };
    private readonly CheckBox _startup = new() { Text = "Start Ballast when I sign in to Windows", AutoSize = true };

    private readonly ListBox _hidden = new() { Height = 120, IntegralHeight = false };

    public SettingsForm(TrayApp app)
    {
        _app = app;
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

        // The setup wizard owns the connection: this tab says where it stands, and keeps the fields for changes by hand.
        var s = _app.Settings;
        var status = new Label
        {
            Text = s.IsConfigured ? $"Connected to {s.Primary.SshDestination.Trim()} ({NasPreset.For(s.Primary.NasType).Name.Split(" (")[0]})" : "Not set up yet",
            AutoSize = true,
            UseMnemonic = false,
            Anchor = AnchorStyles.Left,
        };
        var setup = new Button { Text = s.IsConfigured ? "Run setup again…" : "Set up…", AutoSize = true };
        setup.Click += (_, _) =>
        {
            Save(); // what was changed on the other tabs is kept, and the wizard starts from it
            Close();
            _app.ShowSetup();
        };
        var statusRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 3, 0, 6) };
        statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        statusRow.Controls.Add(status, 0, 0);
        statusRow.Controls.Add(setup, 1, 0);
        Row(grid, null, statusRow);

        var advanced = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty, Visible = false };
        advanced.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        advanced.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var showAdvanced = new Button { Text = "▸ Advanced", AutoSize = true, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 3, 3, 3) };
        showAdvanced.FlatAppearance.BorderSize = 0;
        showAdvanced.Click += (_, _) =>
        {
            advanced.Visible = !advanced.Visible;
            showAdvanced.Text = advanced.Visible ? "▾ Advanced" : "▸ Advanced";
        };
        Row(grid, null, showAdvanced);

        Row(advanced, "SSH destination", _destination, "user@host, or a Host name from your %USERPROFILE%\\.ssh\\config file.");
        Row(advanced, "Hostname for links", _lanHost, "Optional. Used to build web UI links; taken from the destination if blank.");
        Row(advanced, "Remote hostname", _remoteHost, "Optional, e.g. a Tailscale name. Used when the one above doesn't answer.");

        _mode.Items.Add("Send the script with each call (nothing installed)");
        _mode.Items.Add("Installed on the NAS (run deploy.ps1 once)");
        _mode.SelectedIndexChanged += (_, _) => _agentPath.Enabled = _mode.SelectedIndex == 1;
        Row(advanced, "Agent", _mode);
        Row(advanced, "Agent path", _agentPath);
        Row(advanced, null, _sudo);
        Row(advanced, "SSH program", _sshExe, "Blank uses Windows' built-in OpenSSH client.");

        var testRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        testRow.Controls.Add(_test);
        testRow.Controls.Add(_testResult);
        _test.Click += async (_, _) => await TestAsync();
        Row(advanced, null, testRow);

        Row(grid, null, advanced);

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
        var disk = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        disk.Controls.Add(new Label { Text = "Warn me when a disk on the NAS is", AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
        disk.Controls.Add(_diskWarning);
        disk.Controls.Add(new Label { Text = "% full", AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
        Row(grid, null, disk);
        Row(grid, null, _updates);
        Row(grid, null, _appUpdates);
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
                   "The only things it sends beyond your network are the image-update check and the daily check for a new " +
                   "version of Ballast on GitHub. You can turn off either under General.",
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
        var nas = s.Primary;
        _destination.Text = nas.SshDestination;
        _destination.PlaceholderText = NasPreset.For(nas.NasType).ExampleDestination;
        _lanHost.Text = nas.LanHost;
        _remoteHost.Text = nas.RemoteHost;
        _mode.SelectedIndex = nas.AgentMode == AgentMode.Inline ? 0 : 1;
        _agentPath.Text = nas.AgentPath;
        _agentPath.Enabled = nas.AgentMode == AgentMode.Installed;
        _sudo.Checked = nas.UseSudo;
        _sshExe.Text = nas.SshExecutable;
        _autoRefresh.Checked = s.AutoRefreshEnabled;
        _interval.Value = (decimal)Math.Clamp(s.RefreshIntervalSeconds, 10, 3600);
        _hotkey.Text = s.Hotkey;
        _sort.SelectedIndex = s.SortOrder == ContainerSortOrder.Status ? 0 : 1;
        _shortNames.Checked = s.HideProjectNames;
        _probe.Checked = s.ProbeEnabled;
        _notify.Checked = s.NotifyOnUnexpectedExit;
        _diskWarning.Value = Math.Clamp(s.DiskWarningPercent, 50, 99);
        _updates.Checked = s.ImageUpdateChecksEnabled;
        _appUpdates.Checked = s.CheckForAppUpdates;
        _appUpdates.Enabled = !_app.Demo;
        _startup.Checked = s.StartWithWindows;
        _startup.Enabled = !_app.Demo;
        LoadHidden();
    }

    private void LoadHidden()
    {
        _hidden.Items.Clear();
        foreach (var name in _app.Store.HiddenContainerNames) _hidden.Items.Add(name);
    }

    private NasProfile Candidate()
    {
        var c = new NasProfile
        {
            NasType = _app.Settings.Primary.NasType, // the wizard's to change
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
        var nas = s.Primary;
        // Another box now: its disks start from nothing, not from the old one's warnings.
        if (nas.SshDestination.Trim() != c.SshDestination) _app.ForgetDisks(nas.Id);
        nas.SshDestination = c.SshDestination;
        nas.LanHost = c.LanHost;
        nas.RemoteHost = c.RemoteHost;
        nas.AgentMode = c.AgentMode;
        nas.AgentPath = c.AgentPath;
        nas.UseSudo = c.UseSudo;
        nas.SshExecutable = c.SshExecutable;
        if (nas.Name.Trim().Length == 0) nas.Name = nas.EffectiveLanHost;
        s.AutoRefreshEnabled = _autoRefresh.Checked;
        s.RefreshIntervalSeconds = (double)_interval.Value;
        s.Hotkey = _hotkey.Text.Trim();
        s.SortOrder = _sort.SelectedIndex == 0 ? ContainerSortOrder.Status : ContainerSortOrder.Name;
        s.HideProjectNames = _shortNames.Checked;
        s.ProbeEnabled = _probe.Checked;
        s.NotifyOnUnexpectedExit = _notify.Checked;
        s.DiskWarningPercent = (int)_diskWarning.Value;
        s.ImageUpdateChecksEnabled = _updates.Checked;
        s.CheckForAppUpdates = _appUpdates.Checked;
        s.StartWithWindows = _startup.Checked;
        if (s.IsConfigured) s.HasCompletedOnboarding = true;
        s.Save();
        _app.SettingsChanged();
    }
}
