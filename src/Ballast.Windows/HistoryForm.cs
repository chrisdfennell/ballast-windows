// Ballast for Windows — GPL-3.0.

namespace Ballast.Windows;

/// <summary>Exits, crash-restarts, starts and image updates seen over the last 30 days, on every NAS.</summary>
internal sealed class HistoryForm : Form
{
    private readonly TrayApp _app;
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };
    private readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };

    public HistoryForm(TrayApp app)
    {
        _app = app;
        Text = "Ballast History";
        Icon = TrayIconRenderer.AppIcon();
        SuspendLayout();
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(720, 460);
        MinimizeBox = false;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        bar.Controls.Add(new Label { Text = "Show", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        bar.Controls.Add(_filter);
        var clear = new Button { Text = "Clear history…", AutoSize = true };
        clear.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Clear all history? This can't be undone.", "Ballast", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
                foreach (var nas in _app.Sessions) nas.Store.ClearHistory();
        };
        bar.Controls.Add(clear);
        _filter.SelectedIndexChanged += (_, _) => Fill();

        Controls.Add(_list);
        Controls.Add(bar);
        Reload();
        ResumeLayout(false);
        PerformLayout();
    }

    /// <summary>For the smoke test.</summary>
    internal IReadOnlyList<string> ColumnNames => _list.Columns.Cast<ColumnHeader>().Select(c => c.Text).ToList();

    public void Reload()
    {
        // A NAS added or removed while the window is open: the NAS column comes or goes with it.
        if (_list.Columns.Count == 0 || (_list.Columns.Count == 5) != _app.SeveralNases)
        {
            _list.Columns.Clear();
            _list.Columns.Add("When", 150);
            if (_app.SeveralNases) _list.Columns.Add("NAS", 110);
            _list.Columns.Add("Container", 160);
            _list.Columns.Add("What happened", 280);
            _list.Columns.Add("Down for", 100);
        }
        var selected = _filter.SelectedItem as string;
        var names = _app.Sessions.SelectMany(s => s.Store.History).Select(e => e.ContainerName).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        _filter.BeginUpdate();
        _filter.Items.Clear();
        _filter.Items.Add("All containers");
        foreach (var n in names) _filter.Items.Add(n);
        _filter.SelectedItem = selected is not null && _filter.Items.Contains(selected) ? selected : "All containers";
        _filter.EndUpdate();
        Fill();
    }

    private void Fill()
    {
        var name = _filter.SelectedIndex > 0 ? _filter.SelectedItem as string : null;
        var several = _list.Columns.Count == 5; // as Reload laid them out
        // Each NAS's downtimes from its own history, newest first; several NASes' interleaved by time.
        var events = _app.Sessions.SelectMany(s =>
        {
            var downtimes = DowntimeEvent.Downtimes(s.Store.History);
            return s.Store.History.Reverse().Select(e => (Nas: s.Name, Event: e, Down: downtimes.TryGetValue(e.Id, out var d) ? DowntimeEvent.FormatDuration(d) : ""));
        }).Where(x => name is null || x.Event.ContainerName == name);
        if (several) events = events.OrderByDescending(x => x.Event.At);
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var (nas, e, down) in events)
        {
            var what = e.Summary + (e.UserInitiated ? " (by you)" : "");
            string[] cells = several ? [e.At.LocalDateTime.ToString("g"), nas, e.ContainerName, what, down] : [e.At.LocalDateTime.ToString("g"), e.ContainerName, what, down];
            var item = new ListViewItem(cells);
            if (e.IsNotifiable) item.ForeColor = Theme.Down;
            _list.Items.Add(item);
        }
        if (_list.Items.Count == 0)
            _list.Items.Add(new ListViewItem(several ? ["", "", "Nothing recorded yet.", "", ""] : ["", "Nothing recorded yet.", "", ""]) { ForeColor = SystemColors.GrayText });
        _list.EndUpdate();
    }
}
