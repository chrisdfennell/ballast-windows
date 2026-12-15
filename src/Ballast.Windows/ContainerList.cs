// Ballast for Windows — GPL-3.0.

using System.Diagnostics;
using System.Globalization;
using System.Drawing.Drawing2D;

namespace Ballast.Windows;

/// <summary>
/// One NAS's part of the list. With several NASes it starts with the NAS's <paramref name="Title"/>, and a
/// <paramref name="Line"/> under it says what keeps its containers from showing (an error, "Connecting…").
/// </summary>
internal sealed record NasSection(NasSession Nas, IReadOnlyList<ContainerGroup> Groups, bool ShowGroupHeaders, string? Title = null, string? Line = null, bool LineIsError = false);

/// <summary>The rows in the popup: per NAS (when there are several) its name, then a header per compose stack, then one row per container.</summary>
internal sealed class ContainerList : Control
{
    private enum RowKind { Nas, Line, Group, Container }

    /// <summary>Every row knows its NAS; a group header carries its group's containers, for the project menu.</summary>
    private sealed record Row(RowKind Kind, NasSession Nas, string? Text = null, Container? Container = null, IReadOnlyList<Container>? Group = null, bool IsError = false);

    private readonly TrayApp _app;
    private Theme _theme;
    private List<Row> _rows = [];
    private int _scroll;
    private int _hover = -1;
    private int _selected = -1;
    private HitButton _hoverButton = HitButton.None;
    private readonly ToolTip _tip = new();
    private string? _tipText;

    private enum HitButton { None, Open, Primary }

    public event EventHandler? ContentHeightChanged;

    public ContainerList(TrayApp app, Theme theme)
    {
        _app = app;
        _theme = theme;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
    }

    private float Dpi => DeviceDpi / 96f;
    private int HeaderHeight => (int)(26 * Dpi);
    private int RowHeight => (int)(46 * Dpi);
    private int HeightOf(Row r) => r.Kind switch
    {
        RowKind.Container => RowHeight,
        RowKind.Group => HeaderHeight,
        RowKind.Nas => (int)(32 * Dpi),
        _ => (int)(40 * Dpi),
    };
    private int RowTop(int index) => _rows.Take(index).Sum(HeightOf) - _scroll;
    public int ContentHeight => _rows.Sum(HeightOf);
    public int VisibleRowCount => _rows.Count(r => r.Container is not null);

    public void ApplyTheme(Theme theme) { _theme = theme; Invalidate(); }

    public void SetSections(IReadOnlyList<NasSection> sections)
    {
        // By NAS and id: two NASes can't be told apart by a container id alone.
        var selected = _selected >= 0 && _selected < _rows.Count && _rows[_selected].Container is { } was ? (_rows[_selected].Nas, was.Id) : default;
        var rows = new List<Row>();
        foreach (var section in sections)
        {
            var nas = section.Nas;
            if (section.Title is not null) rows.Add(new Row(RowKind.Nas, nas, section.Title));
            if (section.Line is not null) rows.Add(new Row(RowKind.Line, nas, section.Line, IsError: section.LineIsError));
            foreach (var g in section.Groups)
            {
                if (section.ShowGroupHeaders) rows.Add(new Row(RowKind.Group, nas, g.Name, Group: g.Containers));
                rows.AddRange(g.Containers.Select(c => new Row(RowKind.Container, nas, Container: c)));
            }
        }
        var before = ContentHeight;
        _rows = rows;
        _selected = selected.Nas is null ? -1 : _rows.FindIndex(r => r.Nas == selected.Nas && r.Container?.Id == selected.Id);
        ClampScroll();
        if (ContentHeight != before) ContentHeightChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    private void ClampScroll() => _scroll = Math.Max(0, Math.Min(_scroll, ContentHeight - Height));

    protected override void OnResize(EventArgs e) { ClampScroll(); base.OnResize(e); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _scroll -= e.Delta / 120 * RowHeight;
        ClampScroll();
        UpdateHover(PointToClient(Cursor.Position));
        Invalidate();
    }

    // ---- Painting ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_theme.Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        using var nameFont = new Font(Font.FontFamily, 10f, FontStyle.Regular);
        using var subFont = new Font(Font.FontFamily, 8.5f);
        using var headerFont = new Font(Font.FontFamily, 8.5f, FontStyle.Bold);
        using var nasFont = new Font(Font.FontFamily, 10f, FontStyle.Bold);
        var pad = (int)(12 * Dpi);

        var y = -_scroll;
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            var h = HeightOf(row);
            if (y + h >= 0 && y <= Height)
            {
                switch (row.Kind)
                {
                    case RowKind.Group:
                        TextRenderer.DrawText(g, row.Text!.ToUpperInvariant(), headerFont, new Rectangle(pad, y, Width - pad * 2, h),
                            _theme.SubtleText, TextFormatFlags.Bottom | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
                        break;
                    case RowKind.Nas:
                        if (i > 0)
                        {
                            using var line = new Pen(_theme.Border);
                            g.DrawLine(line, pad, y + 2 * Dpi, Width - pad, y + 2 * Dpi);
                        }
                        TextRenderer.DrawText(g, row.Text, nasFont, new Rectangle(pad, y, Width - pad * 2, h - (int)(2 * Dpi)),
                            _theme.Text, TextFormatFlags.Bottom | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                        break;
                    case RowKind.Line:
                        TextRenderer.DrawText(g, row.Text, subFont, new Rectangle(pad, y, Width - pad * 2, h),
                            row.IsError ? Theme.Down : _theme.SubtleText,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                        break;
                    default:
                        PaintRow(g, row.Nas, row.Container!, new Rectangle(0, y, Width, h), i, nameFont, subFont, pad);
                        break;
                }
            }
            y += h;
        }

        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, subFont, ClientRectangle, _theme.SubtleText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }

        if (ContentHeight > Height)
        {
            var track = Height;
            var thumb = Math.Max(20 * Dpi, track * (float)Height / ContentHeight);
            var top = (track - thumb) * _scroll / Math.Max(1, ContentHeight - Height);
            using var b = new SolidBrush(Color.FromArgb(90, _theme.SubtleText));
            using var path = Theme.RoundedRect(new RectangleF(Width - 5 * Dpi, top + 2, 3 * Dpi, thumb - 4), 1.5f * Dpi);
            g.FillPath(b, path);
        }
    }

    public string EmptyText { get; set; } = "";

    // For the smoke test: what the list shows of each NAS.
    internal IReadOnlyList<string> NasTitles => _rows.Where(r => r.Kind == RowKind.Nas).Select(r => r.Text!).ToList();
    internal int ContainerRowsOf(NasSession nas) => _rows.Count(r => r.Nas == nas && r.Kind == RowKind.Container);
    internal void ScrollToEnd() { _scroll = ContentHeight; ClampScroll(); Invalidate(); }
    internal string? LineOf(NasSession nas) => _rows.FirstOrDefault(r => r.Nas == nas && r.Kind == RowKind.Line)?.Text;

    private void PaintRow(Graphics g, NasSession nas, Container c, Rectangle r, int index, Font nameFont, Font subFont, int pad)
    {
        var store = nas.Store;
        var hovered = index == _hover || index == _selected;
        if (hovered)
        {
            using var b = new SolidBrush(_theme.Hover);
            using var path = Theme.RoundedRect(new RectangleF(r.X + 4 * Dpi, r.Y + 1, r.Width - 8 * Dpi, r.Height - 2), 5 * Dpi);
            g.FillPath(b, path);
        }

        var a = store.AssessmentFor(c);
        var busy = store.IsBusy(c);
        var up = c.State.IsUp();
        var dotColor = up ? Theme.For(a.Status) : Color.FromArgb(120, Theme.Unknown);
        var d = 9 * Dpi;
        using (var dot = new SolidBrush(dotColor))
            g.FillEllipse(dot, pad, r.Y + (r.Height - d) / 2, d, d);
        if (!up)
        {
            using var hole = new SolidBrush(hovered ? _theme.Hover : _theme.Background);
            g.FillEllipse(hole, pad + 2 * Dpi, r.Y + (r.Height - d) / 2 + 2 * Dpi, d - 4 * Dpi, d - 4 * Dpi);
        }

        var buttonsWidth = hovered ? ButtonRects(r, store, c).Sum(b => b.Rect.Width + (int)(4 * Dpi)) : 0;
        var textLeft = pad + (int)(20 * Dpi);
        var textWidth = r.Width - textLeft - pad - buttonsWidth;

        var update = store.UpdateStatusFor(c);
        var name = DisplayName(c);
        var nameRect = new Rectangle(textLeft, r.Y + (int)(5 * Dpi), textWidth, (int)(20 * Dpi));
        TextRenderer.DrawText(g, name, nameFont, nameRect, up ? _theme.Text : _theme.SubtleText,
            TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

        if (update is { IsUpdate: true } && !hovered)
        {
            var nameWidth = TextRenderer.MeasureText(g, name, nameFont, nameRect.Size, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
            var x = Math.Min(textLeft + nameWidth + 4 * Dpi, r.Right - pad - 6 * Dpi);
            using var ub = new SolidBrush(Theme.Update);
            g.FillEllipse(ub, x, nameRect.Y + 6 * Dpi, 6 * Dpi, 6 * Dpi);
        }

        var sub = busy ? "Working…" : Subtitle(store, c, a, update);
        var subRect = new Rectangle(textLeft, r.Y + (int)(24 * Dpi), textWidth, (int)(17 * Dpi));
        if (up && nas.Stats.TryGetValue(c.Id, out var stats))
        {
            // "3% · 412 MB", right-aligned; the subtitle gives way.
            var usage = $"{stats.CpuPercent.ToString("0", CultureInfo.InvariantCulture)}% · {ByteSize.Format(stats.MemoryBytes)}";
            var flags = TextFormatFlags.Right | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, usage, subFont, subRect, _theme.SubtleText, flags);
            subRect.Width -= TextRenderer.MeasureText(g, usage, subFont, subRect.Size, flags).Width + (int)(8 * Dpi);
        }
        TextRenderer.DrawText(g, sub, subFont, subRect,
            _theme.SubtleText, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

        if (!hovered) return;
        using var glyphs = new Font(IconFontName, 10f);
        foreach (var (kind, rect, glyph, _) in ButtonRects(r, store, c))
        {
            if (kind == _hoverButton && index == _hover)
            {
                using var hb = new SolidBrush(Color.FromArgb(_theme.Dark ? 40 : 25, _theme.Text));
                using var path = Theme.RoundedRect(rect, 4 * Dpi);
                g.FillPath(hb, path);
            }
            TextRenderer.DrawText(g, glyph, glyphs, rect, busy ? _theme.SubtleText : _theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private string DisplayName(Container c)
    {
        var name = c.DisplayName;
        // "immich-server" under an "immich" header reads better as "server".
        if (_app.Settings.HideProjectNames && c.ComposeProject is { } p && name != p
            && name.StartsWith(p, StringComparison.OrdinalIgnoreCase) && name.Length > p.Length + 1 && name[p.Length] is '-' or '_')
            name = name[(p.Length + 1)..];
        return name;
    }

    private static string Subtitle(ContainerStore store, Container c, StatusAssessment a, ImageUpdateStatus? update)
    {
        if (!c.State.IsUp())
        {
            var reason = a.Reason;
            if (c.FinishedAt is { } at) reason += " · " + RelativeTime.Format(at, DateTimeOffset.Now);
            return reason;
        }
        if (a.Status != ServiceStatus.Healthy) return a.Reason;
        if (update is { IsUpdate: true }) return update.Summary;
        var endpoint = store.PrimaryEndpoint(c);
        return endpoint is not null ? UrlText(endpoint.Url) : a.Reason;
    }

    public static string UrlText(Uri url)
    {
        var text = url.ToString();
        return url.AbsolutePath == "/" && string.IsNullOrEmpty(url.Query) ? text.TrimEnd('/') : text;
    }

    internal static readonly string IconFontName =
        new System.Drawing.Text.InstalledFontCollection().Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    private List<(HitButton Kind, Rectangle Rect, string Glyph, string Tip)> ButtonRects(Rectangle r, ContainerStore store, Container c)
    {
        var size = (int)(28 * Dpi);
        var gap = (int)(4 * Dpi);
        var x = r.Right - (int)(10 * Dpi) - size;
        var y = r.Y + (r.Height - size) / 2;
        var list = new List<(HitButton, Rectangle, string, string)>();
        if (c.State.IsUp())
            list.Add((HitButton.Primary, new Rectangle(x, y, size, size), "", "Restart"));
        else
            list.Add((HitButton.Primary, new Rectangle(x, y, size, size), "", "Start"));
        x -= size + gap;
        if (store.PrimaryEndpoint(c) is not null && c.State.IsUp())
            list.Add((HitButton.Open, new Rectangle(x, y, size, size), "", "Open in browser"));
        return list;
    }

    // ---- Input ----

    private int IndexAt(Point p)
    {
        var i = RowAt(p);
        return i >= 0 && _rows[i].Container is not null ? i : -1;
    }

    /// <summary>Any row, headers included.</summary>
    private int RowAt(Point p)
    {
        var y = -_scroll;
        for (var i = 0; i < _rows.Count; i++)
        {
            var h = HeightOf(_rows[i]);
            if (p.Y >= y && p.Y < y + h) return i;
            y += h;
        }
        return -1;
    }

    private void UpdateHover(Point p)
    {
        var index = ClientRectangle.Contains(p) ? IndexAt(p) : -1;
        var button = HitButton.None;
        string? tip = null;
        if (index >= 0)
        {
            var r = new Rectangle(0, RowTop(index), Width, RowHeight);
            foreach (var b in ButtonRects(r, _rows[index].Nas.Store, _rows[index].Container!))
                if (b.Rect.Contains(p)) { button = b.Kind; tip = b.Tip; }
        }
        if (index != _hover || button != _hoverButton)
        {
            _hover = index;
            _hoverButton = button;
            Cursor = button != HitButton.None ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        if (tip != _tipText)
        {
            _tipText = tip;
            if (tip is null) _tip.Hide(this);
            else _tip.Show(tip, this, p.X, p.Y + (int)(18 * Dpi), 1500);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e) { UpdateHover(e.Location); base.OnMouseMove(e); }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = -1;
        _hoverButton = HitButton.None;
        _tipText = null;
        _tip.Hide(this);
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override async void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        Focus();
        if (e.Button == MouseButtons.Right && RowAt(e.Location) is var at and >= 0 && _rows[at].Group is { } group)
        {
            ProjectMenu(_rows[at].Nas, group)?.Show(this, e.Location);
            return;
        }
        var index = IndexAt(e.Location);
        if (index < 0) return;
        _selected = index;
        var (nas, c) = (_rows[index].Nas, _rows[index].Container!);
        if (e.Button == MouseButtons.Right)
        {
            Invalidate();
            BuildMenu(nas, c).Show(this, e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        switch (_hoverButton)
        {
            case HitButton.Open: OpenPrimary(nas.Store, c); break;
            case HitButton.Primary:
                await nas.Store.PerformAsync(c.State.IsUp() ? ContainerAction.Restart : ContainerAction.Start, c);
                break;
            default:
                if (nas.Store.PrimaryEndpoint(c) is not null && c.State.IsUp()) OpenPrimary(nas.Store, c);
                else BuildMenu(nas, c).Show(this, e.Location);
                break;
        }
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Up or Keys.Down or Keys.Enter or Keys.Apps or Keys.Home or Keys.End || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var containerRows = Enumerable.Range(0, _rows.Count).Where(i => _rows[i].Container is not null).ToList();
        if (containerRows.Count == 0) return;
        var pos = containerRows.IndexOf(_selected);
        switch (e.KeyCode)
        {
            case Keys.Down: Select(containerRows[Math.Min(containerRows.Count - 1, pos + 1)]); e.Handled = true; break;
            case Keys.Up: Select(containerRows[Math.Max(0, pos < 0 ? 0 : pos - 1)]); e.Handled = true; break;
            case Keys.Home: Select(containerRows[0]); e.Handled = true; break;
            case Keys.End: Select(containerRows[^1]); e.Handled = true; break;
            case Keys.Enter when _selected >= 0:
                var row = _rows[_selected];
                if (row.Nas.Store.PrimaryEndpoint(row.Container!) is not null) OpenPrimary(row.Nas.Store, row.Container!);
                e.Handled = true;
                break;
            case Keys.Apps when _selected >= 0:
                BuildMenu(_rows[_selected].Nas, _rows[_selected].Container!).Show(this, new Point((int)(40 * Dpi), RowTop(_selected) + RowHeight));
                e.Handled = true;
                break;
        }
        base.OnKeyDown(e);
    }

    /// <summary>The selected container, else the first one shown: Ctrl+L from the filter box opens the top match.</summary>
    public (NasSession Nas, Container Container)? SelectedOrFirst =>
        (_selected >= 0 && _rows[_selected].Container is not null ? _rows[_selected] : _rows.FirstOrDefault(r => r.Container is not null)) is { } row
            ? (row.Nas, row.Container!) : null;

    public void SelectFirst()
    {
        var first = _rows.FindIndex(r => r.Container is not null);
        if (first >= 0) Select(first);
    }

    private void Select(int index)
    {
        _selected = index;
        var top = RowTop(index);
        if (top < 0) _scroll += top;
        else if (top + RowHeight > Height) _scroll += top + RowHeight - Height;
        ClampScroll();
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e) { _selected = -1; Invalidate(); base.OnLostFocus(e); }

    // ---- Actions ----

    private static void OpenPrimary(ContainerStore store, Container c)
    {
        if (store.PrimaryEndpoint(c) is { } e) Open(e.Url);
    }

    public static void Open(Uri url)
    {
        if (url.Scheme is not ("http" or "https")) return;
        try { Process.Start(new ProcessStartInfo(url.ToString()) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("Open URL", ex); }
    }

    private static void Copy(string text)
    {
        try { Clipboard.SetText(text); } catch (Exception ex) { Log.Write("Copy", ex); }
    }

    private ContextMenuStrip BuildMenu(NasSession nas, Container c)
    {
        var store = nas.Store;
        var menu = new ContextMenuStrip();
        var endpoints = store.AllEndpoints(c);
        var up = c.State.IsUp();

        if (endpoints.Count > 0 && up)
        {
            var primary = endpoints[0];
            menu.Items.Add($"Open {UrlText(primary.Url)}", null, (_, _) => Open(primary.Url)).Font = new Font(menu.Font, FontStyle.Bold);
            menu.Items.Add("Copy URL", null, (_, _) => Copy(UrlText(primary.Url)));
            foreach (var other in endpoints.Skip(1).Take(6))
                menu.Items.Add($"Open port {other.HostPort?.ToString() ?? other.Url.Port.ToString()}", null, (_, _) => Open(other.Url));
            menu.Items.Add(new ToolStripSeparator());
        }

        // Stopped containers too: their last lines usually say why they stopped.
        menu.Items.Add(new ToolStripMenuItem("Logs", null, (_, _) => _app.ShowLogs(nas, c)) { ShortcutKeyDisplayString = "Ctrl+L" });
        if (up) menu.Items.Add("Open a shell", null, async (_, _) => await _app.OpenShellAsync(nas, c));
        menu.Items.Add(new ToolStripSeparator());

        if (up)
        {
            menu.Items.Add("Restart", null, async (_, _) => await store.PerformAsync(ContainerAction.Restart, c));
            menu.Items.Add("Stop", null, async (_, _) =>
            {
                var answer = MessageBox.Show($"Stop {c.DisplayName}?", "Ballast", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.OK) await store.PerformAsync(ContainerAction.Stop, c);
            });
        }
        else
        {
            menu.Items.Add("Start", null, async (_, _) => await store.PerformAsync(ContainerAction.Start, c));
        }
        foreach (ToolStripItem item in menu.Items) if (store.IsBusy(c) && item.Text is "Restart" or "Stop" or "Start") item.Enabled = false;

        var update = store.UpdateStatusFor(c);
        var reference = ImageReference.Parse(c.Image);
        if (update is { IsUpdate: true } || reference?.WebUrl is not null || c.ComposeUpdateCommand is not null)
        {
            menu.Items.Add(new ToolStripSeparator());
            if (update is { IsUpdate: true })
            {
                var info = menu.Items.Add(update.Summary);
                info.Enabled = false;
            }
            if (reference?.WebUrl is { } web)
                menu.Items.Add($"Open on {reference.WebSiteName}", null, (_, _) => Open(web));
            if (update is { IsUpdate: true } && c.ComposeUpdateCommand is { } command)
                menu.Items.Add("Copy update command", null, (_, _) => Copy(command));
        }

        menu.Items.Add(new ToolStripSeparator());
        var copy = new ToolStripMenuItem("Copy");
        copy.DropDownItems.Add("Container name", null, (_, _) => Copy(c.Name));
        copy.DropDownItems.Add("Image", null, (_, _) => Copy(c.Image));
        copy.DropDownItems.Add("Container ID", null, (_, _) => Copy(c.Id));
        menu.Items.Add(copy);

        var muted = store.IsMuted(c.Name);
        if (_app.Settings.NotifyOnUnexpectedExit)
            menu.Items.Add(muted ? "Notify me when it stops" : "Don't notify me about this one", null, (_, _) =>
            {
                if (muted) store.Unmute(c.Name); else store.Mute(c);
            });
        menu.Items.Add("Hide from list", null, (_, _) => store.Hide(c));

        if (store.LastExit(c.Name) is { } last)
        {
            menu.Items.Add(new ToolStripSeparator());
            var item = menu.Items.Add($"Last stop: {last.Summary}, {RelativeTime.Format(last.At, DateTimeOffset.Now)}");
            item.Enabled = false;
            menu.Items.Add("Show history…", null, (_, _) => _app.ShowHistory());
        }

        menu.Closed += (_, _) => BeginInvoke(() => menu.Dispose());
        return menu;
    }

    /// <summary>
    /// A compose project's header menu: restart or stop the running ones, start the stopped ones.
    /// Null for the loose containers under "Other", which aren't a project.
    /// </summary>
    internal static ContextMenuStrip? ProjectMenu(NasSession nas, IReadOnlyList<Container> group)
    {
        if (group.Count == 0 || group[0].ComposeProject is not { } project) return null;
        var running = group.Where(c => c.State.IsUp()).ToList();
        var stopped = group.Where(c => !c.State.IsUp()).ToList();
        var busy = TrayApp.IsProjectBusy(nas, project) || group.Any(nas.Store.IsBusy);
        var menu = new ContextMenuStrip();
        void Add(string text, EventHandler click) => menu.Items.Add(text, null, click).Enabled = !busy;

        if (running.Count > 0)
        {
            Add("Restart all", async (_, _) => await TrayApp.PerformAllAsync(nas, project, ContainerAction.Restart, running));
            Add("Stop all…", async (_, _) =>
            {
                var what = running.Count == 1 ? "the container" : $"the {running.Count} containers";
                var answer = MessageBox.Show($"Stop {what} in {project}?", "Ballast", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.OK) await TrayApp.PerformAllAsync(nas, project, ContainerAction.Stop, running);
            });
        }
        if (stopped.Count > 0)
            Add("Start all", async (_, _) => await TrayApp.PerformAllAsync(nas, project, ContainerAction.Start, stopped));

        menu.Closed += (_, _) => menu.BeginInvoke(() => menu.Dispose());
        return menu;
    }
}
