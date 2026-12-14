// Ballast for Windows — GPL-3.0.

namespace Ballast.Windows;

/// <summary>Exits, crash-restarts, starts and image updates seen over the last 30 days.</summary>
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

        _list.Columns.Add("When", 150);
        _list.Columns.Add("Container", 160);
        _list.Columns.Add("What happened", 280);
        _list.Columns.Add("Down for", 100);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        bar.Controls.Add(new Label { Text = "Show", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        bar.Controls.Add(_filter);
        var clear = new Button { Text = "Clear history…", AutoSize = true };
        clear.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Clear all history? This can't be undone.", "Ballast", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
                _app.Store.ClearHistory();
        };
        bar.Controls.Add(clear);
        _filter.SelectedIndexChanged += (_, _) => Fill();

        Controls.Add(_list);
        Controls.Add(bar);
        Reload();
        ResumeLayout(false);
        PerformLayout();
    }

    public void Reload()
    {
        var selected = _filter.SelectedItem as string;
        var names = _app.Store.History.Select(e => e.ContainerName).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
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
        var history = _app.Store.History;
        var downtimes = DowntimeEvent.Downtimes(history);
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var e in history.Reverse().Where(e => name is null || e.ContainerName == name))
        {
            var what = e.Summary + (e.OccurrenceCount > 1 ? $" ({e.OccurrenceCount} times)" : "") + (e.UserInitiated ? " (by you)" : "");
            var down = downtimes.TryGetValue(e.Id, out var d) ? DowntimeEvent.FormatDuration(d) : "";
            var item = new ListViewItem([e.At.LocalDateTime.ToString("g"), e.ContainerName, what, down]);
            if (e.IsNotifiable) item.ForeColor = Theme.Down;
            _list.Items.Add(item);
        }
        if (_list.Items.Count == 0) _list.Items.Add(new ListViewItem(["", "Nothing recorded yet.", "", ""]) { ForeColor = SystemColors.GrayText });
        _list.EndUpdate();
    }
}
