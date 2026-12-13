using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LockMonitor
{
    /// <summary>Tray-Anwendung: Menü und Reaktion auf Änderungen der Monitor-Anordnung.</summary>
    internal sealed class TrayApp : ApplicationContext
    {
        private readonly Settings _settings;
        private readonly CursorGuard _guard = new CursorGuard();
        private readonly WindowKeeper _keeper;
        private readonly NotifyIcon _tray;
        private readonly ContextMenuStrip _menu;
        private readonly Font _boldFont;
        private readonly MessageWindow _window;
        private readonly Timer _displayTimer;
        private readonly Icon _iconLocked;
        private readonly Icon _iconOff;
        private readonly Icon _iconIdle;

        private readonly Timer _updateTimer;

        private MonitorDesc[] _monitors = new MonitorDesc[0];
        private bool _enabled = true; // Hauptschalter „Sperre aktiv“
        private UpdateInfo _update;          // gefundene neuere Version
        private Version _updateAnnounced;    // dafür schon eine Benachrichtigung gezeigt
        private bool _updateBusy;
        private Action _balloonClick;

        public TrayApp(bool justUpdated = false)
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
            _tray.BalloonTipClicked += (s, e) =>
            {
                var action = _balloonClick;
                _balloonClick = null;
                action?.Invoke();
            };
            _tray.BalloonTipClosed += (s, e) => _balloonClick = null;

            _displayTimer = new Timer { Interval = 800 };
            _displayTimer.Tick += (s, e) =>
            {
                _displayTimer.Stop();
                RefreshMonitors();
            };

            _keeper = new WindowKeeper(_settings.RestoreWindows);
            _window = new MessageWindow(this);
            _monitors = MonitorEnumerator.Enumerate();
            BuildMenu();
            _guard.Start();
            ApplyLayout();

            // einmal kurz nach dem Start, danach täglich nachsehen; installiert wird erst nach Klick
            _updateTimer = new Timer { Interval = 60 * 1000 };
            _updateTimer.Tick += (s, e) =>
            {
                _updateTimer.Interval = 24 * 60 * 60 * 1000;
                CheckForUpdateQuietly();
            };
            if (_settings.UpdateCheck) _updateTimer.Start();
            Updater.CleanupLeftovers(justUpdated);

            if (justUpdated)
            {
                Log.Info("Aktualisiert auf Version " + Updater.Current.ToString(3));
                Balloon("Lock Monitor aktualisiert", "Version " + Updater.Current.ToString(3) + " läuft.");
            }
            else if (_settings.IsNew)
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
            _keeper.DisplayChanging();
            // sofort übernehmen und kurz danach noch einmal – Windows meldet Änderungen oft in mehreren Schritten
            RefreshMonitors();
            _displayTimer.Stop();
            _displayTimer.Start();
        }

        public void OnPowerBroadcast(int eventType)
        {
            if (eventType == Native.PBT_APMSUSPEND)
                _keeper.Suspending();
            else if (eventType == Native.PBT_APMRESUMEAUTOMATIC || eventType == Native.PBT_APMRESUMESUSPEND)
                OnDisplayChanged();
        }

        private void TogglePower(DisplayTarget target)
        {
            string error;
            if (target.Active)
            {
                if (target.Primary)
                {
                    Balloon("Nicht möglich", "Der Hauptbildschirm kann nicht ausgeschaltet werden. Zuerst in den "
                        + "Windows-Anzeigeeinstellungen einen anderen Monitor zum Hauptbildschirm machen.", ToolTipIcon.Warning);
                    return;
                }
                _keeper.DisplayChanging();
                if (DisplayConfig.TurnOff(target.Key, true, out var entry, out error))
                {
                    _settings.OffMonitors[target.Key] = entry;
                    _settings.Save();
                    Log.Info($"Monitor ausgeschaltet: {target.Name} ({entry.X},{entry.Y} {entry.Width}x{entry.Height})");
                }
            }
            else
            {
                _settings.OffMonitors.TryGetValue(target.Key, out var saved);
                _keeper.DisplayChanging();
                if (DisplayConfig.TurnOn(target.Key, saved, true, out error))
                {
                    _settings.OffMonitors.Remove(target.Key);
                    _settings.Save();
                    Log.Info($"Monitor eingeschaltet: {target.Name}");
                }
            }

            if (error != null)
            {
                Log.Info($"Monitor {(target.Active ? "aus" : "ein")}schalten fehlgeschlagen: {target.Name}: {error}");
                Balloon(target.Name + (target.Active ? " ausschalten" : " einschalten") + " nicht möglich", error,
                    ToolTipIcon.Warning);
            }
            OnDisplayChanged();
        }

        // ---------------------------------------------------------------- Update

        /// <summary>Hintergrund-Prüfung: nur Hinweis, Fehler bleiben still.</summary>
        private async void CheckForUpdateQuietly()
        {
            if (_updateBusy) return;
            try
            {
                var info = await Updater.FindNewerAsync();
                _update = info;
                if (info != null && info.Version != _updateAnnounced)
                {
                    _updateAnnounced = info.Version;
                    Balloon("Update verfügbar", $"Lock Monitor {info.Version.ToString(3)} ist da. Zum Installieren hier klicken.",
                        ToolTipIcon.Info, CheckForUpdate);
                }
            }
            catch (Exception ex)
            {
                Log.Info("Update-Prüfung fehlgeschlagen: " + ex.Message);
            }
        }

        /// <summary>Menü „Nach Updates suchen“: suchen, nachfragen, installieren, neu starten.</summary>
        private async void CheckForUpdate()
        {
            if (_updateBusy) return;
            _updateBusy = true;
            try
            {
                UpdateInfo info;
                try
                {
                    info = await Updater.FindNewerAsync();
                }
                catch (Exception ex)
                {
                    Log.Info("Update-Suche fehlgeschlagen: " + ex.Message);
                    Dialog("Die Suche nach Updates ist fehlgeschlagen.\n\n" + UserMessage(ex), MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                _update = info;
                string current = Updater.Current.ToString(3);
                if (info == null)
                {
                    Dialog($"Lock Monitor ist aktuell (Version {current}).", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                string text = $"Lock Monitor {info.Version.ToString(3)} ist verfügbar (installiert: {current}).\n\n"
                              + (info.Summary.Length > 0 ? info.Summary + "\n\n" : "")
                              + "Jetzt aktualisieren? Lock Monitor startet dafür kurz neu.";
                if (Dialog(text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

                Balloon("Update wird installiert", $"Lock Monitor {info.Version.ToString(3)} wird geladen und startet gleich neu.");
                try
                {
                    await Updater.InstallAsync(info);
                }
                catch (Exception ex)
                {
                    Log.Info("Update fehlgeschlagen: " + ex.Message);
                    if (ex is UpdateException ue && ue.NoWriteAccess)
                    {
                        if (Dialog(ue.Message + "\n\nDie neue Version lässt sich von der Release-Seite herunterladen. Jetzt öffnen?",
                                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                            Process.Start(Updater.ReleasesPage);
                    }
                    else
                    {
                        Dialog("Das Update ist fehlgeschlagen. Die bisherige Version läuft weiter.\n\n" + UserMessage(ex),
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    return;
                }

                await RestartAfterUpdateAsync(info);
            }
            finally
            {
                _updateBusy = false;
            }
        }

        private async Task RestartAfterUpdateAsync(UpdateInfo info)
        {
            Log.Info($"Update auf {info.Version.ToString(3)} installiert, starte neu");
            string exe = Updater.ExePath;
            var start = new ProcessStartInfo(exe, "--after-update " + Process.GetCurrentProcess().Id)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe),
            };
            // die neue Version darf erst starten, wenn die Sperre gegen Doppelstart frei ist
            // (freigeben auf diesem Thread, ihm gehört die Sperre)
            Program.ReleaseSingleInstance();
            try
            {
                // Windows prüft eine neue exe beim ersten Start, das dauert teils über 10 Sekunden. Nicht auf dem
                // UI-Thread warten, sonst hängen Tray-Menü und Maus-Hook – und mit ihm der Mauszeiger.
                await Task.Run(() => Process.Start(start)?.Dispose());
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                try
                {
                    Updater.Revert();
                }
                catch (Exception revertError)
                {
                    Log.Error(revertError);
                }
                Program.AcquireSingleInstance(wait: false);
                Dialog("Die neue Version konnte nicht gestartet werden. Die bisherige Version läuft weiter.\n\n" + ex.Message,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ExitThread();
        }

        private static string UserMessage(Exception ex) =>
            ex is UpdateException ? ex.Message : ex.GetType().Name + ": " + ex.Message;

        /// <summary>Meldung im Vordergrund – Lock Monitor hat kein eigenes Fenster, das sie tragen könnte.</summary>
        private static DialogResult Dialog(string text, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            using (var owner = new Form
            {
                TopMost = true,
                ShowInTaskbar = false,
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.CenterScreen,
                Size = new Size(1, 1),
                Opacity = 0,
            })
            {
                owner.Show();
                owner.Activate();
                return MessageBox.Show(owner, text, "Lock Monitor", buttons, icon);
            }
        }

        private void ToggleRestoreWindows()
        {
            _settings.RestoreWindows = !_settings.RestoreWindows;
            _keeper.Enabled = _settings.RestoreWindows;
            _settings.Save();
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

            _menu.Items.Add(new ToolStripMenuItem("Lock Monitor " + Updater.Current.ToString(3)) { Enabled = false, Font = _boldFont });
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
            _menu.Items.Add(BuildPowerMenu());
            _menu.Items.Add(new ToolStripMenuItem("Fenster auf ihren Monitor zurückholen", null, (s, e) => ToggleRestoreWindows())
            {
                Checked = _settings.RestoreWindows,
            });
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
            var updateItem = _update != null
                ? new ToolStripMenuItem($"Update auf {_update.Version.ToString(3)} installieren") { Font = _boldFont }
                : new ToolStripMenuItem("Nach Updates suchen");
            updateItem.Click += (s, e) => CheckForUpdate();
            _menu.Items.Add(updateItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(new ToolStripMenuItem("Beenden", null, (s, e) => ExitThread()));
        }

        /// <summary>Untermenü „Monitore ein/aus“: Haken = eingeschaltet.</summary>
        private ToolStripMenuItem BuildPowerMenu()
        {
            var menu = new ToolStripMenuItem("Monitore ein-/ausschalten");
            var targets = DisplayConfig.GetTargets();
            int activeCount = targets.Count(t => t.Active);

            foreach (var monitor in _monitors)
            {
                var m = monitor;
                var t = targets.FirstOrDefault(x => x.Active && string.Equals(x.Key, m.Key, StringComparison.OrdinalIgnoreCase));
                menu.DropDownItems.Add(new ToolStripMenuItem($"{m.Number}   {m.Describe()}", null, (s, e) => TogglePower(t))
                {
                    Checked = true,
                    Enabled = t != null && activeCount > 1,
                });
            }
            foreach (var target in targets.Where(x => !x.Active))
            {
                var t = target;
                menu.DropDownItems.Add(new ToolStripMenuItem($"      {t.Name} · aus", null, (s, e) => TogglePower(t)));
            }
            // von Lock Monitor ausgeschaltet, aber gerade nicht erkannt (z.B. im Standby vom Anschluss verschwunden)
            foreach (var off in _settings.OffMonitors.Values)
            {
                if (targets.Any(x => string.Equals(x.Key, off.Key, StringComparison.OrdinalIgnoreCase))) continue;
                menu.DropDownItems.Add(new ToolStripMenuItem(
                    $"      {DisplayConfig.ModelFromKey(off.Key) ?? "Monitor"} · aus, nicht erkannt") { Enabled = false });
            }
            return menu;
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

        private void Balloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Info, Action onClick = null)
        {
            _balloonClick = onClick;
            _tray.ShowBalloonTip(4000, title, text, icon);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _guard.Dispose();
                _keeper.Dispose();
                _tray.Visible = false;
                _tray.Dispose();
                _window.Dispose();
                _menu.Dispose();
                _boldFont.Dispose();
                _displayTimer.Dispose();
                _updateTimer.Dispose();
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
                    else if (m.Msg == Native.WM_POWERBROADCAST)
                        _app.OnPowerBroadcast(m.WParam.ToInt32());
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
