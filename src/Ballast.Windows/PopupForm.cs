// Ballast for Windows — GPL-3.0.

using System.Runtime.InteropServices;

namespace Ballast.Windows;

/// <summary>The window that opens from the tray icon, standing in for the Mac menu bar popover.</summary>
internal sealed class PopupForm : Form
{
    private readonly TrayApp _app;
    private Theme _theme = Theme.Current();
    private readonly Label _title = new();
    private readonly Label _summary = new();
    private readonly FlatGlyphButton _refresh;
    private readonly FlatGlyphButton _history;
    private readonly FlatGlyphButton _settings;
    private readonly TabButton _runningTab = new() { Text = "Running" };
    private readonly TabButton _stoppedTab = new() { Text = "Stopped" };
    private readonly TextBox _filter = new() { BorderStyle = BorderStyle.FixedSingle };
    private readonly Label _banner = new() { AutoSize = false, Padding = new Padding(8, 6, 8, 6), Visible = false, Cursor = Cursors.Hand };
    private readonly Label _diskBanner = new() { AutoSize = false, Padding = new Padding(8, 6, 8, 6), Visible = false, UseMnemonic = false };
    private readonly ContainerList _list;
    private readonly LinkLabel _footer = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, LinkBehavior = LinkBehavior.HoverUnderline };
    private bool _showStopped;
    private string? _bannerAction;
    // Control.Visible reads false while the window itself is hidden, so keep our own flag for layout.
    private bool _bannerShown;
    private bool _diskBannerShown;
    private ContainerStore? _bannerStore;
    /// <summary>For the smoke test.</summary>
    internal string DiskBannerText => _diskBannerShown ? _diskBanner.Text : "";
    internal ContainerList List => _list;

    public PopupForm(TrayApp app)
    {
        _app = app;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        Text = "Ballast";
        Icon = TrayIconRenderer.AppIcon();
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.None; // laid out by hand, per monitor DPI
        Padding = new Padding(1);

        _list = new ContainerList(app, _theme) { Font = Font };
        _list.ContentHeightChanged += (_, _) => LayoutControls();

        _refresh = new FlatGlyphButton("", "Refresh (Ctrl+R)");
        _history = new FlatGlyphButton("", "History (Ctrl+Y)");
        _settings = new FlatGlyphButton("", "Settings (Ctrl+,)");
        _refresh.Click += async (_, _) => await _app.RefreshAllNowAsync();
        _history.Click += (_, _) => _app.ShowHistory();
        _settings.Click += (_, _) => _app.ShowSettings();

        _title.Text = app.Demo ? "Ballast  (demo)" : "Ballast";
        _title.Font = new Font("Segoe UI Semibold", 11f);
        _title.AutoSize = true;
        _summary.AutoSize = false;
        _summary.AutoEllipsis = true;

        _runningTab.Click += (_, _) => { _showStopped = false; Render(); };
        _stoppedTab.Click += (_, _) => { _showStopped = true; Render(); };
        _filter.PlaceholderText = "Filter (Ctrl+F)";
        _filter.TextChanged += (_, _) => Render();
        _filter.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Down) { _list.Focus(); _list.SelectFirst(); e.Handled = true; }
        };
        _banner.Click += (_, _) => OnBannerClick();
        _footer.LinkClicked += (_, _) => { Hide(); _app.OpenNewerRelease(); };

        Controls.AddRange([_title, _summary, _refresh, _history, _settings, _runningTab, _stoppedTab, _filter, _diskBanner, _banner, _list, _footer]);
        ApplyTheme();
        Render();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            cp.ExStyle |= 0x00000080;    // WS_EX_TOOLWINDOW: no Alt+Tab entry
            return cp;
        }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Rounded corners on Windows 11; ignored elsewhere.
        var round = 2;
        try { DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int)); } catch { }
    }

    public void ApplyTheme()
    {
        _theme = Theme.Current();
        BackColor = _theme.Background;
        foreach (Control c in Controls)
        {
            c.BackColor = _theme.Background;
            c.ForeColor = _theme.Text;
        }
        _summary.ForeColor = _theme.SubtleText;
        _footer.ForeColor = _theme.SubtleText;
        _footer.LinkColor = _footer.ActiveLinkColor = _footer.VisitedLinkColor = _theme.Accent;
        _filter.BackColor = _theme.Surface;
        foreach (var b in new[] { _refresh, _history, _settings }) b.Theme = _theme;
        foreach (var t in new[] { _runningTab, _stoppedTab }) t.Theme = _theme;
        _list.ApplyTheme(_theme);
        Render();
    }

    private float S => DeviceDpi / 96f;

    private void LayoutControls()
    {
        var s = S;
        var width = (int)(380 * s);
        var pad = (int)(12 * s);
        var inner = width - 2;
        var y = (int)(10 * s);

        var buttonSize = (int)(30 * s);
        _settings.SetBounds(inner - pad - buttonSize + 4, y, buttonSize, buttonSize);
        _history.SetBounds(_settings.Left - buttonSize, y, buttonSize, buttonSize);
        _refresh.SetBounds(_history.Left - buttonSize, y, buttonSize, buttonSize);
        _title.Location = new Point(pad, y);
        _summary.SetBounds(pad, _title.Bottom, _refresh.Left - pad, (int)(18 * s));
        y = _summary.Bottom + (int)(8 * s);

        var tabWidth = (inner - pad * 2) / 2;
        var tabHeight = (int)(28 * s);
        _runningTab.SetBounds(pad, y, tabWidth, tabHeight);
        _stoppedTab.SetBounds(pad + tabWidth, y, tabWidth, tabHeight);
        y += tabHeight + (int)(8 * s);

        _filter.SetBounds(pad, y, inner - pad * 2, _filter.PreferredHeight);
        y = _filter.Bottom + (int)(8 * s);

        foreach (var (banner, shown) in new[] { (_diskBanner, _diskBannerShown), (_banner, _bannerShown) })
        {
            if (!shown) continue;
            var size = TextRenderer.MeasureText(banner.Text, banner.Font, new Size(inner - pad * 2 - 16, 0), TextFormatFlags.WordBreak);
            banner.SetBounds(pad, y, inner - pad * 2, size.Height + banner.Padding.Vertical);
            y = banner.Bottom + (int)(6 * s);
        }

        var footerHeight = (int)(26 * s);
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        var maxList = Math.Max((int)(140 * s), Math.Min((int)(520 * s), screen.Height - y - footerHeight - (int)(60 * s)));
        var listHeight = Math.Clamp(_list.ContentHeight, (int)(110 * s), maxList);
        _list.SetBounds(1, y, inner, listHeight);
        y = _list.Bottom + (int)(2 * s);
        _footer.SetBounds(pad, y, inner - pad * 2, footerHeight);
        y = _footer.Bottom + (int)(4 * s);

        var oldBottom = Bottom;
        Size = new Size(width, y + 1);
        if (Visible) Top = oldBottom - Height; // grow upwards from the taskbar
        Invalidate(true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // A one-pixel frame, since the window has no border of its own.
        using var pen = new Pen(_theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    public void Render()
    {
        if (IsDisposed) return;
        var sessions = _app.Sessions;
        var several = _app.SeveralNases;
        _summary.Text = _app.Summary();

        // With several NASes, one whose list is out of date shows why in place of its containers.
        IReadOnlyList<Container> Shown(NasSession s, bool stopped) =>
            several && !s.Store.DataIsFresh ? [] : stopped ? s.Store.StoppedContainers : s.Store.ActiveContainers;
        _runningTab.Text = $"Running  {sessions.Sum(s => Shown(s, false).Count)}";
        _stoppedTab.Text = $"Stopped  {sessions.Sum(s => Shown(s, true).Count)}";
        _runningTab.Selected = !_showStopped;
        _stoppedTab.Selected = _showStopped;

        var filter = _filter.Text.Trim();
        var sections = new List<NasSection>();
        foreach (var nas in sessions)
        {
            IEnumerable<Container> shown = Shown(nas, _showStopped);
            if (filter.Length > 0)
                shown = shown.Where(c => c.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                         || c.Image.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                         || (c.ComposeProject?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ?? false));
            var groups = nas.Store.GroupsOf(shown.ToList());
            var showGroupHeaders = groups.Count > 1 || groups.Any(g => g.Name != "Other");
            if (!several)
            {
                sections.Add(new NasSection(nas, groups, showGroupHeaders));
                continue;
            }
            var (line, isError) = SectionLine(nas.Store);
            if (line is null && groups.Count == 0)
            {
                if (filter.Length > 0) continue; // nothing of this NAS matches
                line = _showStopped ? "No stopped containers." : "No running containers.";
            }
            sections.Add(new NasSection(nas, groups, showGroupHeaders, nas.Name, line, isError));
        }
        _list.SetSections(sections);
        var store = sessions[0].Store;
        _list.EmptyText =
            filter.Length > 0 ? $"Nothing matches \"{filter}\"."
            : store.LastError is { Kind: BallastErrorKind.NotConfigured } ? "Ballast isn't connected to a NAS yet."
            : store.LastRefresh is null ? "Connecting…"
            : _showStopped ? "No stopped containers." : "No running containers.";

        RenderBanner();
        RenderFooter();
        LayoutControls();
        _list.Invalidate();
    }

    /// <summary>The line under a NAS's name when something keeps its list from being current.</summary>
    private static (string? Text, bool IsError) SectionLine(ContainerStore store) => store.LastError switch
    {
        { Kind: BallastErrorKind.NotConfigured } => ("Not set up yet. Set it up under Settings > Connection.", true),
        { } error => ($"{error.Title}. {error.Hint}", true),
        null when store.LastRefresh is null => ("Connecting…", false),
        _ => (null, false),
    };

    private void RenderBanner()
    {
        var full = _app.FullDiskLines;
        _diskBannerShown = full.Count > 0;
        _diskBanner.Visible = _diskBannerShown;
        _diskBanner.Text = string.Join("\n", full);
        _diskBanner.BackColor = Blend(Theme.Degraded, _theme.Background, _theme.Dark ? 0.30 : 0.18);
        _diskBanner.ForeColor = _theme.Text;

        var sessions = _app.Sessions;
        var several = _app.SeveralNases;
        var store = sessions[0].Store;
        string? text = null;
        Color color = Theme.Degraded;
        _bannerAction = null;
        var acting = sessions.FirstOrDefault(s => s.Store.ActionError is not null);
        _bannerStore = acting?.Store;
        if (acting?.Store.ActionError is { } actionError)
        {
            text = (several ? $"{acting.Name}: " : "") + actionError + "  (click to dismiss)";
            color = Theme.Down;
            _bannerAction = "dismiss";
        }
        else if (!several && store.LastError is { } error) // with several NASes, each one's error is in its section
        {
            if (error.Kind == BallastErrorKind.NotConfigured)
            {
                text = "Set up your NAS connection. Click to set it up.";
                color = Theme.Update;
            }
            else
            {
                text = $"{error.Title}. {error.Hint}" + (store.DataIsFresh ? "" : "\nThe list below may be out of date.");
                color = store.DataIsFresh ? Theme.Degraded : Theme.Down;
            }
            _bannerAction = error.Kind == BallastErrorKind.NotConfigured ? "setup" : "settings";
        }
        else
        {
            var warnings = sessions.Where(s => !several || s.Store.DataIsFresh)
                .SelectMany(s => s.Store.Warnings.Select(w => several ? $"{s.Name}: {w}" : w)).Take(2).ToList();
            if (warnings.Count > 0) text = string.Join("\n", warnings);
        }

        _bannerShown = text is not null;
        _banner.Visible = _bannerShown;
        if (text is null) return;
        _banner.Text = text;
        _banner.BackColor = Blend(color, _theme.Background, _theme.Dark ? 0.30 : 0.18);
        _banner.ForeColor = _theme.Text;
        _banner.Cursor = _bannerAction is null ? Cursors.Default : Cursors.Hand;
    }

    private void OnBannerClick()
    {
        if (_bannerAction == "dismiss") _bannerStore?.DismissActionError();
        else if (_bannerAction == "settings") _app.ShowSettings();
        else if (_bannerAction == "setup") _app.ShowSetup();
    }

    private void RenderFooter()
    {
        var stores = _app.Sessions.Select(s => s.Store).ToList();
        var parts = new List<string>();
        if (stores.Any(s => s.IsRefreshing)) parts.Add("Refreshing…");
        else if (stores.Select(s => s.LastRefresh).Max() is { } at) parts.Add("Updated " + RelativeTime.Format(at, DateTimeOffset.Now));
        if (stores.Count == 1 && stores[0].HostSelection is { } host)
            parts.Add(host.IsRemote ? $"via {host.Host} (remote)" : $"via {host.Host}");
        if (stores.Any(s => s.IsCheckingForUpdates)) parts.Add("checking for image updates");
        // First, so a long footer cuts off the other parts rather than the link.
        if (_app.NewerRelease is { } release) parts.Insert(0, $"Ballast {release.Version.ToString(3)} is out · Download");
        _footer.Text = string.Join("  ·  ", parts);
        _footer.Links.Clear();
        if (_app.NewerRelease is not null) _footer.Links.Add(_footer.Text.IndexOf("Download", StringComparison.Ordinal), "Download".Length);
    }

    private static Color Blend(Color a, Color b, double amount) => Color.FromArgb(
        (int)(a.R * amount + b.R * (1 - amount)), (int)(a.G * amount + b.G * (1 - amount)), (int)(a.B * amount + b.B * (1 - amount)));

    public void ShowNearTray()
    {
        ApplyTheme();
        LayoutControls();
        var cursor = Cursor.Position;
        var screen = Screen.FromPoint(cursor);
        var work = screen.WorkingArea;
        var bounds = screen.Bounds;
        var margin = (int)(10 * S);
        int x, y;
        if (work.Bottom < bounds.Bottom) { x = work.Right - Width - margin; y = work.Bottom - Height - margin; }       // taskbar at bottom
        else if (work.Top > bounds.Top) { x = work.Right - Width - margin; y = work.Top + margin; }                   // top
        else if (work.Left > bounds.Left) { x = work.Left + margin; y = work.Bottom - Height - margin; }              // left
        else { x = work.Right - Width - margin; y = work.Bottom - Height - margin; }                                  // right, or hidden
        Location = new Point(x, y);
        Show();
        Activate();
        _filter.Text = "";
        _list.Focus();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // Like a menu: clicking anywhere else closes it.
        Hide();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                if (_filter.Focused && _filter.Text.Length > 0) _filter.Text = "";
                else Hide();
                return true;
            case Keys.Control | Keys.F: _filter.Focus(); _filter.SelectAll(); return true;
            case Keys.Control | Keys.R or Keys.F5: _ = _app.RefreshAllNowAsync(); return true;
            case Keys.Control | Keys.Oemcomma: _app.ShowSettings(); return true;
            case Keys.Control | Keys.Y: _app.ShowHistory(); return true;
            case Keys.Control | Keys.L when _list.SelectedOrFirst is { } logsFor: _app.ShowLogs(logsFor.Nas, logsFor.Container); return true;
            case Keys.Control | Keys.Tab or Keys.Control | Keys.Shift | Keys.Tab:
                _showStopped = !_showStopped; Render(); return true;
            case Keys.Control | Keys.D1: _showStopped = false; Render(); return true;
            case Keys.Control | Keys.D2: _showStopped = true; Render(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }
}

internal sealed class FlatGlyphButton : Control
{
    private readonly string _glyph;
    private readonly ToolTip _tip = new();
    private bool _hover;
    public Theme? Theme { get; set; }

    public FlatGlyphButton(string glyph, string tip)
    {
        _glyph = glyph;
        _tip.SetToolTip(this, tip);
        AccessibleName = tip;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var t = Theme ?? Ballast.Windows.Theme.Current();
        e.Graphics.Clear(t.Background);
        if (_hover)
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var b = new SolidBrush(t.Hover);
            using var p = Ballast.Windows.Theme.RoundedRect(new RectangleF(1, 1, Width - 2, Height - 2), 5);
            e.Graphics.FillPath(b, p);
        }
        using var f = new Font(ContainerList.IconFontName, 10.5f);
        TextRenderer.DrawText(e.Graphics, _glyph, f, ClientRectangle, t.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

internal sealed class TabButton : Control
{
    private bool _selected;
    public Theme? Theme { get; set; }
    public bool Selected { get => _selected; set { _selected = value; Invalidate(); } }

    public TabButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand;
    }

    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var t = Theme ?? Ballast.Windows.Theme.Current();
        e.Graphics.Clear(t.Background);
        using var font = new Font(Font.FontFamily, 9f, _selected ? FontStyle.Bold : FontStyle.Regular);
        TextRenderer.DrawText(e.Graphics, Text, font, ClientRectangle, _selected ? t.Text : t.SubtleText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        using var line = new SolidBrush(_selected ? t.Accent : t.Border);
        var h = _selected ? Math.Max(2, DeviceDpi / 48) : 1;
        e.Graphics.FillRectangle(line, 0, Height - h, Width, h);
    }
}
