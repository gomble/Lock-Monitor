using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LockMonitor
{
    /// <summary>
    /// Merkt sich laufend, wo jedes Fenster liegt, getrennt nach Monitor-Zusammenstellung. Verschwindet ein Monitor
    /// (Notebook abgedockt, Monitor ausgeschaltet, Monitor im Standby), schiebt Windows dessen Fenster auf die übrigen.
    /// Kommt der Monitor wieder, holt Lock Monitor seine Fenster an ihre alte Stelle zurück. Alle anderen Fenster
    /// bleiben, wo sie sind.
    /// Läuft komplett auf dem UI-Thread; an fremde Fenster gehen nur asynchrone Verschiebe-Aufträge, damit ein
    /// hängendes Programm Lock Monitor nicht blockiert.
    /// </summary>
    internal sealed class WindowKeeper : IDisposable
    {
        private const int SnapshotInterval = 2000;
        private const int SettleDelay = 2500;      // Windows meldet Monitor-Änderungen oft in mehreren Schritten
        private const int SecondPassDelay = 1200;  // nach einem DPI-Wechsel skalieren manche Programme nach

        private static readonly HashSet<string> IgnoredClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
            "Windows.UI.Core.CoreWindow", "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow",
            "MultitaskingViewFrame", "ForegroundStaging", "Shell_InputSwitchTopLevelWindow",
        };

        private sealed class Entry
        {
            public IntPtr Hwnd;
            public uint Pid;
            public string Class;
            public string MonitorKey;
            public RECT Monitor;       // Lage des Monitors bei der Aufnahme
            public bool Maximized;
            public bool Minimized;
            public uint Flags;         // WPF_RESTORETOMAXIMIZED
            public RECT Rect;          // tatsächliche Lage (Bildschirmkoordinaten)
            public RECT Normal;        // Lage im Normalzustand (Arbeitsbereichs-Koordinaten)
        }

        private sealed class Job
        {
            public Entry Entry;
            public IntPtr TargetMonitor;
            public bool SameSize;      // Monitor hat noch dieselbe Auflösung
            public RECT Rect;
            public RECT Normal;
        }

        private readonly Dictionary<string, List<Entry>> _snapshots = new Dictionary<string, List<Entry>>();
        private readonly Timer _snapshotTimer;
        private readonly Timer _settleTimer;
        private readonly Timer _passTimer;
        private readonly uint _ownPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        private readonly StringBuilder _classBuffer = new StringBuilder(256);

        private bool _enabled;
        private bool _stable;
        private string _signature;    // welche Monitore (Geräte-Pfade)
        private string _fingerprint;  // Monitor-Handles und -Lagen, schnell zu prüfen
        private Dictionary<IntPtr, MonitorDesc> _byHandle = new Dictionary<IntPtr, MonitorDesc>();
        private List<Job> _pending;

        public WindowKeeper(bool enabled)
        {
            _snapshotTimer = new Timer { Interval = SnapshotInterval };
            _snapshotTimer.Tick += (s, e) => Guarded(TakeSnapshot);
            _settleTimer = new Timer { Interval = SettleDelay };
            _settleTimer.Tick += (s, e) =>
            {
                _settleTimer.Stop();
                Guarded(Settle);
            };
            _passTimer = new Timer { Interval = SecondPassDelay };
            _passTimer.Tick += (s, e) =>
            {
                _passTimer.Stop();
                Guarded(SecondPass);
            };

            _enabled = enabled;
            BecomeStable(MonitorEnumerator.Enumerate());
            _snapshotTimer.Start();
        }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                _enabled = value;
                _snapshots.Clear();
                if (value) TakeSnapshot();
            }
        }

        /// <summary>Die Monitor-Anordnung ändert sich: nichts aufnehmen, bis sie wieder ruhig ist.</summary>
        public void DisplayChanging()
        {
            Log.Debug(() => "Anzeige ändert sich");
            _stable = false;
            _pending = null;
            _passTimer.Stop();
            _settleTimer.Stop();
            _settleTimer.Start();
        }

        /// <summary>Energiesparmodus: bis nach dem Aufwachen nichts aufnehmen.</summary>
        public void Suspending()
        {
            _stable = false;
            _pending = null;
            _passTimer.Stop();
            _settleTimer.Stop();
        }

        // ---------------------------------------------------------------- Ablauf

        private void TakeSnapshot()
        {
            if (!_enabled || !_stable) return;

            // Windows verschiebt Fenster erst, nachdem sich die Monitore geändert haben: ist der Fingerabdruck
            // vor und nach der Aufnahme derselbe wie im ruhigen Zustand, stammt die Aufnahme nicht aus einem Umbau
            string before = Fingerprint();
            if (before != _fingerprint)
            {
                DisplayChanging();
                return;
            }
            var list = Capture();
            if (Fingerprint() != before)
            {
                DisplayChanging();
                return;
            }
            _snapshots[_signature] = list;
            Log.Debug(() => $"Aufnahme {_snapshots.Count}/{_signature.GetHashCode():X8}: {list.Count} Fenster");
        }

        private void Settle()
        {
            var monitors = MonitorEnumerator.Enumerate();
            bool found = _snapshots.TryGetValue(Signature(monitors), out var snapshot);
            Log.Debug(() => $"Ruhig: {monitors.Length} Monitore, Aufnahme vorhanden={found} ({Signature(monitors).GetHashCode():X8})");
            if (_enabled && found)
            {
                // Vergleichsbasis: der letzte ruhige Zustand vor der Änderung (_signature wird erst in BecomeStable neu gesetzt)
                _snapshots.TryGetValue(_signature ?? "", out var before);
                var previousKeys = new HashSet<string>((_signature ?? "").Split('|'), StringComparer.OrdinalIgnoreCase);
                var jobs = Restore(snapshot, monitors, before, previousKeys);
                if (jobs.Count > 0)
                {
                    _pending = jobs;
                    _fingerprint = FingerprintOf(monitors);
                    _passTimer.Start();
                    return;
                }
            }
            BecomeStable(monitors);
        }

        private void SecondPass()
        {
            var jobs = _pending;
            _pending = null;
            if (jobs == null) return;
            if (Fingerprint() != _fingerprint)
            {
                DisplayChanging();
                return;
            }
            foreach (var job in jobs)
                Fix(job);
            BecomeStable(MonitorEnumerator.Enumerate());
        }

        private void BecomeStable(MonitorDesc[] monitors)
        {
            _signature = Signature(monitors);
            _fingerprint = FingerprintOf(monitors);
            _byHandle = new Dictionary<IntPtr, MonitorDesc>();
            foreach (var m in monitors)
                _byHandle[m.Handle] = m;
            _stable = true;
            TakeSnapshot();
        }

        // ---------------------------------------------------------------- Aufnehmen

        private List<Entry> Capture()
        {
            var list = new List<Entry>();
            Native.EnumWindowsProc callback = (hwnd, _) =>
            {
                var e = Describe(hwnd);
                if (e != null) list.Add(e);
                return true;
            };
            Native.EnumWindows(callback, IntPtr.Zero); // liefert die Fenster von oben nach unten
            GC.KeepAlive(callback);
            return list;
        }

        private Entry Describe(IntPtr hwnd)
        {
            if (!Native.IsWindowVisible(hwnd)) return null;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == _ownPid) return null;

            int style = Native.GetWindowLong(hwnd, Native.GWL_STYLE);
            int exStyle = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            if ((style & Native.WS_CHILD) != 0) return null;
            // Tooltips, Menüs, Benachrichtigungen; schwebende Werkzeugfenster mit Titelleiste bleiben drin
            if ((exStyle & Native.WS_EX_TOOLWINDOW) != 0 && (style & Native.WS_CAPTION) != Native.WS_CAPTION) return null;

            string cls = ClassName(hwnd);
            if (IgnoredClasses.Contains(cls)) return null;

            var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
            if (!Native.GetWindowPlacement(hwnd, ref wp) || !Native.GetWindowRect(hwnd, out var rect)) return null;
            bool minimized = Native.IsIconic(hwnd);
            if (!minimized && (rect.Width <= 0 || rect.Height <= 0)) return null;

            // bei minimierten Fenstern zählt der Monitor, auf dem sie sich wieder öffnen
            var hmon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
            if (!_byHandle.TryGetValue(hmon, out var monitor)) return null;

            return new Entry
            {
                Hwnd = hwnd,
                Pid = pid,
                Class = cls,
                MonitorKey = monitor.Key,
                Monitor = monitor.Bounds,
                Maximized = !minimized && Native.IsZoomed(hwnd),
                Minimized = minimized,
                Flags = wp.flags & Native.WPF_RESTORETOMAXIMIZED,
                Rect = rect,
                Normal = wp.rcNormalPosition,
            };
        }

        // ---------------------------------------------------------------- Zurückholen

        /// <summary>
        /// Holt Fenster aus <paramref name="snapshot"/> (Aufnahme dieser Monitor-Zusammenstellung) zurück, die nicht auf
        /// ihrem Monitor liegen. Damit eine alte Aufnahme keine Fenster verschiebt, die inzwischen absichtlich woanders
        /// liegen, zählt ein Fenster nur, wenn sein Monitor gerade erst (wieder) dazugekommen ist, oder wenn es direkt
        /// vor der Änderung noch auf diesem Monitor lag und Windows es seitdem weggeschoben hat.
        /// </summary>
        private List<Job> Restore(List<Entry> snapshot, MonitorDesc[] monitors, List<Entry> before, HashSet<string> previousKeys)
        {
            var byKey = new Dictionary<string, MonitorDesc>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in monitors)
                byKey[m.Key] = m;
            var beforeByHwnd = new Dictionary<IntPtr, Entry>();
            foreach (var b in before ?? new List<Entry>())
                beforeByHwnd[b.Hwnd] = b;

            var jobs = new List<Job>();
            // unterstes Fenster zuerst: falls doch eines nach vorn kommt, bleibt die Stapelreihenfolge erhalten
            for (int i = snapshot.Count - 1; i >= 0; i--)
            {
                var e = snapshot[i];
                bool known = byKey.TryGetValue(e.MonitorKey, out var target);
                bool same = known && StillSame(e);
                var curMon = Native.MonitorFromWindow(e.Hwnd, Native.MONITOR_DEFAULTTONEAREST);
                // „Fenster minimieren, wenn ein Monitor getrennt wird“: minimiert zählt nicht als daheim
                bool minimizedSince = same && !e.Minimized && Native.IsIconic(e.Hwnd);
                bool home = same && curMon == target.Handle && !minimizedSince;
                bool returned = !previousKeys.Contains(e.MonitorKey);
                bool pushedAway = beforeByHwnd.TryGetValue(e.Hwnd, out var prev)
                                  && string.Equals(prev.MonitorKey, e.MonitorKey, StringComparison.OrdinalIgnoreCase);
                Log.Debug(() =>
                {
                    Native.GetWindowRect(e.Hwnd, out var now);
                    return $"  {e.Class} {e.Hwnd.ToInt64():X}: gleich={same} daheim={home} minimiert={minimizedSince} Monitor neu={returned} "
                           + $"weggeschoben={pushedAway} war {e.Rect.Left},{e.Rect.Top} auf "
                           + $"{e.MonitorKey.Split('#').ElementAtOrDefault(1)} jetzt {now.Left},{now.Top}";
                });
                if (!known || !same || home || !(returned || pushedAway)) continue;

                int dx = target.Bounds.Left - e.Monitor.Left, dy = target.Bounds.Top - e.Monitor.Top;
                var job = new Job
                {
                    Entry = e,
                    TargetMonitor = target.Handle,
                    SameSize = target.Bounds.Width == e.Monitor.Width && target.Bounds.Height == e.Monitor.Height,
                    Rect = Offset(e.Rect, dx, dy),
                    Normal = Offset(e.Normal, dx, dy),
                };
                Apply(job);
                jobs.Add(job);
            }

            if (jobs.Count > 0)
                Log.Info($"Fensterpositionen: {jobs.Count} Fenster auf ihren Monitor zurückgeholt");
            return jobs;
        }

        private static void Apply(Job job)
        {
            var e = job.Entry;
            var hwnd = e.Hwnd;
            var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
            if (!Native.GetWindowPlacement(hwnd, ref wp)) return;

            bool nowMinimized = Native.IsIconic(hwnd);
            bool nowMaximized = Native.IsZoomed(hwnd);
            wp.rcNormalPosition = job.Normal;
            wp.flags = Native.WPF_ASYNCWINDOWPLACEMENT;

            if (e.Minimized && nowMinimized)
            {
                // bleibt minimiert, öffnet sich aber wieder auf seinem Monitor
                wp.flags |= e.Flags;
                wp.showCmd = Native.SW_SHOWMINNOACTIVE;
                Native.SetWindowPlacement(hwnd, ref wp);
            }
            else if (e.Maximized && nowMaximized && job.SameSize)
            {
                // maximiert hinüberschieben, ohne das Fenster zu aktivieren
                wp.showCmd = Native.SW_SHOWNA;
                Native.SetWindowPlacement(hwnd, ref wp);
                Move(hwnd, job.Rect);
            }
            else if (e.Maximized)
            {
                // erst normal auf den Ziel-Monitor, dann dort maximieren. SW_SHOWMAXIMIZED will aktivieren, aber ein
                // Programm im Hintergrund darf Windows nicht den Fokus nehmen (gemessen: kein Fokuswechsel, kein Blinken)
                wp.showCmd = Native.SW_SHOWNOACTIVATE;
                Native.SetWindowPlacement(hwnd, ref wp);
                wp.showCmd = Native.SW_SHOWMAXIMIZED;
                Native.SetWindowPlacement(hwnd, ref wp);
            }
            else
            {
                wp.showCmd = nowMinimized || nowMaximized ? Native.SW_SHOWNOACTIVATE : Native.SW_SHOWNA;
                Native.SetWindowPlacement(hwnd, ref wp);
                // eingerastete Fenster (Snap) liegen nicht auf ihrer Normal-Lage
                if (!e.Minimized) Move(hwnd, job.Rect);
            }
        }

        /// <summary>Zweiter Durchgang: Programme, die sich nach einem DPI-Wechsel neu skaliert haben, nachziehen.</summary>
        private void Fix(Job job)
        {
            var e = job.Entry;
            if (e.Minimized || !StillSame(e)) return;
            if (Native.MonitorFromWindow(e.Hwnd, Native.MONITOR_DEFAULTTONEAREST) != job.TargetMonitor)
            {
                Apply(job);
                return;
            }
            if (e.Maximized && !job.SameSize) return;
            if (Native.GetWindowRect(e.Hwnd, out var r)
                && (r.Left != job.Rect.Left || r.Top != job.Rect.Top || r.Width != job.Rect.Width || r.Height != job.Rect.Height))
                Move(e.Hwnd, job.Rect);
        }

        private static void Move(IntPtr hwnd, RECT r) =>
            Native.SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height,
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_ASYNCWINDOWPOS);

        // ---------------------------------------------------------------- Hilfen

        /// <summary>Gleiches Fenster wie bei der Aufnahme? Fenster-Handles werden nach dem Schließen wiederverwendet.</summary>
        private bool StillSame(Entry e)
        {
            if (!Native.IsWindow(e.Hwnd) || !Native.IsWindowVisible(e.Hwnd) || Native.IsHungAppWindow(e.Hwnd)) return false;
            Native.GetWindowThreadProcessId(e.Hwnd, out uint pid);
            return pid == e.Pid && ClassName(e.Hwnd) == e.Class;
        }

        private string ClassName(IntPtr hwnd)
        {
            _classBuffer.Clear();
            Native.GetClassName(hwnd, _classBuffer, _classBuffer.Capacity);
            return _classBuffer.ToString();
        }

        private static RECT Offset(RECT r, int dx, int dy) =>
            new RECT { Left = r.Left + dx, Top = r.Top + dy, Right = r.Right + dx, Bottom = r.Bottom + dy };

        private static string Signature(IEnumerable<MonitorDesc> monitors) =>
            string.Join("|", monitors.Select(m => m.Key.ToUpperInvariant()).OrderBy(k => k, StringComparer.Ordinal));

        private static string FingerprintOf(IEnumerable<MonitorDesc> monitors) =>
            FingerprintOf(monitors.Select(m => Tuple.Create(m.Handle, m.Bounds)));

        private static string Fingerprint()
        {
            var list = new List<Tuple<IntPtr, RECT>>();
            Native.MonitorEnumProc callback = (IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
            {
                list.Add(Tuple.Create(hMonitor, rect));
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            return FingerprintOf(list);
        }

        private static string FingerprintOf(IEnumerable<Tuple<IntPtr, RECT>> monitors) =>
            string.Join(";", monitors.OrderBy(t => t.Item1.ToInt64()).Select(t =>
                $"{t.Item1.ToInt64():X}:{t.Item2.Left},{t.Item2.Top},{t.Item2.Right},{t.Item2.Bottom}"));

        private static void Guarded(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }

        public void Dispose()
        {
            _snapshotTimer.Dispose();
            _settleTimer.Dispose();
            _passTimer.Dispose();
        }
    }
}
