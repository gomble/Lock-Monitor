using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace LockMonitor
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Any(a => a.Equals("--list", StringComparison.OrdinalIgnoreCase)))
                return ListMonitors();

            using (var mutex = new Mutex(true, @"Local\LockMonitor.SingleInstance", out bool isFirstInstance))
            {
                if (!isFirstInstance)
                {
                    MessageBox.Show("Lock Monitor läuft bereits – das Symbol befindet sich im Infobereich der Taskleiste.",
                        "Lock Monitor", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => Log.Error(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error(e.ExceptionObject as Exception);

                using (var app = new TrayApp())
                    Application.Run(app);

                GC.KeepAlive(mutex);
            }
            return 0;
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
