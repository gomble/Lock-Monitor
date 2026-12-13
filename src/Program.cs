using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace LockMonitor
{
    internal static class Program
    {
        private const string MutexName = @"Local\LockMonitor.SingleInstance";

        /// <summary>Sorgt dafür, dass Lock Monitor nur einmal läuft; vor dem Neustart nach einem Update freigegeben.</summary>
        private static Mutex _singleInstance;

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Any(a => a.Equals("--list", StringComparison.OrdinalIgnoreCase)))
                return ListMonitors();

            // nach einem Update: warten, bis die alte Version beendet ist
            int oldPid = AfterUpdatePid(args);
            if (oldPid > 0) WaitForExit(oldPid);

            if (!AcquireSingleInstance(wait: oldPid > 0))
            {
                MessageBox.Show("Lock Monitor läuft bereits – das Symbol befindet sich im Infobereich der Taskleiste.",
                    "Lock Monitor", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => Log.Error(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error(e.ExceptionObject as Exception);

                using (var app = new TrayApp(justUpdated: oldPid > 0))
                    Application.Run(app);
            }
            finally
            {
                ReleaseSingleInstance();
            }
            return 0;
        }

        internal static bool AcquireSingleInstance(bool wait)
        {
            var mutex = new Mutex(true, MutexName, out bool createdNew);
            bool owned = createdNew;
            if (!owned && wait)
            {
                try
                {
                    owned = mutex.WaitOne(TimeSpan.FromSeconds(10));
                }
                catch (AbandonedMutexException)
                {
                    owned = true; // die alte Version wurde beendet, ohne freizugeben – gehört jetzt uns
                }
            }
            if (!owned)
            {
                mutex.Dispose();
                return false;
            }
            _singleInstance = mutex;
            return true;
        }

        internal static void ReleaseSingleInstance()
        {
            var mutex = _singleInstance;
            _singleInstance = null;
            if (mutex == null) return;
            try
            {
                mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // gehörte diesem Thread nicht
            }
            mutex.Dispose();
        }

        private static int AfterUpdatePid(string[] args)
        {
            int i = Array.FindIndex(args, a => a.Equals("--after-update", StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int pid) ? pid : 0;
        }

        private static void WaitForExit(int pid)
        {
            try
            {
                using (var old = Process.GetProcessById(pid))
                    old.WaitForExit(10000);
            }
            catch (ArgumentException)
            {
                // schon beendet
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }

        /// <summary>LockMonitor.exe --list : zeigt die erkannten Monitore (physische Pixel) in der Konsole.</summary>
        private static int ListMonitors()
        {
            Native.AttachConsole(Native.ATTACH_PARENT_PROCESS);
            Console.WriteLine();
            var targets = DisplayConfig.GetTargets();
            foreach (var m in MonitorEnumerator.Enumerate())
            {
                var b = m.Bounds;
                Console.WriteLine($"{m.Number}: {m.Name}  {m.DeviceName}  X={b.Left} Y={b.Top}  {b.Width}x{b.Height}  DPI={m.Dpi}{(m.Primary ? "  (Hauptbildschirm)" : "")}");
                Console.WriteLine($"   Key: {m.Key}");
            }
            foreach (var t in targets.Where(t => !t.Active))
            {
                Console.WriteLine($"-: {t.Name}  (ausgeschaltet)");
                Console.WriteLine($"   Key: {t.Key}");
            }
            return 0;
        }
    }
}
