using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace LockMonitor
{
    /// <summary>Tray-Anwendung: Menü und Reaktion auf Änderungen der Monitor-Anordnung.</summary>
    internal sealed class TrayApp : ApplicationContext
    {
        private readonly Settings _settings;
        private readonly CursorGuard _guard = new CursorGuard();
        private readonly NotifyIcon _tray;
        private readonly ContextMenuStrip _menu;
        private readonly Font _boldFont;
        private readonly MessageWindow _window;
        private readonly Timer _displayTimer;
        private readonly Icon _iconLocked;
        private readonly Icon _iconOff;
        private readonly Icon _iconIdle;

        private MonitorDesc[] _monitors = new MonitorDesc[0];
        private bool _enabled = true; // Hauptschalter „Sperre aktiv“

        public TrayApp()
        {
            _settings = Settings.Load();

            int iconSize = Math.Max(16, SystemInformation.SmallIconSize.Width);
            _iconLocked = TrayIcons.Create(iconSize, Colors.Locked, closed: true);
            _iconOff = TrayIcons.Create(iconSize, Colors.Unlocked, closed: false);
            _iconIdle = TrayIcons.Create(iconSize, Colors.Idle, closed: false);

            _menu = new ContextMenuStrip();
            _boldFont = new Font(_menu.Font, FontStyle.Bold);
            _menu.Opening += (s, e) =>
            {
                BuildMenu();
                e.Cancel = false;
            };

            _tray = new NotifyIcon
            {
                Icon = _iconIdle,
                Text = "Lock Monitor",
                ContextMenuStrip = _menu,
                Visible = true,
            };
            _tray.MouseDoubleClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) ToggleEnabled();
            };

            _displayTimer = new Timer { Interval = 800 };
            _displayTimer.Tick += (s, e) =>
            {
                _displayTimer.Stop();
                RefreshMonitors();
            };

            _window = new MessageWindow(this);
            _monitors = MonitorEnumerator.Enumerate();
            BuildMenu();
            _guard.Start();
            ApplyLayout();

            if (_settings.IsNew)
                Balloon("Lock Monitor läuft",
                    "Rechtsklick auf das Symbol und den Monitor anhaken, der gesperrt werden soll. Zum Wechseln dann "
                    + _settings.HoldKey.Label + " gedrückt halten.");
            else if (_settings.LockedKeys.Count > 0 && !_monitors.Any(IsLocked))
                Balloon("Lock Monitor", "Der gesperrte Monitor ist gerade nicht angeschlossen – keine Sperre aktiv.");
        }

        private bool IsLocked(MonitorDesc m) => _settings.LockedKeys.Contains(m.Key);

        // ---------------------------------------------------------------- Zustand

        private void ApplyLayout()
        {
            var rects = _monitors.Select(m => m.Bounds).ToArray();
            var locked = _monitors.Select(IsLocked).ToArray();
            bool active = _enabled && locked.Contains(true) && locked.Contains(false);

            _guard.Layout = new Layout(rects, locked, active, _settings.HoldKey.VirtualKeys);
            UpdateTray();
        }

        private void RefreshMonitors()
        {
            _monitors = MonitorEnumerator.Enumerate();
            ApplyLayout();
        }

        public void OnDisplayChanged()
        {
            // sofort übernehmen und kurz danach noch einmal – Windows meldet Änderungen oft in mehreren Schritten
            RefreshMonitors();
            _displayTimer.Stop();
            _displayTimer.Start();
        }

        private void ToggleEnabled()
        {
            _enabled = !_enabled;
            ApplyLayout();
        }

        private void ToggleMonitor(MonitorDesc m)
        {
            if (IsLocked(m))
            {
                _settings.LockedKeys.Remove(m.Key);
            }
            else
            {
                if (_monitors.Count(x => !IsLocked(x)) <= 1)
                {
                    Balloon("Nicht möglich", "Mindestens ein Monitor muss frei bleiben.", ToolTipIcon.Warning);
                    return;
                }
                _settings.LockedKeys.Add(m.Key);
                _enabled = true;
            }
            _settings.Save();
            ApplyLayout();
        }

        private void SetHoldKey(HoldKey key)
        {
            _settings.HoldKey = key;
            _settings.Save();
            ApplyLayout();
        }

        private void UpdateTray()
        {
            var lockedNumbers = _monitors.Where(IsLocked).Select(m => m.Number).ToArray();
            string text;
            Icon icon;

            if (lockedNumbers.Length == 0)
            {
                icon = _iconIdle;
                text = "kein Monitor gesperrt";
            }
            else if (lockedNumbers.Length == _monitors.Length)
            {
                icon = _iconIdle;
                text = "inaktiv – kein freier Monitor";
            }
            else if (!_enabled)
            {
                icon = _iconOff;
                text = "Sperre ausgeschaltet";
            }
            else
            {
                icon = _iconLocked;
                text = (lockedNumbers.Length == 1 ? "Monitor " : "Monitore ") + string.Join(", ", lockedNumbers)
                       + " gesperrt – " + _settings.HoldKey.Label + " halten";
            }

            text = "Lock Monitor: " + text;
            _tray.Icon = icon;
            _tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }

        // ---------------------------------------------------------------- Menü

        private void BuildMenu()
        {
            var old = _menu.Items.Cast<ToolStripItem>().ToArray();
            _menu.Items.Clear();
            foreach (var item in old) item.Dispose();

            _menu.Items.Add(new ToolStripMenuItem("Lock Monitor") { Enabled = false, Font = _boldFont });
            _menu.Items.Add(new ToolStripMenuItem("Sperre aktiv", null, (s, e) => ToggleEnabled())
            {
                Checked = _enabled,
                ShortcutKeyDisplayString = "Doppelklick",
            });
            _menu.Items.Add(new ToolStripSeparator());

            _menu.Items.Add(new ToolStripMenuItem("Gesperrte Monitore:") { Enabled = false });
            foreach (var monitor in _monitors)
            {
                var m = monitor;
                _menu.Items.Add(new ToolStripMenuItem($"{m.Number}   {m.Describe()}", null, (s, e) => ToggleMonitor(m))
                {
                    Checked = IsLocked(m),
                });
            }
            _menu.Items.Add(new ToolStripMenuItem("Monitore identifizieren", null, (s, e) => Identify()));
            _menu.Items.Add(new ToolStripSeparator());

            var holdMenu = new ToolStripMenuItem("Zum Wechseln gedrückt halten");
            foreach (var option in HoldKey.All)
            {
                var k = option;
                holdMenu.DropDownItems.Add(new ToolStripMenuItem(k.Label, null, (s, e) => SetHoldKey(k))
                {
                    Checked = k == _settings.HoldKey,
                });
            }
            _menu.Items.Add(holdMenu);
            _menu.Items.Add(new ToolStripMenuItem("Mit Windows starten", null, (s, e) => ToggleAutostart())
            {
                Checked = Autostart.IsEnabled,
            });
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(new ToolStripMenuItem("Beenden", null, (s, e) => ExitThread()));
        }

        private void Identify()
        {
            foreach (var m in _monitors)
                OverlayForm.ShowIdentify(m, IsLocked(m));
        }

        private void ToggleAutostart()
        {
            try
            {
                Autostart.Set(!Autostart.IsEnabled);
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                MessageBox.Show("Autostart konnte nicht geändert werden:\n" + ex.Message, "Lock Monitor",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void Balloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
        {
            _tray.ShowBalloonTip(4000, title, text, icon);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _guard.Dispose();
                _tray.Visible = false;
                _tray.Dispose();
                _window.Dispose();
                _menu.Dispose();
                _boldFont.Dispose();
                _displayTimer.Dispose();
                TrayIcons.Destroy(_iconLocked);
                TrayIcons.Destroy(_iconOff);
                TrayIcons.Destroy(_iconIdle);
            }
            base.Dispose(disposing);
        }

        /// <summary>Unsichtbares Top-Level-Fenster für WM_DISPLAYCHANGE.</summary>
        private sealed class MessageWindow : NativeWindow, IDisposable
        {
            private readonly TrayApp _app;

            public MessageWindow(TrayApp app)
            {
                _app = app;
                CreateHandle(new CreateParams { Caption = "LockMonitor.MessageWindow" });
            }

            protected override void WndProc(ref Message m)
            {
                try
                {
                    if (m.Msg == Native.WM_DISPLAYCHANGE)
                        _app.OnDisplayChanged();
                }
                catch (Exception ex)
                {
                    Log.Error(ex);
                }
                base.WndProc(ref m);
            }

            public void Dispose() => DestroyHandle();
        }
    }
}
