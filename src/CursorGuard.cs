using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace LockMonitor
{
    /// <summary>
    /// Hält den Mauszeiger von gesperrten Monitoren fern – außer die Freigabe-Taste ist gedrückt.
    /// Wer bereits auf einem gesperrten Monitor ist, darf dort bleiben und ihn jederzeit verlassen.
    ///
    /// 1. Low-Level-Maus-Hook (WH_MOUSE_LL) auf eigenem Thread: Bewegungen in einen gesperrten
    ///    Monitor werden verworfen und der Zeiger an die Kante des aktuellen Monitors gesetzt.
    /// 2. Polling-Absicherung (~alle 10–15 ms): fängt ab, was am Hook vorbeigeht
    ///    (SetCursorPos anderer Programme, Eingaben in Admin-Fenstern, ein von Windows entfernter Hook).
    ///
    /// Beide merken sich die letzte erlaubte Zeigerposition („legit“). Als Punkt statt als Monitor-Index,
    /// damit sie auch nach einer Änderung der Monitor-Anordnung eindeutig bleibt.
    /// </summary>
    internal sealed class CursorGuard : IDisposable
    {
        private const uint WM_REINSTALL = Native.WM_APP + 1;

        private readonly Native.LowLevelMouseProc _proc;
        private readonly ManualResetEvent _hookReady = new ManualResetEvent(false);
        private volatile Layout _layout = Layout.Empty;
        private volatile bool _stopping;
        private Thread _hookThread;
        private Thread _pollThread;
        private uint _hookThreadId;
        private IntPtr _hook;
        private bool _inHook;
        private int _lastHookTick;
        private int _lastReinstallTick;
        private long _legitPos;

        public CursorGuard()
        {
            _proc = HookProc; // Delegate-Referenz halten, sonst sammelt der GC ihn ein
        }

        /// <summary>
        /// Neuer Schnappschuss. Die aktuelle Zeigerposition gilt danach als erlaubt – ein Zeiger, der beim
        /// Sperren schon auf dem Monitor steht, darf also bleiben.
        /// </summary>
        public Layout Layout
        {
            get => _layout;
            set
            {
                if (Native.GetCursorPos(out var p))
                    Interlocked.Exchange(ref _legitPos, Pack(p.X, p.Y));
                _layout = value ?? Layout.Empty;
            }
        }

        public void Start()
        {
            _hookThread = new Thread(HookThreadMain)
            {
                IsBackground = true,
                Name = "LockMonitor.Hook",
                Priority = ThreadPriority.AboveNormal,
            };
            _hookThread.Start();
            _hookReady.WaitOne(3000);

            _pollThread = new Thread(PollThreadMain)
            {
                IsBackground = true,
                Name = "LockMonitor.Poll",
            };
            _pollThread.Start();
        }

        private static long Pack(int x, int y) => ((long)x << 32) | (uint)y;

        private static void Unpack(long v, out int x, out int y)
        {
            x = (int)(v >> 32);
            y = (int)v;
        }

        /// <summary>Sind alle Freigabe-Tasten gerade gedrückt? (Taste wird nur gelesen, nie abgefangen.)</summary>
        private static bool HoldKeyDown(Layout layout)
        {
            var keys = layout.HoldKeys;
            if (keys.Length == 0) return false;
            for (int i = 0; i < keys.Length; i++)
            {
                if ((Native.GetAsyncKeyState(keys[i]) & 0x8000) == 0)
                    return false;
            }
            return true;
        }

        private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && !_inHook && wParam.ToInt64() == Native.WM_MOUSEMOVE)
                {
                    _lastHookTick = Environment.TickCount;
                    var layout = _layout;
                    if (layout.Active && Native.GetCursorPos(out var cur))
                    {
                        // MSLLHOOKSTRUCT.pt liegt am Anfang der Struktur
                        int x = Marshal.ReadInt32(lParam, 0);
                        int y = Marshal.ReadInt32(lParam, 4);

                        // 1) Steht der Zeiger schon unerlaubt auf einem gesperrten Monitor (z.B. weil Windows ihn
                        //    über eine Lücke gesprungen hat oder ein Programm ihn gesetzt hat)? -> zurück.
                        Unpack(Interlocked.Read(ref _legitPos), out int lx, out int ly);
                        if (layout.TryRedirect(cur.X, cur.Y, lx, ly, out var back) && !HoldKeyDown(layout))
                        {
                            MoveCursor(back.X, back.Y);
                            return (IntPtr)1;
                        }

                        // 2) Würde diese Bewegung auf einem anderen, gesperrten Monitor landen? Auch über eine
                        //    Lücke hinweg (Windows: „Einfache Cursorbewegung zwischen Anzeigen“).
                        int curMon = layout.MonitorAt(cur.X, cur.Y);
                        int landing = layout.Landing(x, y, curMon);
                        bool entersLocked = landing >= 0 && landing != curMon && layout.Locked[landing];
                        if (entersLocked && !HoldKeyDown(layout))
                        {
                            var safe = Layout.Clamp(layout.Rects[curMon], x, y);
                            if (safe.X != cur.X || safe.Y != cur.Y)
                                MoveCursor(safe.X, safe.Y);
                            return (IntPtr)1; // Bewegung verwerfen
                        }

                        // Erlaubt: neue erlaubte Position merken (immer ein Punkt innerhalb eines Monitors)
                        POINT legit;
                        if (layout.Containing(x, y) >= 0)
                            legit = new POINT(x, y);
                        else if (entersLocked)
                            legit = Layout.Clamp(layout.Rects[landing], x, y); // mit Taste über die Lücke
                        else
                            legit = Layout.Clamp(layout.Rects[curMon], x, y);
                        Interlocked.Exchange(ref _legitPos, Pack(legit.X, legit.Y));
                    }
                }
            }
            catch
            {
                // Im Hook niemals eine Exception nach außen lassen
            }
            return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        private void MoveCursor(int x, int y)
        {
            _inHook = true;
            try { Native.SetCursorPos(x, y); }
            finally { _inHook = false; }
        }

        private void HookThreadMain()
        {
            // Nachrichtenwarteschlange anlegen, damit PostThreadMessage funktioniert
            Native.PeekMessage(out _, IntPtr.Zero, 0, 0, Native.PM_NOREMOVE);
            _hookThreadId = Native.GetCurrentThreadId();
            InstallHook();
            _hookReady.Set();

            while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WM_REINSTALL)
                {
                    UninstallHook();
                    InstallHook();
                }
            }
            UninstallHook();
        }

        private void InstallHook()
        {
            _hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _proc, Native.GetModuleHandle(null), 0);
            _lastHookTick = Environment.TickCount;
            if (_hook == IntPtr.Zero)
                Log.Info("SetWindowsHookEx fehlgeschlagen, Fehler " + Marshal.GetLastWin32Error() + " – nur Polling aktiv.");
        }

        private void UninstallHook()
        {
            if (_hook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }

        private void PollThreadMain()
        {
            Native.GetCursorPos(out var last);
            while (!_stopping)
            {
                Thread.Sleep(10);

                // erlaubte Position VOR GetCursorPos lesen; siehe CompareExchange unten
                long legit = Interlocked.Read(ref _legitPos);
                if (!Native.GetCursorPos(out var p))
                    continue; // z.B. gesperrter Bildschirm / sicherer Desktop

                bool moved = p.X != last.X || p.Y != last.Y;
                last = p;

                var layout = _layout;
                if (layout.Active)
                {
                    Unpack(legit, out int lx, out int ly);
                    if (layout.TryRedirect(p.X, p.Y, lx, ly, out var safe) && !HoldKeyDown(layout))
                    {
                        // Zeiger ist ohne Freigabe auf einen gesperrten Monitor gelangt -> zurück
                        Native.SetCursorPos(safe.X, safe.Y);
                        last = safe;
                        RequestHookReinstall(); // der Hook hat diese Bewegung offenbar nicht gesehen
                        continue;
                    }
                    // Nur übernehmen, wenn der Hook nicht gerade selbst eine neuere Position eingetragen hat
                    Interlocked.CompareExchange(ref _legitPos, Pack(p.X, p.Y), legit);
                }

                // Zeiger bewegt sich, aber der Hook meldet sich nicht mehr -> Windows hat ihn evtl. entfernt
                if (moved && unchecked(Environment.TickCount - _lastHookTick) > 2000)
                    RequestHookReinstall();
            }
        }

        private void RequestHookReinstall()
        {
            int now = Environment.TickCount;
            if (_hookThreadId == 0 || unchecked(now - _lastReinstallTick) < 10000)
                return;
            _lastReinstallTick = now;
            Native.PostThreadMessage(_hookThreadId, WM_REINSTALL, IntPtr.Zero, IntPtr.Zero);
        }

        public void Dispose()
        {
            _stopping = true;
            _layout = Layout.Empty;
            if (_hookThreadId != 0)
                Native.PostThreadMessage(_hookThreadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _hookThread?.Join(1000);
            _pollThread?.Join(500);
            _hookReady.Dispose();
        }
    }
}
