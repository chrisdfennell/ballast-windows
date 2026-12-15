// Ballast for Windows — GPL-3.0. New in the Windows port.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Ballast.Windows;

/// <summary>
/// The last 500 lines of one container's log, newest at the bottom, as the agent reads them.
/// A filter, Follow (read again every 3 seconds while the window is on screen) and Copy.
/// </summary>
internal sealed class LogsForm : Form
{
    public const string AgentOutdatedText = "The agent on your NAS is older than this version of Ballast. Run Set up again from the tray menu to update it.";
    public const string GoneText = "That container is gone.";

    private readonly Theme _theme;
    private readonly Func<Task<IReadOnlyList<LogLine>>> _fetch;
    private readonly TextBox _text = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        WordWrap = false,
        ScrollBars = ScrollBars.Both,
        MaxLength = 0,
        BorderStyle = BorderStyle.None,
        Text = "Loading…",
    };
    private readonly TextBox _filter = new() { Width = 240, PlaceholderText = "Filter (Ctrl+F)", BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(3, 4, 12, 3) };
    private readonly CheckBox _follow = new() { Text = "Follow", AutoSize = true, Margin = new Padding(3, 6, 12, 3) };
    private readonly Button _copy;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 3000 };
    private IReadOnlyList<LogLine>? _lines;
    private string? _error;
    private bool _fetching;

    /// <summary>What the window shows, for the smoke test.</summary>
    internal string ShownText => _text.Text;

    public LogsForm(Theme theme, string containerName, Func<Task<IReadOnlyList<LogLine>>> fetch)
    {
        _theme = theme;
        _fetch = fetch;
        Text = $"Logs for {containerName}";
        Icon = TrayIconRenderer.AppIcon();
        SuspendLayout();
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(860, 520);
        MinimizeBox = true;
        KeyPreview = true;
        BackColor = theme.Background;
        ForeColor = theme.Text;

        _text.Font = MonospaceFont();
        _text.BackColor = theme.Surface;
        _text.ForeColor = theme.Text;
        _filter.BackColor = theme.Surface;
        _filter.ForeColor = theme.Text;
        if (theme.Dark) _text.HandleCreated += (_, _) => SetWindowTheme(_text.Handle, "DarkMode_Explorer", null);

        _copy = new Button
        {
            Text = "Copy",
            AutoSize = true,
            MinimumSize = new Size(80, 26),
            FlatStyle = FlatStyle.Flat,
            BackColor = theme.Surface,
            ForeColor = theme.Text,
            Margin = new Padding(3, 2, 3, 3),
            Enabled = false,
        };
        _copy.FlatAppearance.BorderColor = theme.Border;
        _copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(_text.Text); } catch (Exception e) { Log.Write("Copy the log", e); }
        };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6), WrapContents = false };
        bar.Controls.AddRange([_filter, _follow, _copy]);
        var edge = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = theme.Border };

        _filter.TextChanged += (_, _) => Render();
        _follow.CheckedChanged += (_, _) => { if (_follow.Checked) _ = FetchAsync(); };
        _timer.Tick += (_, _) =>
        {
            if (_follow.Checked && Visible && WindowState != FormWindowState.Minimized) _ = FetchAsync();
        };

        Controls.Add(_text);
        Controls.Add(edge);
        Controls.Add(bar);
        ActiveControl = _text;
        ResumeLayout(false);
        PerformLayout();
    }

    /// <summary>Cascadia Mono where Windows has it (Windows 11, Terminal), else Consolas.</summary>
    private static Font MonospaceFont()
    {
        var font = new Font("Cascadia Mono", 9.5f);
        if (font.Name == "Cascadia Mono") return font;
        font.Dispose();
        return new Font("Consolas", 10f);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr hwnd, string? app, string? ids);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref ScrollInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollInfo { public int Size, Mask, Min, Max, Page, Pos, TrackPos; }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!_theme.Dark) return;
        // A dark title bar to go with the dark window; ignored before Windows 10 2004.
        var dark = 1;
        try { DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); } catch { }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _timer.Start();
        _ = FetchAsync();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F))
        {
            _filter.Focus();
            _filter.SelectAll();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private async Task FetchAsync()
    {
        if (_fetching) return;
        _fetching = true;
        try
        {
            _lines = await _fetch();
            _error = null;
        }
        catch (Exception e)
        {
            _error = ErrorText(e);
        }
        finally
        {
            _fetching = false;
        }
        if (!IsDisposed) Render();
    }

    /// <summary>One line in place of the log. An older agent and a removed container get plain words.</summary>
    internal static string ErrorText(Exception e) => e switch
    {
        BallastException { Kind: BallastErrorKind.AgentOutdated } => AgentOutdatedText,
        BallastException { Kind: BallastErrorKind.AgentFailed } b when b.Detail.StartsWith("no-such-container", StringComparison.Ordinal) => GoneText,
        BallastException b => $"{b.Title}. {b.Hint}",
        _ => $"Couldn't read the log. {e.Message}",
    };

    private void Render()
    {
        var shown = new StringBuilder();
        var lines = 0;
        if (_error is not null) shown.Append(_error);
        else if (_lines is null) shown.Append("Loading…");
        else
        {
            var filter = _filter.Text;
            foreach (var line in _lines.Where(l => l.Text.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                if (lines++ > 0) shown.Append("\r\n");
                shown.Append(line.Time?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? "        ").Append("  ").Append(line.Text);
            }
            if (lines == 0) shown.Append(_lines.Count == 0 ? "Nothing in the log yet." : "No lines match the filter.");
        }
        _copy.Enabled = lines > 0;

        var text = shown.ToString();
        if (text == _text.Text) return;
        // Stay at the bottom if that's where the reader was, so new lines come into view; otherwise stay put.
        var atBottom = AtBottom();
        var firstVisible = SendMessage(_text.Handle, 0x00CE /* EM_GETFIRSTVISIBLELINE */, 0, 0);
        _text.Text = text;
        if (atBottom)
        {
            _text.SelectionStart = _text.TextLength;
            _text.ScrollToCaret();
        }
        else
        {
            SendMessage(_text.Handle, 0x00B6 /* EM_LINESCROLL */, 0, firstVisible);
        }
    }

    private bool AtBottom()
    {
        var info = new ScrollInfo { Size = Marshal.SizeOf<ScrollInfo>(), Mask = 0x17 /* SIF_ALL */ };
        return !GetScrollInfo(_text.Handle, 1 /* SB_VERT */, ref info) || info.Pos + info.Page >= info.Max;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
