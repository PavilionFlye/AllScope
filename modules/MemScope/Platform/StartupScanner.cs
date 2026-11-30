using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using MemScope.Core;

namespace MemScope.Platform
{
    /// <summary>
    /// Lists the same startup entries Task Manager's Startup tab shows (Run keys + Startup folders) and their
    /// enabled/disabled state from Explorer's StartupApproved keys. Enabling/disabling only flips that
    /// StartupApproved flag, exactly like Task Manager; the Run entries themselves are never touched.
    /// </summary>
    public static class StartupScanner
    {
        private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string ApprovedBase = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        public static List<StartupItem> Scan()
        {
            var list = new List<StartupItem>();
            if (MemMonitor.IsMono) return list;
            ScanRun(list, RegistryHive.CurrentUser, RegistryView.Default, "HKCU Run", "HKCU\\" + ApprovedBase + "Run", false);
            ScanRun(list, RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM Run", "HKLM\\" + ApprovedBase + "Run", true);
            ScanRun(list, RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM Run (32-bit)", "HKLM\\" + ApprovedBase + "Run32", true);
            ScanFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Startup folder (you)", "HKCU\\" + ApprovedBase + "StartupFolder", false);
            ScanFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Startup folder (all users)", "HKLM\\" + ApprovedBase + "StartupFolder", true);
            return list;
        }

        private static void ScanRun(List<StartupItem> list, RegistryHive hive, RegistryView view, string source, string approved, bool admin)
        {
            try
            {
                using (var b = RegistryKey.OpenBaseKey(hive, view))
                using (var k = b.OpenSubKey(RunPath))
                {
                    if (k == null) return;
                    foreach (var n in k.GetValueNames())
                    {
                        if (string.IsNullOrEmpty(n)) continue;
                        string cmd = Convert.ToString(k.GetValue(n) ?? "");
                        var it = new StartupItem { Name = n, Command = cmd, ExePath = ExeFromCommand(cmd), Source = source, ApprovedKey = approved, NeedsAdmin = admin };
                        it.Enabled = IsEnabled(approved, n);
                        list.Add(it);
                    }
                }
            }
            catch { }
        }

        private static void ScanFolder(List<StartupItem> list, string folder, string source, string approved, bool admin)
        {
            try
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
                foreach (var f in Directory.GetFiles(folder))
                {
                    string fn = Path.GetFileName(f);
                    if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = f;
                    if (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) target = ResolveShortcut(f) ?? f;
                    var it = new StartupItem
                    {
                        Name = Path.GetFileNameWithoutExtension(f), Command = f, ExePath = target, Source = source,
                        ApprovedKey = approved + "|" + fn, NeedsAdmin = admin
                    };
                    it.Enabled = IsEnabled(approved, fn);
                    list.Add(it);
                }
            }
            catch { }
        }

        /// <summary>For startup-folder items ApprovedKey is "key|valueName"; for Run items the value name is the item name.</summary>
        public static void SplitApproved(StartupItem it, out string hive, out string subKey, out string valueName)
        {
            string key = it.ApprovedKey, val = it.Name;
            int bar = key.IndexOf('|');
            if (bar >= 0) { val = key.Substring(bar + 1); key = key.Substring(0, bar); }
            hive = key.Substring(0, 4);
            subKey = key.Substring(5);
            valueName = val;
        }

        /// <summary>Whether a startup entry is switched on right now (null if it can't be read).</summary>
        public static bool? IsOn(StartupItem it)
        {
            try
            {
                if (string.IsNullOrEmpty(it.ApprovedKey)) return null;
                string hive, sub, val;
                SplitApproved(it, out hive, out sub, out val);
                return IsEnabled(hive + "\\" + sub, val);
            }
            catch { return null; }
        }

        private static bool IsEnabled(string approved, string valueName)
        {
            try
            {
                string hive = approved.Substring(0, 4), sub = approved.Substring(5);
                using (var b = RegistryKey.OpenBaseKey(hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64))
                using (var k = b.OpenSubKey(sub))
                {
                    var v = k?.GetValue(valueName) as byte[];
                    if (v == null || v.Length == 0) return true;
                    return (v[0] & 1) == 0;   // 02/06 = enabled, 03/07 = disabled
                }
            }
            catch { return true; }
        }

        public static string ExeFromCommand(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return "";
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            if (cmd.StartsWith("\""))
            {
                int e = cmd.IndexOf('"', 1);
                return e > 1 ? cmd.Substring(1, e - 1) : cmd.Trim('"');
            }
            int x = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (x > 0) return cmd.Substring(0, x + 4);
            int sp = cmd.IndexOf(' ');
            return sp > 0 ? cmd.Substring(0, sp) : cmd;
        }

        // ---- .lnk target (IShellLink)
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr fd, int flags);
            // remaining methods not needed
        }

        private static string ResolveShortcut(string lnk)
        {
            object o = null;
            try
            {
                o = new ShellLink();
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Load(lnk, 0);
                var sb = new StringBuilder(1024);
                ((IShellLinkW)o).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                string p = sb.ToString();
                return string.IsNullOrEmpty(p) ? null : p;
            }
            catch { return null; }
            finally { if (o != null) try { Marshal.ReleaseComObject(o); } catch { } }
        }
    }
}
