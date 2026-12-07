using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LockMonitor
{
    /// <summary>Einstellungen in %APPDATA%\LockMonitor\settings.ini (einfaches key=value-Format).</summary>
    internal sealed class Settings
    {
        public HoldKey HoldKey = HoldKey.Default;
        public readonly HashSet<string> LockedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IsNew { get; private set; }

        public static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LockMonitor");

        private static string FilePath => Path.Combine(Folder, "settings.ini");

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath))
                {
                    s.IsNew = true;
                    return s;
                }

                foreach (var raw in File.ReadAllLines(FilePath))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    var key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    var value = line.Substring(eq + 1).Trim();
                    switch (key)
                    {
                        case "hold_key":
                            s.HoldKey = HoldKey.Find(value) ?? HoldKey.Default;
                            break;
                        case "locked":
                            if (value.Length > 0) s.LockedKeys.Add(value);
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var sb = new StringBuilder();
                sb.AppendLine("# Lock Monitor - Einstellungen");
                sb.AppendLine("# Freigabe-Taste: " + string.Join(", ", HoldKey.All.Select(k => k.Id)));
                sb.AppendLine("hold_key=" + HoldKey.Id);
                sb.AppendLine("# Gesperrte Monitore (Geräte-Pfad, siehe LockMonitor.exe --list)");
                foreach (var k in LockedKeys)
                    sb.AppendLine("locked=" + k);

                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(FilePath))
                    File.Replace(tmp, FilePath, null);
                else
                    File.Move(tmp, FilePath);
                IsNew = false;
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }
    }

    /// <summary>
    /// Taste(n), die gedrückt gehalten werden, um einen gesperrten Monitor zu betreten.
    /// Bewusst nur Modifier: die Taste wird nicht abgefangen, ein gehaltener Buchstabe würde ins
    /// aktive Programm tippen. Alt (öffnet beim Loslassen Menüleisten) und Win (öffnet Start) fehlen deshalb.
    /// </summary>
    internal sealed class HoldKey
    {
        private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_RCONTROL = 0xA3;

        public static readonly HoldKey[] All =
        {
            new HoldKey("Ctrl", "Strg", VK_CONTROL),
            new HoldKey("RCtrl", "Strg rechts", VK_RCONTROL),
            new HoldKey("Shift", "Umschalt", VK_SHIFT),
            new HoldKey("CtrlShift", "Strg + Umschalt", VK_CONTROL, VK_SHIFT),
        };

        public static HoldKey Default => All[0];

        public readonly string Id;
        public readonly string Label;
        public readonly int[] VirtualKeys;

        private HoldKey(string id, string label, params int[] virtualKeys)
        {
            Id = id;
            Label = label;
            VirtualKeys = virtualKeys;
        }

        public static HoldKey Find(string id) =>
            All.FirstOrDefault(k => k.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    internal static class Autostart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "LockMonitor";

        private static string Command => "\"" + Application.ExecutablePath + "\"";

        public static bool IsEnabled
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                        return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public static void Set(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(ValueName, Command);
                else key.DeleteValue(ValueName, false);
            }
        }
    }

    internal static class Log
    {
        private static readonly object Gate = new object();

        public static void Error(Exception ex) => Write("FEHLER " + ex);

        public static void Info(string message) => Write("INFO   " + message);

        private static void Write(string text)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Settings.Folder);
                    File.AppendAllText(Path.Combine(Settings.Folder, "lockmonitor.log"),
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
                }
            }
            catch
            {
                // Logging darf nie selbst zum Problem werden
            }
        }
    }
}
