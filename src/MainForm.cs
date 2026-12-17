using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace NetTally
{
    internal sealed class MainForm : Form
    {
        private enum ViewKind { Live, Today, Month, Days }

        private readonly UsageStore _store;
        private readonly LiveRates _live;
        private readonly UsageTracker _tracker;
        private readonly Settings _settings;

        private readonly RadioButton _liveButton;
        private readonly RadioButton _todayButton;
        private readonly RadioButton _monthButton;
        private readonly RadioButton _daysButton;
        private readonly ComboBox _monthBox;
        private readonly Label _summary;
        private readonly Panel _capStrip;
        private readonly SpeedGraph _speedGraph;
        private readonly BufferedListView _list;
        private readonly CheckBox _countLan;
        private readonly RowSorter _sorter = new RowSorter();
        private readonly Dictionary<string, ListViewItem> _items = new Dictionary<string, ListViewItem>();

        private readonly float _scale;
        private ViewKind _view = ViewKind.Today;
        private bool _allowClose;
        private long _maxRowValue = 1; // largest row total in the current view, for bar scaling

        public MainForm(UsageStore store, LiveRates live, UsageTracker tracker, Settings settings, Icon icon)
        {
            _store = store;
            _live = live;
            _tracker = tracker;
            _settings = settings;

            Text = Program.AppName + " – data usage";
            Icon = icon;
            Font = new Font("Segoe UI", 9f);
            BackColor = Theme.Window;
            ForeColor = Theme.Text;
            using (Graphics g = CreateGraphics()) _scale = g.DpiX / 96f;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(620), S(480));
            MinimumSize = new Size(S(480), S(360));

            _list = new BufferedListView();
            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.HideSelection = false;
            _list.BorderStyle = BorderStyle.None;
            _list.GridLines = false;
            _list.BackColor = Theme.RowOdd;
            _list.ForeColor = Theme.Text;
            _list.OwnerDraw = true;
            _list.Columns.Add("App", S(240));
            _list.Columns.Add("Download", S(110), HorizontalAlignment.Right);
            _list.Columns.Add("Upload", S(110), HorizontalAlignment.Right);
            _list.Columns.Add("Total", S(110), HorizontalAlignment.Right);
            _list.ListViewItemSorter = _sorter;
            _list.ColumnClick += OnColumnClick;
            _list.DrawColumnHeader += OnDrawColumnHeader;
            _list.DrawItem += OnDrawItem;
            _list.DrawSubItem += OnDrawSubItem;

            _summary = new Label();
            _summary.Dock = DockStyle.Top;
            _summary.Height = S(40);
            _summary.Padding = new Padding(S(10), S(0), S(10), S(0));
            _summary.TextAlign = ContentAlignment.MiddleLeft;
            _summary.Font = new Font("Segoe UI Semibold", 11f);
            _summary.BackColor = Theme.Window;
            _summary.ForeColor = Theme.Text;

            _capStrip = new DoubleBufferedPanel();
            _capStrip.Dock = DockStyle.Top;
            _capStrip.Height = S(46);
            _capStrip.BackColor = Theme.Window;
            _capStrip.Cursor = Cursors.Hand;
            _capStrip.Visible = false;
            _capStrip.Paint += OnPaintCapStrip;
            _capStrip.Click += delegate { EditCap(); };

            _speedGraph = new SpeedGraph(_scale);
            _speedGraph.Dock = DockStyle.Top;
            _speedGraph.Height = S(112);
            _speedGraph.Visible = false; // shown only in the Live view

            FlowLayoutPanel toolbar = new FlowLayoutPanel();
            toolbar.Dock = DockStyle.Top;
            toolbar.Height = S(40);
            toolbar.Padding = new Padding(S(8), S(7), S(8), S(0));
            toolbar.WrapContents = false;
            toolbar.BackColor = Theme.Header;

            _liveButton = AddViewButton(toolbar, "Live", ViewKind.Live);
            _todayButton = AddViewButton(toolbar, "Today", ViewKind.Today);
            _monthButton = AddViewButton(toolbar, "Month", ViewKind.Month);
            _daysButton = AddViewButton(toolbar, "By day", ViewKind.Days);

            _monthBox = new ComboBox();
            _monthBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _monthBox.DrawMode = DrawMode.OwnerDrawFixed;
            _monthBox.FlatStyle = FlatStyle.Flat;
            _monthBox.BackColor = Theme.Control;
            _monthBox.ForeColor = Theme.Text;
            _monthBox.Width = S(140);
            _monthBox.Margin = new Padding(S(12), S(2), S(0), S(0));
            _monthBox.SelectedIndexChanged += delegate { ResetRows(); RefreshData(true); };
            _monthBox.DrawItem += OnDrawComboItem;
            toolbar.Controls.Add(_monthBox);

            Panel footer = new Panel();
            footer.Dock = DockStyle.Bottom;
            footer.Height = S(34);
            footer.Padding = new Padding(S(10), S(6), S(10), S(6));
            footer.BackColor = Theme.Header;

            _countLan = new CheckBox();
            _countLan.Text = "Count LAN traffic";
            _countLan.AutoSize = true;
            _countLan.Dock = DockStyle.Left;
            _countLan.FlatStyle = FlatStyle.Flat;
            _countLan.ForeColor = Theme.Text;
            _countLan.BackColor = Theme.Header;
            _countLan.Checked = settings.CountLan;
            _countLan.CheckedChanged += delegate
            {
                _tracker.CountLan = _countLan.Checked;
                _settings.CountLan = _countLan.Checked;
                try { _settings.Save(); } catch (Exception) { }
            };

            Label note = new Label();
            note.Text = "Localhost traffic is never counted.";
            note.AutoSize = true;
            note.Dock = DockStyle.Right;
            note.ForeColor = Theme.TextDim;
            note.BackColor = Theme.Header;
            note.Padding = new Padding(S(0), S(3), S(0), S(0));

            footer.Controls.Add(_countLan);
            footer.Controls.Add(note);

            // Dock order: the first control added is laid out last, so the list fills what is left.
            // Top controls stack in reverse add-order: top-to-bottom toolbar, summary, cap strip, speed graph.
            Controls.Add(_list);
            Controls.Add(_speedGraph);
            Controls.Add(_capStrip);
            Controls.Add(_summary);
            Controls.Add(toolbar);
            Controls.Add(footer);

            _todayButton.Checked = true;
            LoadMonths();
            ApplyView();
        }

        private int S(int pixels)
        {
            return (int)Math.Round(pixels * _scale);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyDarkTitleBar(Handle);
        }

        public void ShowAndActivate()
        {
            if (!Visible)
            {
                LoadMonths();
                RefreshData(true);
                Show();
            }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        public void CloseForExit()
        {
            _allowClose = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // The close button hides the window; the app keeps running in the tray.
            if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        private RadioButton AddViewButton(FlowLayoutPanel toolbar, string text, ViewKind view)
        {
            RadioButton button = new RadioButton();
            button.Text = text;
            button.Appearance = Appearance.Button;
            button.TextAlign = ContentAlignment.MiddleCenter;
            button.Width = S(76);
            button.Height = S(26);
            button.Margin = new Padding(S(0), S(0), S(4), S(0));
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.BackColor = Theme.Control;
            button.ForeColor = Theme.Text;
            button.FlatAppearance.CheckedBackColor = Theme.ControlChecked;
            button.FlatAppearance.MouseOverBackColor = Theme.RowSelected;
            button.CheckedChanged += delegate
            {
                if (!button.Checked) return;
                _view = view;
                ApplyView();
            };
            toolbar.Controls.Add(button);
            return button;
        }

        private void LoadMonths()
        {
            string selected = _monthBox.SelectedItem != null ? ((MonthItem)_monthBox.SelectedItem).Key : null;
            _monthBox.BeginUpdate();
            _monthBox.Items.Clear();
            foreach (string key in _store.AvailableMonths()) _monthBox.Items.Add(new MonthItem(key));
            _monthBox.EndUpdate();

            int index = 0;
            for (int i = 0; i < _monthBox.Items.Count; i++)
                if (((MonthItem)_monthBox.Items[i]).Key == selected) index = i;
            if (_monthBox.Items.Count > 0) _monthBox.SelectedIndex = index;
        }

        private void ApplyView()
        {
            bool live = _view == ViewKind.Live;
            _speedGraph.Visible = live;
            if (live) _speedGraph.Clear(); // start the meter fresh each time Live is opened
            _monthBox.Visible = _view == ViewKind.Month || _view == ViewKind.Days;
            _list.Columns[0].Text = _view == ViewKind.Days ? "Day" : "App";
            _list.Columns[1].Text = _view == ViewKind.Live ? "Download/s" : "Download";
            _list.Columns[2].Text = _view == ViewKind.Live ? "Upload/s" : "Upload";

            // Days sort newest first by date; everything else by total, largest first.
            _sorter.Column = _view == ViewKind.Days ? 0 : 3;
            _sorter.Descending = true;
            ResetRows();
            RefreshData(true);
        }

        private void ResetRows()
        {
            _list.Items.Clear();
            _items.Clear();
        }

        public void RefreshData(bool force)
        {
            // The cap strip always reflects the current calendar month, regardless of the view.
            _capStrip.Visible = _settings.CapGb > 0;
            if (_capStrip.Visible) _capStrip.Invalidate();

            Dictionary<string, Usage> rows;
            string month = _monthBox.SelectedItem != null
                ? ((MonthItem)_monthBox.SelectedItem).Key
                : UsageStore.MonthKey(DateTime.Now);

            switch (_view)
            {
                case ViewKind.Live:
                    rows = _live.Snapshot();
                    Usage liveApps = new Usage();
                    Usage liveTunnel = null;
                    foreach (KeyValuePair<string, Usage> r in rows)
                    {
                        if (IsTunnel(r.Key)) { liveTunnel = r.Value; continue; }
                        liveApps.Add(r.Value);
                    }
                    _summary.Text = "Now   ↓ " + Format.Rate(liveApps.Down) + "    ↑ " + Format.Rate(liveApps.Up)
                        + (liveTunnel != null ? "    •  VPN tunnel " + Format.Rate(liveTunnel.Total) : "");
                    _speedGraph.AddSample(liveApps.Down, liveApps.Up);
                    UpdateRows(rows, true);
                    return;
                case ViewKind.Today:
                    rows = _store.ByAppForDay(DateTime.Now);
                    _summary.Text = SummaryText("Today", rows);
                    break;
                case ViewKind.Month:
                    rows = _store.ByAppForMonth(month);
                    _summary.Text = SummaryText(new MonthItem(month).ToString(), rows);
                    break;
                default:
                    rows = _store.ByDayForMonth(month);
                    _summary.Text = SummaryText(new MonthItem(month).ToString(), rows);
                    break;
            }
            UpdateRows(rows, false);
        }

        private static bool IsTunnel(string key)
        {
            return string.Equals(key, Settings.VpnTunnelLabel, StringComparison.OrdinalIgnoreCase);
        }

        // Apps total excludes the VPN tunnel carrier (the same bytes, already counted under the
        // real apps); the tunnel is shown separately so nothing is hidden or double counted.
        private static string SummaryText(string title, Dictionary<string, Usage> rows)
        {
            Usage sum = new Usage();
            Usage tunnel = null;
            foreach (KeyValuePair<string, Usage> row in rows)
            {
                if (IsTunnel(row.Key)) { tunnel = row.Value; continue; }
                sum.Add(row.Value);
            }
            string text = title + "   ↓ " + Format.Bytes(sum.Down) + "    ↑ " + Format.Bytes(sum.Up)
                + "    Total " + Format.Bytes(sum.Total);
            if (tunnel != null) text += "    •  VPN tunnel " + Format.Bytes(tunnel.Total);
            return text;
        }

        // Updates rows in place so the scroll position and selection survive each refresh.
        private void UpdateRows(Dictionary<string, Usage> rows, bool rates)
        {
            _list.BeginUpdate();
            foreach (KeyValuePair<string, Usage> row in rows)
            {
                ListViewItem item;
                if (!_items.TryGetValue(row.Key, out item))
                {
                    item = new ListViewItem(new[] { row.Key, "", "", "" });
                    // Tag must be set before Add: ListView sorts on insert when
                    // ListViewItemSorter is set, so RowSorter.Compare would otherwise run
                    // against a still-null Tag and throw a NullReferenceException.
                    item.Tag = row.Value;
                    _items[row.Key] = item;
                    _list.Items.Add(item);
                }
                item.Tag = row.Value;
                item.SubItems[1].Text = rates ? Format.Rate(row.Value.Down) : Format.Bytes(row.Value.Down);
                item.SubItems[2].Text = rates ? Format.Rate(row.Value.Up) : Format.Bytes(row.Value.Up);
                item.SubItems[3].Text = rates ? Format.Rate(row.Value.Total) : Format.Bytes(row.Value.Total);
            }

            foreach (string key in new List<string>(_items.Keys))
            {
                if (rows.ContainsKey(key)) continue;
                _list.Items.Remove(_items[key]);
                _items.Remove(key);
            }

            // Scale the in-row usage bars to the largest total in this view.
            long max = 1;
            foreach (Usage u in rows.Values) if (u.Total > max) max = u.Total;
            _maxRowValue = max;

            _list.Sort();
            _list.EndUpdate();
            _list.Invalidate(); // values changed even when the row set did not (e.g. Live)
        }

        private void OnDrawColumnHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (SolidBrush bg = new SolidBrush(Theme.Header)) e.Graphics.FillRectangle(bg, e.Bounds);
            using (Pen line = new Pen(Theme.Grid))
                e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

            bool right = e.Header.TextAlign == HorizontalAlignment.Right;
            string text = e.Header.Text;
            if (e.ColumnIndex == _sorter.Column) text += _sorter.Descending ? "  ▼" : "  ▲";

            int pad = S(8);
            Rectangle r = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - 2 * pad, e.Bounds.Height);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                | (right ? TextFormatFlags.Right : TextFormatFlags.Left);
            TextRenderer.DrawText(e.Graphics, text, _list.Font, r, Theme.TextDim, flags);
        }

        // The whole row -- background, usage bar and every cell's text -- is drawn here, not split
        // with OnDrawSubItem. On mouse hover an owner-drawn ListView re-fires DrawItem but not
        // DrawSubItem, so text drawn in DrawSubItem would get painted over and disappear. Drawing
        // everything in DrawItem keeps the row complete on every repaint.
        private void OnDrawItem(object sender, DrawListViewItemEventArgs e)
        {
            Rectangle rb = e.Bounds;
            Color bg = e.Item.Selected ? Theme.RowSelected
                : ((e.ItemIndex & 1) == 0 ? Theme.RowEven : Theme.RowOdd);
            using (SolidBrush b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, rb);

            Usage u = e.Item.Tag as Usage;
            if (u != null && _maxRowValue > 0 && u.Total > 0)
            {
                double share = Math.Min(1.0, (double)u.Total / _maxRowValue);
                int w = (int)Math.Round(rb.Width * share);
                if (w > 0)
                    using (SolidBrush bar = new SolidBrush(Theme.BarFill))
                        e.Graphics.FillRectangle(bar, rb.X, rb.Y, w, rb.Height);
            }

            if (e.Item.Selected)
                using (SolidBrush accent = new SolidBrush(Theme.Bar))
                    e.Graphics.FillRectangle(accent, rb.X, rb.Y, S(3), rb.Height);

            // Cell text. Column rectangles are computed from column widths rather than from
            // SubItem.Bounds, because the first subitem's bounds span the whole row in Details.
            int pad = S(8);
            int x = rb.X;
            for (int c = 0; c < _list.Columns.Count; c++)
            {
                int colWidth = _list.Columns[c].Width;
                string text = c < e.Item.SubItems.Count ? e.Item.SubItems[c].Text : string.Empty;
                if (!string.IsNullOrEmpty(text))
                {
                    bool right = _list.Columns[c].TextAlign == HorizontalAlignment.Right;
                    Color color = c == 1 ? Theme.DownText : c == 2 ? Theme.UpText : Theme.Text;
                    Rectangle r = new Rectangle(x + pad, rb.Y, colWidth - 2 * pad, rb.Height);
                    TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                        | TextFormatFlags.NoPrefix | (right ? TextFormatFlags.Right : TextFormatFlags.Left);
                    TextRenderer.DrawText(e.Graphics, text, _list.Font, r, color, flags);
                }
                x += colWidth;
            }
        }

        private void OnDrawSubItem(object sender, DrawListViewSubItemEventArgs e)
        {
            // Required so the ListView does not draw default text itself; OnDrawItem draws the row.
            e.DrawDefault = false;
        }

        private static readonly Color CapOver = Color.FromArgb(239, 83, 80); // red when over the limit

        private void OnPaintCapStrip(object sender, PaintEventArgs e)
        {
            double capGb = _settings.CapGb;
            if (capGb <= 0) return;

            long capBytes = (long)(capGb * 1024.0 * 1024.0 * 1024.0);
            long used = _store.MonthTotal(UsageStore.MonthKey(DateTime.Now), Settings.VpnTunnelLabel).Total;
            double frac = capBytes > 0 ? (double)used / capBytes : 0;

            Graphics g = e.Graphics;
            g.Clear(Theme.Window);
            Rectangle area = _capStrip.ClientRectangle;
            int pad = S(10);

            int barH = S(8);
            Rectangle track = new Rectangle(pad, area.Bottom - S(12) - barH, area.Width - 2 * pad, barH);
            using (SolidBrush t = new SolidBrush(Theme.Control)) g.FillRectangle(t, track);

            Color fill = frac >= 1.0 ? CapOver : frac >= 0.8 ? Theme.Amber : Theme.Bar;
            int w = (int)Math.Round(track.Width * Math.Min(1.0, frac));
            if (w > 0) using (SolidBrush f = new SolidBrush(fill)) g.FillRectangle(f, track.X, track.Y, w, track.Height);

            string label = "This month: " + Format.Bytes(used) + " of " + Format.Bytes(capBytes)
                + "  (" + (frac * 100).ToString("0", CultureInfo.InvariantCulture) + "%)"
                + (frac >= 1.0 ? "  — over limit" : "");
            Rectangle textRect = new Rectangle(pad, area.Top + S(4), area.Width - 2 * pad, area.Height - barH - S(14));
            TextFormatFlags vFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(g, label, Font, textRect, frac >= 1.0 ? CapOver : Theme.Text, TextFormatFlags.Left | vFlags);
            TextRenderer.DrawText(g, "click to change", Font, textRect, Theme.TextDim, TextFormatFlags.Right | vFlags);
        }

        private void EditCap()
        {
            double? gb = CapDialog.Show(this, _settings.CapGb, _scale);
            if (gb == null) return;
            _settings.SetCap(gb.Value); // persists and re-arms the tray alerts
            _capStrip.Visible = _settings.CapGb > 0;
            if (_capStrip.Visible) _capStrip.Invalidate();
        }

        private void OnDrawComboItem(object sender, DrawItemEventArgs e)
        {
            bool selected = (e.State & DrawItemState.Selected) != 0;
            Color bg = selected ? Theme.RowSelected : Theme.Control;
            using (SolidBrush b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
            if (e.Index >= 0)
            {
                int pad = S(6);
                Rectangle r = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - 2 * pad, e.Bounds.Height);
                TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
                TextRenderer.DrawText(e.Graphics, _monthBox.Items[e.Index].ToString(), _monthBox.Font, r, Theme.Text, flags);
            }
        }

        private void OnColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (_sorter.Column == e.Column) _sorter.Descending = !_sorter.Descending;
            else
            {
                _sorter.Column = e.Column;
                _sorter.Descending = e.Column != 0 || _view == ViewKind.Days;
            }
            _list.Sort();
        }

        private sealed class RowSorter : IComparer
        {
            public int Column = 3;
            public bool Descending = true;

            public int Compare(object x, object y)
            {
                ListViewItem a = (ListViewItem)x;
                ListViewItem b = (ListViewItem)y;
                Usage ua = (Usage)a.Tag ?? new Usage();
                Usage ub = (Usage)b.Tag ?? new Usage();
                int result;
                switch (Column)
                {
                    case 0: result = string.Compare(a.Text, b.Text, StringComparison.OrdinalIgnoreCase); break;
                    case 1: result = ua.Down.CompareTo(ub.Down); break;
                    case 2: result = ua.Up.CompareTo(ub.Up); break;
                    default: result = ua.Total.CompareTo(ub.Total); break;
                }
                if (result == 0 && Column != 0) result = -string.Compare(a.Text, b.Text, StringComparison.OrdinalIgnoreCase);
                return Descending ? -result : result;
            }
        }

        private sealed class MonthItem
        {
            public readonly string Key;

            public MonthItem(string key) { Key = key; }

            public override string ToString()
            {
                DateTime date;
                return DateTime.TryParseExact(Key, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
                    ? date.ToString("MMMM yyyy", CultureInfo.CurrentCulture)
                    : Key;
            }
        }

        private sealed class BufferedListView : ListView
        {
            public BufferedListView()
            {
                DoubleBuffered = true;
            }
        }

        // Double-buffered so the cap strip's once-a-second repaint does not flicker.
        private sealed class DoubleBufferedPanel : Panel
        {
            public DoubleBufferedPanel()
            {
                DoubleBuffered = true;
            }
        }
    }
}
