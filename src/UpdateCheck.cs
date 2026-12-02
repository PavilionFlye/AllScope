using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>
    /// Asks GitHub (every few hours) whether a newer AllScope has been released. Nothing else is sent:
    /// it's a plain request for the latest release of the public repository.
    /// </summary>
    internal static class UpdateCheck
    {
        public const string Repo = "PavilionFlye/AllScope";
        public static string RepoUrl { get { return "https://github.com/" + Repo; } }

        public static Version Current { get { return Assembly.GetExecutingAssembly().GetName().Version; } }

        /// <summary>"v1.9.0", "1.9", "AllScope 1.9.2" -> a Version (null if there's none). Pure, for tests.</summary>
        public static Version ParseTag(string tag)
        {
            var m = Regex.Match(tag ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?");
            if (!m.Success) return null;
            int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value);
            int c = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0, d = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0;
            return new Version(a, b, c, d);
        }

        /// <summary>Is <paramref name="latest"/> newer than <paramref name="current"/> (ignoring the 4th part)?</summary>
        public static bool IsNewer(Version latest, Version current)
        {
            if (latest == null || current == null) return false;
            return new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build)) > new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        }

        public sealed class Release
        {
            public Version Version;
            public string Tag, Url, Notes;
            public string ZipUrl, Sha256;   // the AllScope-x.y.z.zip asset and its checksum (from GitHub), for installing it
            public long ZipSize;
        }

        /// <summary>A release from GitHub's API answer (a JSON object). Pure, for tests.</summary>
        public static Release ParseRelease(Dictionary<string, object> o)
        {
            if (o == null) return null;
            Func<Dictionary<string, object>, string, string> str = (d, k) => d.ContainsKey(k) ? d[k] as string : null;
            string tag = str(o, "tag_name");
            var r = new Release { Tag = tag, Version = ParseTag(tag), Url = str(o, "html_url") ?? RepoUrl + "/releases", Notes = str(o, "body") };
            var assets = o.ContainsKey("assets") ? o["assets"] as object[] : null;
            if (assets != null)
                foreach (var a in assets.OfType<Dictionary<string, object>>())
                {
                    string name = str(a, "name");
                    if (name == null || !Regex.IsMatch(name, @"^AllScope-\d+(\.\d+){1,3}\.zip$", RegexOptions.IgnoreCase)) continue;   // not the add-on or source zips
                    r.ZipUrl = str(a, "browser_download_url");
                    try { r.ZipSize = a.ContainsKey("size") ? Convert.ToInt64(a["size"]) : 0; } catch { r.ZipSize = 0; }
                    string dg = str(a, "digest");
                    if (dg != null && dg.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) r.Sha256 = dg.Substring(7).Trim().ToLowerInvariant();
                    break;
                }
            return r;
        }

        /// <summary>How often the automatic check asks GitHub.</summary>
        public const double CheckEveryHours = 4;

        // GitHub's answer last time, so an unchanged answer is a quick "304 Not Modified" (which also doesn't count against its limit)
        static string _etag;
        static Release _last;

        /// <summary>The latest published (non-draft, non-prerelease) release, or null.</summary>
        public static Release Latest(out string error)
        {
            error = null;
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/" + Repo + "/releases/latest");
                req.UserAgent = "AllScope/" + Current;
                req.Accept = "application/vnd.github+json";
                req.Timeout = 10000;
                req.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);   // never an old answer from Windows' cache
                if (_etag != null && _last != null) req.Headers[HttpRequestHeader.IfNoneMatch] = _etag;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream()))
                {
                    var json = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                    var r = ParseRelease(json.DeserializeObject(rd.ReadToEnd()) as Dictionary<string, object>);
                    _etag = resp.Headers[HttpResponseHeader.ETag];
                    _last = r;
                    return r;
                }
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse && ((HttpWebResponse)ex.Response).StatusCode == HttpStatusCode.NotModified && _last != null) { return _last; }
            catch (WebException ex) when (ex.Response is HttpWebResponse && ((HttpWebResponse)ex.Response).StatusCode == HttpStatusCode.NotFound) { return null; }   // no release yet
            catch (WebException ex) when (ex.Response is HttpWebResponse && ((int)((HttpWebResponse)ex.Response).StatusCode == 403 || (int)((HttpWebResponse)ex.Response).StatusCode == 429))
            {
                error = "GitHub is limiting how often it can be asked from this network right now (it allows 60 checks an hour per internet address). Try again in a while.";
                return null;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        /// <summary>A GitHub "new issue" link with AllScope's and Windows' versions and the last errors filled in.</summary>
        public static string IssueUrl(string title, string recentErrors)
        {
            var body = new StringBuilder();
            body.AppendLine("**What happened?**");
            body.AppendLine();
            body.AppendLine("**What did you expect?**");
            body.AppendLine();
            body.AppendLine("**Steps (which tab, what you clicked)**");
            body.AppendLine();
            body.AppendLine("---");
            body.AppendLine("AllScope " + Current + " · " + WindowsVersion() + " · " + (Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit") + " · " + System.Globalization.CultureInfo.CurrentCulture.Name);
            if (!string.IsNullOrWhiteSpace(recentErrors))
            {
                body.AppendLine();
                body.AppendLine("Recent errors from allscope.log:");
                body.AppendLine("```");
                body.AppendLine(recentErrors.Trim());
                body.AppendLine("```");
            }
            string b = body.ToString();
            if (b.Length > 5500) b = b.Substring(0, 5500) + "\n…```";   // links have a length limit
            return RepoUrl + "/issues/new?title=" + Uri.EscapeDataString(title) + "&body=" + Uri.EscapeDataString(b);
        }

        static string WindowsVersion()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    string name = k?.GetValue("ProductName") as string, disp = k?.GetValue("DisplayVersion") as string, build = k?.GetValue("CurrentBuildNumber") as string;
                    int b; if (name != null && int.TryParse(build, out b) && b >= 22000) name = name.Replace("Windows 10", "Windows 11");   // the registry still says 10 on 11
                    if (name != null) return name + (disp != null ? " " + disp : "") + (build != null ? " (build " + build + ")" : "");
                }
            }
            catch { }
            return Environment.OSVersion.VersionString;
        }

        /// <summary>The last few error entries of the log, with the Windows user name taken out of paths.</summary>
        public static string RecentErrors(string logFile, int max)
        {
            try
            {
                if (!File.Exists(logFile)) return null;
                var lines = File.ReadAllLines(logFile);
                var take = lines.Skip(Math.Max(0, lines.Length - 400)).Where(l => l.Length > 0).ToList();
                // keep the tail around the last exceptions
                int last = take.FindLastIndex(l => l.IndexOf("Exception", StringComparison.Ordinal) >= 0 || l.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0);
                if (last < 0) return null;
                var part = take.Skip(Math.Max(0, last - max + 1)).Take(max + 8);
                return Scrub(string.Join("\n", part));
            }
            catch { return null; }
        }

        /// <summary>C:\Users\Kyle\... -> C:\Users\…\... (and the PC's name), so a public issue doesn't carry them.</summary>
        public static string Scrub(string text)
        {
            if (text == null) return null;
            text = Regex.Replace(text, @"(?i)([A-Z]:\\Users\\)[^\\\r\n""]+", "$1…");
            try { if (Environment.MachineName.Length > 2) text = Regex.Replace(text, Regex.Escape(Environment.MachineName), "PC", RegexOptions.IgnoreCase); } catch { }
            try { if (Environment.UserName.Length > 2) text = Regex.Replace(text, @"\b" + Regex.Escape(Environment.UserName) + @"\b", "user", RegexOptions.IgnoreCase); } catch { }
            return text;
        }
    }

    internal sealed partial class MainForm
    {
        UpdateCheck.Release _update;
        Timer _updateTimer;

        void StartUpdateChecks()
        {
            FinishUpdate();
            _header.UpdateButton.Click += (s, e) => UpdateMenu();
            if (_demo)
            {
                if (Program.Arg("--update") != null)
                {
                    _update = new UpdateCheck.Release { Version = new Version(9, 9, 0), Tag = "v9.9.0", Url = UpdateCheck.RepoUrl + "/releases", ZipUrl = UpdateCheck.RepoUrl + "/releases/download/v9.9.0/AllScope-9.9.0.zip", ZipSize = 712781, Sha256 = new string('0', 64),
                        Notes = "A real Settings window, a way to see exactly where AllScope's blocks live in Windows, and a legend for the Connection graph." };
                    ShowUpdate();
                    if (Program.Arg("--update-now") != null) { var ut = new Timer { Interval = 5000 }; ut.Tick += (s, e) => { ut.Stop(); ut.Dispose(); if (Program.Arg("--update-now") == "ask") OfferUpdate(); else InstallUpdate(); }; ut.Start(); }
                }
                return;
            }
            _updateTimer = new Timer { Interval = 30 * 1000 };   // first look 30 s after start, then hourly (it only asks GitHub every few hours)
            _updateTimer.Tick += (s, e) => { _updateTimer.Interval = 60 * 60 * 1000; CheckForUpdate(false); };
            _updateTimer.Start();
        }

        void CheckForUpdate(bool manual)
        {
            if (!manual && (!_settings.UpdateChecks || (DateTime.UtcNow - new DateTime(_settings.LastUpdateCheck, DateTimeKind.Utc)).TotalHours < UpdateCheck.CheckEveryHours)) return;
            _settings.LastUpdateCheck = DateTime.UtcNow.Ticks; _settings.Save();
            Task.Run(() =>
            {
                string err; var r = UpdateCheck.Latest(out err);
                if (err != null) Log.Write("Update check: " + err);
                else Log.Write("Update check: latest is " + (r == null ? "(none)" : r.Tag + (SelfUpdate.CanInstall(r) ? "" : " (can't be installed automatically: " + (r.ZipUrl == null ? "no AllScope zip" : r.Sha256 == null ? "no checksum" : "not from " + UpdateCheck.Repo) + ")")) + ", this is " + UpdateCheck.Current.ToString(3));
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        bool newer = r != null && UpdateCheck.IsNewer(r.Version, UpdateCheck.Current);
                        if (newer && (manual || r.Tag != _settings.SkipVersion)) { _update = r; ShowUpdate(); }
                        if (!manual) return;
                        if (newer) { OfferUpdate(); return; }
                        if (err != null) DarkDialog.Info(this, "Couldn't check for updates", err);
                        else if (!newer)
                        {
                            string mine = UpdateCheck.Current.ToString(3);
                            // a copy that hasn't been published yet (given out ahead of its GitHub release)
                            if (r != null && UpdateCheck.IsNewer(UpdateCheck.Current, r.Version))
                                DarkDialog.Info(this, "You're ahead of the releases", "You have AllScope " + mine + ". The newest version published on GitHub is " + r.Version.ToString(3) + ", so there's nothing newer to get. You'll be told when a version after " + mine + " is published.");
                            else DarkDialog.Info(this, "You're up to date", "AllScope " + mine + " is the latest version.");
                        }
                    }));
                }
                catch { }
            });
        }

        void ShowUpdate()
        {
            _header.UpdateButton.Text = (_update.Version != null ? _update.Version.ToString(3) : _update.Tag) + " is out";
            _header.UpdateButton.On = true; _header.UpdateButton.OnColor = Theme.Good;
            _header.UpdateShown = true;
        }

        void UpdateMenu()
        {
            if (_update == null) return;
            var m = DarkMenus.New();
            string v = _update.Version != null ? _update.Version.ToString(3) : _update.Tag;
            if (SelfUpdate.CanInstall(_update))
            {
                var now = DarkMenus.Item("Update to " + v + " Now (restarts AllScope)", () => InstallUpdate());
                now.Font = Theme.UiBold;
                m.Items.Add(now);
                m.Items.Add(DarkMenus.Item("See What's New", () => Shell(_update.Url)));
            }
            else m.Items.Add(DarkMenus.Item("See What's New and Download " + _update.Tag, () => Shell(_update.Url)));
            m.Items.Add(DarkMenus.Item("Remind Me Later", () => { _header.UpdateShown = false; }));
            m.Items.Add(DarkMenus.Item("Skip This Version", () => { _settings.SkipVersion = _update.Tag; _settings.Save(); _header.UpdateShown = false; }));
            m.Show(_header.UpdateButton, new Point(0, _header.UpdateButton.Height + Theme.S(4)));
        }

        void ReportProblem()
        {
            string errors = UpdateCheck.RecentErrors(Path.Combine(AppPaths.DataDir, "allscope.log"), 25);
            if (!DarkDialog.Confirm(this, "Report a Problem",
                "This opens a new issue on AllScope's GitHub page in your browser, with your AllScope and Windows versions" + (errors != null ? " and the last errors from AllScope's log" : "") + " already filled in. Nothing is sent until you press Submit there, and you can edit or delete anything first.\n\nYou'll need a (free) GitHub account. Your Windows user name and PC name are taken out of the log lines.",
                null, "Open GitHub", Theme.Accent)) return;
            Shell(UpdateCheck.IssueUrl("", errors));
        }
    }
}
