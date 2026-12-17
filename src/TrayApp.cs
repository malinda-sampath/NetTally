using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NetTally
{
    /// <summary>Tray icon, 1-second sampling loop and lifetime of the app.</summary>
    internal sealed class TrayApp : ApplicationContext
    {
        private const string ShowEventName = "Local\\NetTally.ShowWindow";
        private const string StopEventName = "Local\\NetTally.Stop";
        private const int SaveEverySeconds = 60;
        private const int TooltipMaxLength = 63; // NotifyIcon.Text limit

        private readonly string _dataDirectory;
        private readonly UsageStore _store;
        private readonly Settings _settings;
        private readonly UsageTracker _tracker = new UsageTracker();
        private readonly LiveRates _live = new LiveRates();
        private readonly EtwNetworkMonitor _monitor;
        private readonly NotifyIcon _icon;
        private readonly Icon _appIcon;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Stopwatch _sinceLastTick = Stopwatch.StartNew();
        private readonly Control _uiInvoker;
        private readonly float _scale;
        private readonly EventWaitHandle _showEvent;
        private readonly RegisteredWaitHandle _showWait;
        private readonly EventWaitHandle _stopEvent;
        private readonly RegisteredWaitHandle _stopWait;
        private ToolStripMenuItem _startupItem;
        private MainForm _form;
        private int _ticks;
        private bool _exiting;

        public TrayApp(bool showWindow)
        {
            _dataDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Program.AppName);
            _store = new UsageStore(_dataDirectory);
            _settings = new Settings(_dataDirectory);
            _tracker.CountLan = _settings.CountLan;
            _tracker.SetVpnNames(_settings.VpnProcesses);

            _monitor = new EtwNetworkMonitor(_tracker.OnTransfer);
            _monitor.Start();

            _uiInvoker = new Control();
            _uiInvoker.CreateControl();
            IntPtr forceHandle = _uiInvoker.Handle;
            using (Graphics g = _uiInvoker.CreateGraphics()) _scale = g.DpiX / 96f;

            _appIcon = AppIcon.Create();
            _icon = new NotifyIcon();
            _icon.Icon = _appIcon;
            _icon.Text = Program.AppName;
            _icon.ContextMenuStrip = BuildMenu();
            _icon.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) ShowWindow();
            };
            _icon.Visible = true;

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 1000;
            _timer.Tick += OnTick;
            _timer.Start();

            // A second launch of the exe sets this event to bring the window up.
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, delegate
            {
                if (!_exiting) _uiInvoker.BeginInvoke(new MethodInvoker(ShowWindow));
            }, null, Timeout.Infinite, false);

            // NetTally has no .exe of its own (see run.ps1), so uninstall.ps1 and "Exit" from a
            // second launch cannot reliably find and kill it by process name, and Task
            // Scheduler's own /End can lose track of it (conhost.exe --headless detaches the
            // real process from the task's job tracking). This event is the one way to ask a
            // running instance to shut down that works regardless of any of that.
            _stopEvent = new EventWaitHandle(false, EventResetMode.AutoReset, StopEventName);
            _stopWait = ThreadPool.RegisterWaitForSingleObject(_stopEvent, delegate
            {
                if (!_exiting) _uiInvoker.BeginInvoke(new MethodInvoker(Exit));
            }, null, Timeout.Infinite, false);

            SystemEvents.SessionEnding += OnSessionEnding;

            if (showWindow) ShowWindow();
            GC.KeepAlive(forceHandle);
        }

        public static void SignalShowWindow()
        {
            Signal(ShowEventName);
        }

        /// <summary>Asks a running instance, in any process, to shut down. Returns once it has
        /// signalled (not once the other process has actually exited).</summary>
        public static bool SignalStop()
        {
            return Signal(StopEventName);
        }

        private static bool Signal(string eventName)
        {
            try
            {
                EventWaitHandle handle;
                if (EventWaitHandle.TryOpenExisting(eventName, out handle))
                {
                    handle.Set();
                    handle.Dispose();
                    return true;
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem open = new ToolStripMenuItem("Open " + Program.AppName, null, delegate { ShowWindow(); });
            open.Font = new Font(open.Font, FontStyle.Bold);
            menu.Items.Add(open);

            _startupItem = new ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartup(); });
            menu.Items.Add(_startupItem);

            menu.Items.Add(new ToolStripMenuItem("Set data cap…", null, delegate { ShowCapDialog(); }));

            menu.Items.Add(new ToolStripMenuItem("Open data folder", null, delegate
            {
                Process.Start("explorer.exe", "\"" + _dataDirectory + "\"");
            }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { Exit(); }));

            menu.Opening += delegate { _startupItem.Checked = StartupTask.IsRegistered(); };
            return menu;
        }

        private void ToggleStartup()
        {
            bool ok = StartupTask.IsRegistered() ? StartupTask.Unregister() : StartupTask.Register();
            if (!ok)
            {
                MessageBox.Show("Could not change the startup task. See README for the manual steps.",
                    Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnTick(object sender, EventArgs e)
        {
            double seconds = _sinceLastTick.Elapsed.TotalSeconds;
            _sinceLastTick.Restart();

            System.Collections.Generic.Dictionary<string, Usage> batch = _tracker.TakePending();
            _store.Add(DateTime.Now, batch);
            _live.Update(batch, seconds);

            _ticks++;
            if (_ticks % SaveEverySeconds == 0) SaveQuietly();

            CheckCapAlerts();
            UpdateTooltip();
            if (_form != null && _form.Visible) _form.RefreshData(false);
        }

        // Shows a tray balloon the first time this month's usage crosses 80% and 100% of the cap.
        // The crossing is remembered in settings so it fires once, not every tick or every launch.
        private void CheckCapAlerts()
        {
            double capGb = _settings.CapGb;
            if (capGb <= 0) return;

            string month = UsageStore.MonthKey(DateTime.Now);
            if (_settings.AlertMonth != month)
            {
                _settings.AlertMonth = month;
                _settings.AlertedLevel = 0;
                SaveSettingsQuietly();
            }

            long capBytes = (long)(capGb * 1024.0 * 1024.0 * 1024.0);
            if (capBytes <= 0) return;

            long used = _store.MonthTotal(month, Settings.VpnTunnelLabel).Total;
            int level = used >= capBytes ? 2 : (used >= (long)(capBytes * 0.8) ? 1 : 0);
            if (level <= _settings.AlertedLevel) return;

            _settings.AlertedLevel = level;
            SaveSettingsQuietly();

            string usedText = Format.Bytes(used) + " of " + Format.Bytes(capBytes) + " this month.";
            if (level == 2)
                _icon.ShowBalloonTip(10000, "Data cap reached", "You've used " + usedText, ToolTipIcon.Warning);
            else
                _icon.ShowBalloonTip(10000, "Data cap: 80% used", usedText, ToolTipIcon.Info);
        }

        private void ShowCapDialog()
        {
            IWin32Window owner = (_form != null && !_form.IsDisposed && _form.Visible) ? _form : null;
            double? gb = CapDialog.Show(owner, _settings.CapGb, _scale);
            if (gb == null) return;

            _settings.SetCap(gb.Value); // SetCap persists and re-arms the alerts
            CheckCapAlerts();
            if (_form != null && !_form.IsDisposed) _form.RefreshData(true);
        }

        private void SaveSettingsQuietly()
        {
            try { _settings.Save(); }
            catch (Exception ex) { Trace.WriteLine("NetTally settings save failed: " + ex.Message); }
        }

        private void UpdateTooltip()
        {
            // Exclude the VPN tunnel carrier from the day total; it is the same bytes already
            // counted under the real apps (see Settings.VpnTunnelLabel).
            Usage today = new Usage();
            foreach (System.Collections.Generic.KeyValuePair<string, Usage> app in _store.ByAppForDay(DateTime.Now))
                if (!string.Equals(app.Key, Settings.VpnTunnelLabel, StringComparison.OrdinalIgnoreCase))
                    today.Add(app.Value);

            string text = "↓ " + Format.Rate(_live.TotalDown) + "  ↑ " + Format.Rate(_live.TotalUp)
                + "\nToday " + Format.Bytes(today.Total);
            if (text.Length > TooltipMaxLength) text = text.Substring(0, TooltipMaxLength);
            _icon.Text = text;
        }

        private void ShowWindow()
        {
            if (_exiting) return;
            if (_form == null || _form.IsDisposed)
            {
                _form = new MainForm(_store, _live, _tracker, _settings, _appIcon);
            }
            _form.ShowAndActivate();
        }

        private void SaveQuietly()
        {
            try
            {
                _store.Save();
            }
            catch (Exception ex)
            {
                // Keep running; the data stays in memory and the next save retries.
                Trace.WriteLine("NetTally save failed: " + ex.Message);
            }
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            // Raised on another thread; save on the UI thread to keep the store single-threaded.
            try { _uiInvoker.Invoke(new MethodInvoker(SaveQuietly)); }
            catch (Exception) { }
        }

        private void Exit()
        {
            if (_exiting) return;
            _exiting = true;

            _timer.Stop();
            _store.Add(DateTime.Now, _tracker.TakePending());
            SaveQuietly();

            SystemEvents.SessionEnding -= OnSessionEnding;
            _showWait.Unregister(null);
            _showEvent.Dispose();
            _stopWait.Unregister(null);
            _stopEvent.Dispose();
            _monitor.Dispose();

            _icon.Visible = false;
            _icon.Dispose();
            if (_form != null && !_form.IsDisposed) _form.CloseForExit();
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Exit();
            base.Dispose(disposing);
        }
    }
}
