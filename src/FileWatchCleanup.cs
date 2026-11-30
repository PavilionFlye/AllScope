using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllScope
{
    // File watch was an optional add-on in 1.8 and 1.9 and has been taken out. If it was ever turned on, it left
    // two things behind on purpose (so it kept working between runs): audit entries on the files it watched, and
    // Windows' "File System" audit setting switched on. AllScope puts both back once, using the list of exactly
    // which files it changed that it saved at the time.
    internal sealed partial class MainForm
    {
        const string FileSystemAuditGuid = "{0CCE921D-69AE-11D9-BED3-505054503030}";

        void UndoFileWatch()
        {
            bool leftovers = _settings.FileWatchOn || _settings.FileWatchArmed.Count > 0 || _settings.FileWatchPrev != null;
            string dll = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath) ?? ".", "AllScope.FileWatch.dll");
            bool dllThere = false;
            try { dllThere = File.Exists(dll); } catch { }
            if (_demo || (!leftovers && !dllThere)) return;
            var armed = _settings.FileWatchArmed.ToList();
            string prev = _settings.FileWatchPrev;
            Task.Run(() =>
            {
                int undone = 0;
                foreach (var a in armed)
                {
                    if (a.Length < 3) continue;
                    if (RemoveAuditEntry(a.Substring(2), a.StartsWith("D|"))) undone++;
                }
                if (prev != null)
                {
                    bool s = prev.IndexOf("Success", StringComparison.OrdinalIgnoreCase) >= 0, f = prev.IndexOf("Failure", StringComparison.OrdinalIgnoreCase) >= 0;
                    AllScope.Shell.Run("auditpol.exe", "/set /subcategory:" + FileSystemAuditGuid + " /success:" + (s ? "enable" : "disable") + " /failure:" + (f ? "enable" : "disable"));
                }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _settings.FileWatchOn = false; _settings.FileWatchArmed.Clear(); _settings.FileWatchPrev = null; _settings.Save();
                        string text = "File watch has been taken out of AllScope." +
                            (leftovers ? " The audit entries it added to " + undone + (undone == 1 ? " file were" : " files were") + " removed" + (prev != null ? " and Windows' audit setting is back to how it was." : ".") : "") +
                            (dllThere ? " You can delete AllScope.FileWatch.dll from AllScope's folder." : "");
                        _feed.Add(new FeedItem { IsInfo = true, Text = text });
                        if (leftovers) _changes.Add(new ChangeEntry { Kind = "info", Title = "File watch removed", Detail = text, When = DateTime.Now });
                        Log.Write(text);
                    }));
                }
                catch { }
            });
        }

        /// <summary>Takes off the "audit reads by Everyone" entry File watch added (nothing else on the file is touched).</summary>
        static bool RemoveAuditEntry(string path, bool folder)
        {
            try
            {
                var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
                if (folder && Directory.Exists(path))
                {
                    var sec = Directory.GetAccessControl(path, AccessControlSections.Audit);
                    sec.RemoveAuditRuleSpecific(new FileSystemAuditRule(everyone, FileSystemRights.ReadData, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AuditFlags.Success));
                    Directory.SetAccessControl(path, sec);
                    return true;
                }
                if (!folder && File.Exists(path))
                {
                    var sec = File.GetAccessControl(path, AccessControlSections.Audit);
                    sec.RemoveAuditRuleSpecific(new FileSystemAuditRule(everyone, FileSystemRights.ReadData, AuditFlags.Success));
                    File.SetAccessControl(path, sec);
                    return true;
                }
            }
            catch (Exception ex) { Log.Write("File watch undo " + path + ": " + ex.Message); }
            return false;
        }

        /// <summary>"C:\...\Steam.exe" -> "steam".</summary>
        internal static string ExeName(string path)
        {
            string n = path ?? "";
            int i = Math.Max(n.LastIndexOf('\\'), n.LastIndexOf('/'));
            if (i >= 0) n = n.Substring(i + 1);
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            return n.Trim().ToLowerInvariant();
        }
    }
}
