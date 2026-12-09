using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace LockMonitor
{
    /// <summary>Ein angeschlossener Monitor (Koordinaten in physischen Pixeln).</summary>
    internal sealed class MonitorDesc
    {
        /// <summary>1-basiert, von links nach rechts sortiert.</summary>
        public int Number;
        public IntPtr Handle;
        /// <summary>GDI-Name, z.B. \\.\DISPLAY1</summary>
        public string DeviceName;
        /// <summary>Stabiler Schlüssel zum Speichern (Geräte-Pfad des Monitors).</summary>
        public string Key;
        /// <summary>PnP-Hersteller-/Modellcode, z.B. DEL41A8 (falls ermittelbar).</summary>
        public string Model;
        /// <summary>Anzeigename aus den EDID-Daten, z.B. „DELL U2723QE“ (falls ermittelbar).</summary>
        public string Name;
        public RECT Bounds;
        public bool Primary;
        public int Dpi = 96;

        public string ShortName => DeviceName != null && DeviceName.StartsWith(@"\\.\") ? DeviceName.Substring(4) : DeviceName;

        public string Describe()
        {
            var parts = new List<string> { Name ?? Model ?? ShortName };
            parts.Add($"{Bounds.Width}×{Bounds.Height}");
            if (Primary) parts.Add("Hauptbildschirm");
            return string.Join(" · ", parts);
        }
    }

    internal static class MonitorEnumerator
    {
        public static MonitorDesc[] Enumerate()
        {
            var list = new List<MonitorDesc>();
            Native.MonitorEnumProc callback = (IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(MONITORINFOEX)) };
                if (Native.GetMonitorInfo(hMonitor, ref mi))
                {
                    var m = new MonitorDesc
                    {
                        Handle = hMonitor,
                        DeviceName = mi.szDevice,
                        Bounds = mi.rcMonitor,
                        Primary = (mi.dwFlags & Native.MONITORINFOF_PRIMARY) != 0,
                        Dpi = GetDpi(hMonitor),
                    };
                    m.Key = BuildKey(m, out m.Model);
                    list.Add(m);
                }
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            GC.KeepAlive(callback);

            var sorted = list.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToArray();
            var targets = DisplayConfig.GetTargets();
            for (int i = 0; i < sorted.Length; i++)
            {
                sorted[i].Number = i + 1;
                sorted[i].Name = targets.FirstOrDefault(t =>
                    string.Equals(t.Key, sorted[i].Key, StringComparison.OrdinalIgnoreCase))?.Name;
            }
            return sorted;
        }

        public static int GetDpi(IntPtr hMonitor)
        {
            try
            {
                if (Native.GetDpiForMonitor(hMonitor, Native.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
                    return (int)dpiX;
            }
            catch (Exception)
            {
                // shcore.dll fehlt nur auf sehr alten Systemen
            }
            return 96;
        }

        /// <summary>
        /// Der Geräte-Interface-Pfad (\\?\DISPLAY#DEL41A8#...#{...}) identifiziert den physischen Monitor
        /// samt Anschluss und bleibt über Neustarts und Umsortieren der Anzeige stabil.
        /// </summary>
        private static string BuildKey(MonitorDesc m, out string model)
        {
            model = null;
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
            if (Native.EnumDisplayDevices(m.DeviceName, 0, ref dd, Native.EDD_GET_DEVICE_INTERFACE_NAME)
                && !string.IsNullOrEmpty(dd.DeviceID))
            {
                var parts = dd.DeviceID.Split('#');
                if (parts.Length > 1) model = parts[1];
                return dd.DeviceID;
            }
            return $"{m.DeviceName}@{m.Bounds.Left},{m.Bounds.Top},{m.Bounds.Width}x{m.Bounds.Height}";
        }
    }

    /// <summary>
    /// Unveränderlicher Schnappschuss der Monitor-Rechtecke und Sperren. Wird vom Hook-Thread
    /// gelesen, deshalb nur Arithmetik, keine Allokationen, keine Systemaufrufe.
    /// </summary>
    internal sealed class Layout
    {
        public static readonly Layout Empty = new Layout(new RECT[0], new bool[0], false, new int[0]);

        public readonly RECT[] Rects;
        public readonly bool[] Locked;
        public readonly bool Active;
        /// <summary>Virtual-Key-Codes, die alle gedrückt sein müssen, um einen gesperrten Monitor zu betreten.</summary>
        public readonly int[] HoldKeys;

        public Layout(RECT[] rects, bool[] locked, bool active, int[] holdKeys)
        {
            Rects = rects;
            Locked = locked;
            Active = active;
            HoldKeys = holdKeys ?? new int[0];
        }

        /// <summary>Monitor, auf dem der Punkt liegt (oder der nächstgelegene, falls in einer Lücke).</summary>
        public int MonitorAt(int x, int y)
        {
            int best = -1;
            long bestDist = long.MaxValue;
            for (int i = 0; i < Rects.Length; i++)
            {
                long d = DistSq(Rects[i], x, y);
                if (d == 0) return i;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            return best;
        }

        /// <summary>Monitor, der den Punkt enthält, sonst -1.</summary>
        public int Containing(int x, int y)
        {
            for (int i = 0; i < Rects.Length; i++)
            {
                var r = Rects[i];
                if (x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom) return i;
            }
            return -1;
        }

        /// <summary>
        /// Monitor, auf dem der Zeiger nach einer Bewegung von <paramref name="curMon"/> nach x/y landet.
        /// Liegt x/y in keinem Monitor (Lücke neben einem versetzten Monitor), springt Windows mit
        /// „Einfache Cursorbewegung zwischen Anzeigen“ auf einen Monitor jenseits der überquerten Kante,
        /// ohne diese Einstellung bleibt der Zeiger auf <paramref name="curMon"/>. Vorhergesagt wird
        /// der nächstgelegene Monitor jenseits der Kante – ist der gesperrt, wird die Bewegung blockiert.
        /// </summary>
        public int Landing(int x, int y, int curMon)
        {
            int inside = Containing(x, y);
            if (inside >= 0 || curMon < 0) return inside;

            var c = Rects[curMon];
            bool left = x < c.Left, right = x >= c.Right, up = y < c.Top, down = y >= c.Bottom;
            int best = curMon;
            long bestDist = long.MaxValue;
            for (int i = 0; i < Rects.Length; i++)
            {
                if (i == curMon) continue;
                var m = Rects[i];
                bool beyond = (left && m.Right <= c.Left) || (right && m.Left >= c.Right)
                              || (up && m.Bottom <= c.Top) || (down && m.Top >= c.Bottom);
                if (!beyond) continue;
                long d = DistSq(m, x, y);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            return best;
        }

        public int NearestUnlocked(int x, int y)
        {
            int best = -1;
            long bestDist = long.MaxValue;
            for (int i = 0; i < Rects.Length; i++)
            {
                if (Locked[i]) continue;
                long d = DistSq(Rects[i], x, y);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            return best;
        }

        /// <summary>
        /// Darf der Zeiger auf x/y stehen, wenn er zuletzt erlaubt auf <paramref name="fromX"/>/<paramref name="fromY"/>
        /// war (ohne Freigabe-Taste)? Gesperrt ist nur das <b>Betreten</b> eines gesperrten Monitors; wer
        /// erlaubt drauf ist, darf sich dort frei bewegen und ihn verlassen.
        /// Falls nicht, liefert <paramref name="safe"/> die Ersatzposition: x/y, eingeklemmt in den Monitor
        /// der erlaubten Position.
        /// </summary>
        public bool TryRedirect(int x, int y, int fromX, int fromY, out POINT safe)
        {
            safe = default(POINT);
            if (!Active) return false;

            int target = MonitorAt(x, y);
            if (target < 0 || !Locked[target]) return false;

            int from = MonitorAt(fromX, fromY);
            if (from == target) return false;
            if (from < 0) from = NearestUnlocked(x, y);
            if (from < 0) return false;

            safe = Clamp(Rects[from], x, y);
            return true;
        }

        public static long DistSq(RECT r, int x, int y)
        {
            long dx = x < r.Left ? r.Left - x : x >= r.Right ? x - (r.Right - 1) : 0;
            long dy = y < r.Top ? r.Top - y : y >= r.Bottom ? y - (r.Bottom - 1) : 0;
            return dx * dx + dy * dy;
        }

        public static POINT Clamp(RECT r, int x, int y)
        {
            int cx = x < r.Left ? r.Left : x > r.Right - 1 ? r.Right - 1 : x;
            int cy = y < r.Top ? r.Top : y > r.Bottom - 1 ? r.Bottom - 1 : y;
            return new POINT(cx, cy);
        }
    }
}
