using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace LockMonitor
{
    /// <summary>Ein angeschlossener Monitor laut Windows-Anzeigekonfiguration, auch wenn er ausgeschaltet ist.</summary>
    internal sealed class DisplayTarget
    {
        /// <summary>Geräte-Pfad des Monitors, derselbe Wert wie <see cref="MonitorDesc.Key"/>.</summary>
        public string Key;
        /// <summary>Anzeigename aus den EDID-Daten, z.B. „DELL U2723QE“.</summary>
        public string Name;
        /// <summary>Teil des Desktops (eingeschaltet).</summary>
        public bool Active;
        public RECT Bounds;
        public bool Primary;
    }

    /// <summary>Lage eines ausgeschalteten Monitors, damit er an derselben Stelle wieder erscheint.</summary>
    internal sealed class OffEntry
    {
        public string Key;
        public int X, Y, Width, Height;
        /// <summary>Bildwiederholrate als Bruch (0/0 = unbekannt), sonst wählt Windows z.B. 60 statt 120 Hz.</summary>
        public uint RefreshNumerator, RefreshDenominator;
        public uint Rotation, Scaling, ScanLineOrdering;
    }

    /// <summary>
    /// Monitore aus- und einschalten über die Windows-Anzeigekonfiguration (CCD-API). „Aus“ heißt: der Monitor
    /// wird vom Desktop getrennt wie mit „Diese Anzeige trennen“ in den Windows-Einstellungen. Für Windows ist
    /// das wie Kabel ziehen; der Monitor bekommt kein Signal mehr und geht in den Standby.
    /// </summary>
    internal static class DisplayConfig
    {
        private const uint QDC_ALL_PATHS = 0x1;
        private const uint QDC_ONLY_ACTIVE_PATHS = 0x2;
        private const uint SDC_TOPOLOGY_SUPPLIED = 0x10;
        private const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x20;
        private const uint SDC_ALLOW_PATH_ORDER_CHANGES = 0x2000;
        private const uint SCANLINE_PROGRESSIVE = 1;
        private const uint SDC_VALIDATE = 0x40;
        private const uint SDC_APPLY = 0x80;
        private const uint SDC_SAVE_TO_DATABASE = 0x200;
        private const uint SDC_ALLOW_CHANGES = 0x400;
        private const uint PATH_ACTIVE = 0x1;
        private const uint IDX_INVALID = 0xFFFFFFFF;
        private const uint MODE_SOURCE = 1;
        private const uint GET_TARGET_NAME = 2;
        private const uint PIXELFORMAT_32BPP = 4;
        private const uint ROTATION_IDENTITY = 1;
        private const uint SCALING_PREFERRED = 128;
        private const int ERROR_INSUFFICIENT_BUFFER = 122;

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint Low;
            public int High;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathSource
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathTarget
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;
            public uint outputTechnology;
            public uint rotation;
            public uint scaling;
            public uint refreshNumerator;
            public uint refreshDenominator;
            public uint scanLineOrdering;
            public int targetAvailable;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathInfo
        {
            public PathSource source;
            public PathTarget target;
            public uint flags;
        }

        /// <summary>DISPLAYCONFIG_MODE_INFO (64 Byte). Die Felder ab Offset 16 gelten nur für Quellmodi.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 64)]
        private struct ModeInfo
        {
            [FieldOffset(0)] public uint infoType;
            [FieldOffset(4)] public uint id;
            [FieldOffset(8)] public LUID adapterId;
            [FieldOffset(16)] public uint width;
            [FieldOffset(20)] public uint height;
            [FieldOffset(24)] public uint pixelFormat;
            [FieldOffset(28)] public int x;
            [FieldOffset(32)] public int y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TargetDeviceName
        {
            public uint type;
            public uint size;
            public LUID adapterId;
            public uint id;
            public uint flags;
            public uint outputTechnology;
            public ushort edidManufactureId;
            public ushort edidProductCodeId;
            public uint connectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string monitorFriendlyDeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string monitorDevicePath;
        }

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PathInfo[] paths,
            ref uint numModes, [Out] ModeInfo[] modes, IntPtr topologyId);

        [DllImport("user32.dll")]
        private static extern int SetDisplayConfig(uint numPaths, [In] PathInfo[] paths, uint numModes,
            [In] ModeInfo[] modes, uint flags);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref TargetDeviceName request);

        // ---------------------------------------------------------------- Abfragen

        /// <summary>Alle angeschlossenen Monitore, eingeschaltete und ausgeschaltete.</summary>
        public static List<DisplayTarget> GetTargets()
        {
            var result = new List<DisplayTarget>();
            if (!Query(QDC_ALL_PATHS, out var paths, out var modes)) return result;

            var names = new NameCache();
            var byKey = new Dictionary<string, DisplayTarget>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in paths)
            {
                if (p.target.targetAvailable == 0) continue;
                var name = names.Get(p.target);
                if (string.IsNullOrEmpty(name.monitorDevicePath)) continue;

                if (!byKey.TryGetValue(name.monitorDevicePath, out var t))
                {
                    t = new DisplayTarget { Key = name.monitorDevicePath, Name = FriendlyName(name) };
                    byKey.Add(t.Key, t);
                    result.Add(t);
                }

                if ((p.flags & PATH_ACTIVE) != 0 && TryGetSourceMode(p, modes, out var src))
                {
                    t.Active = true;
                    t.Bounds = ToRect(src);
                    t.Primary = src.x == 0 && src.y == 0;
                }
            }
            return result;
        }

        // ---------------------------------------------------------------- Aus- und Einschalten

        /// <summary>
        /// Trennt den Monitor vom Desktop. <paramref name="apply"/> = false prüft nur, ob Windows die
        /// Änderung annehmen würde. <paramref name="entry"/> enthält die bisherige Lage zum Wiedereinschalten.
        /// </summary>
        public static bool TurnOff(string key, bool apply, out OffEntry entry, out string error)
        {
            entry = null;
            if (!Query(QDC_ONLY_ACTIVE_PATHS, out var paths, out var modes))
            {
                error = "Die Anzeigekonfiguration konnte nicht gelesen werden.";
                return false;
            }

            var names = new NameCache();
            int idx = Array.FindIndex(paths, p => names.Matches(p.target, key));
            if (idx < 0)
            {
                error = "Der Monitor ist bereits ausgeschaltet.";
                return false;
            }
            if (paths.Length <= 1)
            {
                error = "Der letzte eingeschaltete Monitor kann nicht ausgeschaltet werden.";
                return false;
            }

            var path = paths[idx];
            if (!TryGetSourceMode(path, modes, out var src))
            {
                error = "Die Lage des Monitors konnte nicht ermittelt werden.";
                return false;
            }
            var remaining = paths.Where((p, i) => i != idx).ToArray();
            bool sharesSource = remaining.Any(p => SameSource(p.source, path.source));
            if (!sharesSource && src.x == 0 && src.y == 0)
            {
                error = "Der Hauptbildschirm kann nicht ausgeschaltet werden. Zuerst in den Windows-Anzeigeeinstellungen "
                        + "einen anderen Monitor zum Hauptbildschirm machen.";
                return false;
            }

            var newModes = Compact(remaining, modes);
            uint flags = SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES
                         | (apply ? SDC_APPLY | SDC_SAVE_TO_DATABASE : SDC_VALIDATE);
            int rc = SetDisplayConfig((uint)remaining.Length, remaining, (uint)newModes.Length, newModes, flags);
            if (rc != 0)
            {
                error = Rejected(rc);
                return false;
            }

            entry = new OffEntry
            {
                Key = key,
                X = src.x,
                Y = src.y,
                Width = (int)src.width,
                Height = (int)src.height,
                RefreshNumerator = path.target.refreshNumerator,
                RefreshDenominator = path.target.refreshDenominator,
                Rotation = path.target.rotation,
                Scaling = path.target.scaling,
                ScanLineOrdering = path.target.scanLineOrdering,
            };
            error = null;
            return true;
        }

        /// <summary>
        /// Schaltet einen ausgeschalteten Monitor wieder ein, wenn möglich an der gemerkten Stelle
        /// (<paramref name="saved"/>), sonst dort, wo Windows ihn hinsetzt.
        /// </summary>
        public static bool TurnOn(string key, OffEntry saved, bool apply, out string error)
        {
            if (!Query(QDC_ALL_PATHS, out var paths, out var modes))
            {
                error = "Die Anzeigekonfiguration konnte nicht gelesen werden.";
                return false;
            }

            var names = new NameCache();
            var active = paths.Where(p => (p.flags & PATH_ACTIVE) != 0).ToList();
            if (active.Any(p => names.Matches(p.target, key)))
            {
                error = null;
                return true;
            }

            // ein freier Ausgang (Quelle) der Grafikkarte, an der der Monitor hängt
            var used = new HashSet<string>(active.Select(p => SourceId(p.source)));
            int idx = Array.FindIndex(paths, p => (p.flags & PATH_ACTIVE) == 0 && p.target.targetAvailable != 0
                                                  && !used.Contains(SourceId(p.source)) && names.Matches(p.target, key));
            if (idx < 0)
            {
                error = "Windows erkennt den Monitor gerade nicht. Ist er im Standby verschwunden, hilft der Ein/Aus-Knopf "
                        + "am Monitor oder „Anzeige erweitern“ in den Windows-Anzeigeeinstellungen.";
                return false;
            }

            var path = paths[idx];
            path.flags = PATH_ACTIVE;
            path.source.modeInfoIdx = IDX_INVALID;
            path.target.modeInfoIdx = IDX_INVALID;
            path.target.rotation = ROTATION_IDENTITY;
            path.target.scaling = SCALING_PREFERRED;
            // ohne Zielmodus nimmt Windows die Bildwiederholrate aus dem Pfad; 0/0 = Windows wählt
            path.target.refreshNumerator = 0;
            path.target.refreshDenominator = 0;
            path.target.scanLineOrdering = 0;
            if (saved != null)
            {
                if (saved.Rotation != 0) path.target.rotation = saved.Rotation;
                if (saved.Scaling != 0) path.target.scaling = saved.Scaling;
                if (saved.RefreshNumerator != 0 && saved.RefreshDenominator != 0)
                {
                    path.target.refreshNumerator = saved.RefreshNumerator;
                    path.target.refreshDenominator = saved.RefreshDenominator;
                    path.target.scanLineOrdering = saved.ScanLineOrdering != 0 ? saved.ScanLineOrdering : SCANLINE_PROGRESSIVE;
                }
            }

            uint baseFlags = SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES;
            uint applyFlags = apply ? SDC_APPLY | SDC_SAVE_TO_DATABASE : SDC_VALIDATE;

            // 1. Versuch: gemerkte Auflösung und Position (Quellmodus vorgeben, Zielmodus wählt Windows)
            if (saved != null && saved.Width > 0 && saved.Height > 0 && !Overlaps(saved, active, modes))
            {
                var withMode = path;
                withMode.source.modeInfoIdx = (uint)modes.Length;
                var modes1 = modes.Concat(new[]
                {
                    new ModeInfo
                    {
                        infoType = MODE_SOURCE,
                        id = path.source.id,
                        adapterId = path.source.adapterId,
                        width = (uint)saved.Width,
                        height = (uint)saved.Height,
                        pixelFormat = PIXELFORMAT_32BPP,
                        x = saved.X,
                        y = saved.Y,
                    },
                }).ToArray();
                var paths1 = active.Concat(new[] { withMode }).ToArray();

                int check = SetDisplayConfig((uint)paths1.Length, paths1, (uint)modes1.Length, modes1, baseFlags | SDC_VALIDATE);
                if (check == 0)
                {
                    int rc1 = apply
                        ? SetDisplayConfig((uint)paths1.Length, paths1, (uint)modes1.Length, modes1, baseFlags | applyFlags)
                        : 0;
                    if (rc1 == 0)
                    {
                        error = null;
                        return true;
                    }
                    Log.Info($"Einschalten an gemerkter Stelle abgelehnt ({rc1}), Windows wählt die Position");
                }
                else
                {
                    Log.Info($"Gemerkte Stelle nicht gültig ({check}), Windows wählt die Position");
                }
            }

            // 2. Versuch ohne gemerkte Lage (z.B. in den Windows-Einstellungen ausgeschaltet): die letzte Einstellung
            // aus der Windows-Datenbank für genau diese Monitore, wie beim Wiederanstecken
            if (saved == null)
            {
                var topology = active.Concat(new[] { path }).ToArray();
                for (int i = 0; i < topology.Length; i++)
                {
                    topology[i].source.modeInfoIdx = IDX_INVALID;
                    topology[i].target.modeInfoIdx = IDX_INVALID;
                }
                uint dbFlags = SDC_TOPOLOGY_SUPPLIED | SDC_ALLOW_PATH_ORDER_CHANGES;
                int check = SetDisplayConfig((uint)topology.Length, topology, 0, null, dbFlags | SDC_VALIDATE);
                if (check == 0)
                {
                    int rc = apply ? SetDisplayConfig((uint)topology.Length, topology, 0, null, dbFlags | SDC_APPLY) : 0;
                    if (rc == 0)
                    {
                        error = null;
                        return true;
                    }
                    Log.Info($"Einschalten mit gespeicherter Windows-Einstellung abgelehnt ({rc}), Windows wählt");
                }
                else
                {
                    Log.Info($"Keine gespeicherte Windows-Einstellung für diese Monitore ({check}), Windows wählt");
                }
            }

            // 3. Versuch: Windows wählt Auflösung und Position
            var paths2 = active.Concat(new[] { path }).ToArray();
            int rc2 = SetDisplayConfig((uint)paths2.Length, paths2, (uint)modes.Length, modes, baseFlags | applyFlags);
            if (rc2 != 0)
            {
                error = Rejected(rc2);
                return false;
            }
            error = null;
            return true;
        }

        // ---------------------------------------------------------------- Hilfen

        private static bool Query(uint flags, out PathInfo[] paths, out ModeInfo[] modes)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (GetDisplayConfigBufferSizes(flags, out uint numPaths, out uint numModes) != 0) break;
                paths = new PathInfo[numPaths];
                modes = new ModeInfo[numModes];
                int rc = QueryDisplayConfig(flags, ref numPaths, paths, ref numModes, modes, IntPtr.Zero);
                if (rc == 0)
                {
                    Array.Resize(ref paths, (int)numPaths);
                    Array.Resize(ref modes, (int)numModes);
                    return true;
                }
                if (rc != ERROR_INSUFFICIENT_BUFFER) break; // sonst hat sich die Konfiguration dazwischen geändert
            }
            paths = null;
            modes = null;
            return false;
        }

        private static bool TryGetSourceMode(PathInfo p, ModeInfo[] modes, out ModeInfo src)
        {
            uint i = p.source.modeInfoIdx;
            if (i < modes.Length && modes[i].infoType == MODE_SOURCE)
            {
                src = modes[i];
                return true;
            }
            src = default(ModeInfo);
            return false;
        }

        /// <summary>Übernimmt nur die Modi, die von <paramref name="paths"/> noch benutzt werden, und passt die Indizes an.</summary>
        private static ModeInfo[] Compact(PathInfo[] paths, ModeInfo[] modes)
        {
            var result = new List<ModeInfo>();
            var map = new Dictionary<uint, uint>();
            uint Remap(uint old)
            {
                if (old == IDX_INVALID || old >= modes.Length) return IDX_INVALID;
                if (!map.TryGetValue(old, out uint idx))
                {
                    idx = (uint)result.Count;
                    result.Add(modes[old]);
                    map.Add(old, idx);
                }
                return idx;
            }

            for (int i = 0; i < paths.Length; i++)
            {
                paths[i].source.modeInfoIdx = Remap(paths[i].source.modeInfoIdx);
                paths[i].target.modeInfoIdx = Remap(paths[i].target.modeInfoIdx);
            }
            return result.ToArray();
        }

        private static bool Overlaps(OffEntry e, List<PathInfo> active, ModeInfo[] modes)
        {
            foreach (var p in active)
            {
                if (!TryGetSourceMode(p, modes, out var m)) continue;
                var r = ToRect(m);
                if (e.X < r.Right && e.X + e.Width > r.Left && e.Y < r.Bottom && e.Y + e.Height > r.Top) return true;
            }
            return false;
        }

        private static RECT ToRect(ModeInfo m) =>
            new RECT { Left = m.x, Top = m.y, Right = m.x + (int)m.width, Bottom = m.y + (int)m.height };

        private static bool SameSource(PathSource a, PathSource b) =>
            a.id == b.id && a.adapterId.Low == b.adapterId.Low && a.adapterId.High == b.adapterId.High;

        private static string SourceId(PathSource s) => $"{s.adapterId.High}:{s.adapterId.Low}:{s.id}";

        private static string FriendlyName(TargetDeviceName n)
        {
            if (!string.IsNullOrWhiteSpace(n.monitorFriendlyDeviceName)) return n.monitorFriendlyDeviceName.Trim();
            // LVDS, eingebettetes DisplayPort/UDI, intern: das Notebook-Display
            if (n.outputTechnology == 6 || n.outputTechnology == 11 || n.outputTechnology == 13
                || n.outputTechnology == 0x80000000)
                return "Integrierter Bildschirm";
            return ModelFromKey(n.monitorDevicePath) ?? "Monitor";
        }

        /// <summary>Hersteller-/Modellcode aus dem Geräte-Pfad, z.B. DEL41A8.</summary>
        public static string ModelFromKey(string key)
        {
            var parts = (key ?? "").Split('#');
            return parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null;
        }

        private static string Rejected(int rc)
        {
            switch (rc)
            {
                case 5:
                    return "Windows lässt die Änderung gerade nicht zu (gesperrter Bildschirm oder Remotedesktop?).";
                case 1610:
                    return "Windows kann diese Monitor-Anordnung nicht einstellen.";
                default:
                    return $"Windows hat die Änderung abgelehnt (Fehler {rc}).";
            }
        }

        /// <summary>Monitor-Namen je Grafikkarte und Ausgang, damit jeder nur einmal abgefragt wird.</summary>
        private sealed class NameCache
        {
            private readonly Dictionary<string, TargetDeviceName> _cache = new Dictionary<string, TargetDeviceName>();

            public TargetDeviceName Get(PathTarget t)
            {
                string id = $"{t.adapterId.High}:{t.adapterId.Low}:{t.id}";
                if (_cache.TryGetValue(id, out var name)) return name;

                name = new TargetDeviceName { type = GET_TARGET_NAME, adapterId = t.adapterId, id = t.id };
                name.size = (uint)Marshal.SizeOf(typeof(TargetDeviceName));
                if (DisplayConfigGetDeviceInfo(ref name) != 0)
                {
                    name.monitorDevicePath = null;
                    name.monitorFriendlyDeviceName = null;
                }
                _cache.Add(id, name);
                return name;
            }

            public bool Matches(PathTarget t, string key) =>
                string.Equals(Get(t).monitorDevicePath, key, StringComparison.OrdinalIgnoreCase);
        }
    }
}
