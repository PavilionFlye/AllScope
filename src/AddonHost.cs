using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>What AllScope gives an add-on tab.</summary>
    internal interface IAddonHost
    {
        Form Owner { get; }
        Settings Settings { get; }
        bool Demo { get; }
        void SetTag(string text, Color color);
        void Notify(string title, string text);
        void OpenUrl(string url);
    }

    /// <summary>An add-on's tab: its view, a refresh when it's shown, and a clean stop when AllScope closes.</summary>
    internal interface IAddonTab
    {
        Control View { get; }
        void Refresh();
        void Shutdown();
    }

    internal sealed partial class MainForm : IAddonHost
    {
        public const string FileWatchDll = "AllScope.FileWatch.dll";
        Control _fwView;
        IAddonTab _fwAddon;
        ChangeList _fwStub;

        Form IAddonHost.Owner { get { return this; } }
        Settings IAddonHost.Settings { get { return _settings; } }
        bool IAddonHost.Demo { get { return _demo; } }
        void IAddonHost.SetTag(string text, Color color) { _tabs.SetTag(TabStrip.FileWatch, text, color, Color.Empty); }
        void IAddonHost.Notify(string title, string text) { try { _tray?.ShowBalloonTip(8000, title, text, ToolTipIcon.Warning); } catch { } }
        void IAddonHost.OpenUrl(string url) { Shell(url); }

        /// <summary>
        /// File watch is an optional add-on (AllScope.FileWatch.dll next to AllScope.exe). It stays out of the main
        /// program on purpose: to watch password and login files it has to carry a list of where they are, and
        /// antivirus (rightly) flags any program that does as a possible password stealer.
        /// </summary>
        void BuildFileWatchTab()
        {
            string dll = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath) ?? ".", FileWatchDll);
            string err = null;
            if (File.Exists(dll))
            {
                try
                {
                    var asm = Assembly.UnsafeLoadFrom(dll);   // "Unsafe" only means: also when Windows marked the file as downloaded
                    var type = asm.GetType("AllScope.FileWatchModule", true);
                    _fwAddon = (IAddonTab)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { this }, null);
                    _fwView = _fwAddon.View;
                    _fwView.Dock = DockStyle.Fill; _fwView.Visible = false;
                    return;
                }
                catch (Exception ex) { err = (ex.InnerException ?? ex).Message; _fwAddon = null; }
            }
            // not installed (or it didn't load): explain what it is and how to add it
            var card = new Card("FILE WATCH") { Dock = DockStyle.Fill };
            card.SetSubtitle("Optional add-on: tells you when an unexpected program reads your browser passwords, logins or wallets");
            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(Theme.S(10), Theme.S(6), Theme.S(6), Theme.S(4)) };
            _fwStub = new ChangeList { Dock = DockStyle.Fill };
            body.Controls.Add(_fwStub);
            card.Controls.Add(body);
            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Visible = false };
            host.Controls.Add(card);
            _fwView = host;
            var items = new List<ChangeItem>
            {
                ChangeItem.Header(err == null ? "FILE WATCH IS AN OPTIONAL ADD-ON" : "THE FILE WATCH ADD-ON DIDN'T LOAD", err ?? "It isn't installed, so AllScope.exe stays clean for antivirus.", 0),
                ChangeItem.Note("What it does: info-stealing malware (fake cheats, cracked installers, \"free skins\") goes straight for your browsers' saved passwords and cookies, chat and game logins, and crypto wallets. File watch asks Windows to note every read of those files and tells you when a program that doesn't own them reads one.", 0),
                ChangeItem.Note("Why it's separate: to watch those files it has to carry a list of where they are, and antivirus flags any program carrying that list as \"password-stealing spyware\", even one that only watches. Keeping it in its own file means AllScope.exe isn't flagged for everyone else.", 0),
                ChangeItem.Note("To add it: get the separate \"AllScope File watch add-on\" download, copy " + FileWatchDll + " next to AllScope.exe and restart AllScope. Microsoft Defender will probably flag it: if you want it, restore it from Windows Security > Protection history (or exclude the AllScope folder), and report it at microsoft.com/wdsi/filesubmission as \"incorrectly detected\".", 0),
            };
            _fwStub.SetItems(items);
        }

        void RefreshFileWatchView()
        {
            if (_fwAddon != null) _fwAddon.Refresh();
            else _tabs?.SetTag(TabStrip.FileWatch, "add-on", Theme.TextFaint, Color.Empty);
        }
        void StopFwWatcher() { try { _fwAddon?.Shutdown(); } catch { } }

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
