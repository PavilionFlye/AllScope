using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using DropScope.Core;

namespace DropScope.Platform
{
    /// <summary>
    /// Runs a fix in a normal, visible Windows PowerShell window. It closes by itself a few seconds after the fix
    /// finishes (press a key to keep it), stays open if the fix stops on an error, and stays open for read-only ones.
    /// Admin fixes go through the standard Windows UAC prompt. No hidden windows, no encoded commands,
    /// no execution-policy changes: the exact text shown in DropScope is what runs.
    /// </summary>
    public static class FixRunner
    {
        public enum Outcome { Started, Cancelled, Failed }

        public static Outcome Run(string title, string[] lines, bool admin, out string error, bool keepOpen = false)
        {
            error = null;
            string cmd = "Write-Host 'AllScope: " + title.Replace("'", "") + "' -ForegroundColor Cyan; " + Fixes.ToCommand(lines);
            if (!keepOpen) cmd = AllScope.ScriptWindow.Wrap(cmd);
            if (cmd.IndexOf('"') >= 0) { error = "Internal error: script contains a double quote."; return Outcome.Failed; }
            string ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(ps)) ps = "powershell.exe";
            var psi = new ProcessStartInfo
            {
                FileName = ps,
                Arguments = "-NoProfile " + (keepOpen ? "-NoExit " : "") + "-Command \"" + cmd + "\"",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Normal
            };
            if (admin) psi.Verb = "runas";
            try { using (Process.Start(psi)) { } return Outcome.Started; }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return Outcome.Cancelled; } // UAC "No"
            catch (Exception ex) { error = ex.Message; return Outcome.Failed; }
        }

        public static void OpenUrl(string url)
        {
            try { AllScope.UserShell.Open(url); } catch { }   // as the signed-in user, not as administrator
        }
    }
}
