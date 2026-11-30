using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllScope
{
    // "Update now": download, check, swap in, restart (see SelfUpdate).
    internal sealed partial class MainForm
    {
        /// <summary>Asks whether to update now (after "Check for updates now" finds one).</summary>
        void OfferUpdate()
        {
            var r = _update;
            if (r == null) return;
            string v = r.Version != null ? r.Version.ToString(3) : r.Tag, mine = UpdateCheck.Current.ToString(3);
            string what = SelfUpdate.Summary(r.Notes);
            string news = what != null ? "\n\nWhat's new: " + what : "";
            if (!SelfUpdate.CanInstall(r))
            {
                if (DarkDialog.Confirm(Over(), "AllScope " + v + " is out", "You have " + mine + "." + news + "\n\nThis release can't be installed from inside AllScope. Download it from GitHub and unzip it over this copy.", null, "Open the download page", Theme.Good, "Later"))
                    Shell(r.Url);
                return;
            }
            string size = r.ZipSize > 0 ? " (" + Mb(r.ZipSize) + " MB)" : "";
            if (DarkDialog.Confirm(Over(), "AllScope " + v + " is out", "You have " + mine + "." + news +
                "\n\nUpdate now downloads it from GitHub" + size + ", checks it against GitHub's checksum, puts it in place of this copy and restarts AllScope. It picks up where it left off.",
                null, "Update now", Theme.Good, "Later"))
                InstallUpdate();
        }

        static string Mb(long bytes) { return (bytes / 1048576.0).ToString(bytes < 10 * 1048576 ? "0.0" : "0"); }

        /// <summary>Downloads and installs <see cref="_update"/>, then restarts into it.</summary>
        void InstallUpdate()
        {
            var r = _update;
            if (r == null) return;
            if (!SelfUpdate.CanInstall(r)) { Shell(r.Url); return; }
            bool installed;
            using (var f = new UpdateForm(r, _demo)) { f.ShowDialog(Over()); installed = f.Installed; }
            if (!installed) return;
            string v = r.Version.ToString(3);
            Log.Write("Update: " + v + " is in place, restarting");
            try { Program.Restart("--updated", UpdateCheck.Current.ToString(3)); }
            catch (Exception ex)
            {
                Log.Write("Update restart: " + ex.Message);
                DarkDialog.Info(Over(), "Start AllScope again", "AllScope " + v + " is in place, but it couldn't start itself (" + ex.Message + "). Start AllScope.exe again and it'll pick up where it left off.");
            }
            ExitApp();
        }

        /// <summary>On start: tidy up after an update, and say it happened.</summary>
        void FinishUpdate()
        {
            if (_demo) return;
            string dir = Path.GetDirectoryName(Program.ExePath);
            string from = Program.Arg("--updated");
            Task.Run(() =>
            {
                // the old copy may still be closing for a moment
                for (int i = 0; i < 20; i++) { if (SelfUpdate.CleanupOld(dir) == 0) break; Thread.Sleep(1500); }
                SelfUpdate.DeleteTemp();
            });
            if (from == null) return;
            string now = UpdateCheck.Current.ToString(3);
            string text = "Updated to AllScope " + now + (from.Length > 0 && from != now ? " (from " + from + ")" : "") + ". Options > Check for updates shows what's new on GitHub.";
            _feed.Add(new FeedItem { IsInfo = true, Text = text });
            Log.Write(text);
            _settings.SkipVersion = null; _settings.Save();
            try { if (_tray != null) _tray.ShowBalloonTip(5000, "AllScope " + now, "Updated" + (from.Length > 0 ? " from " + from : "") + ". It picked up where it left off.", ToolTipIcon.Info); } catch { }
        }
    }

    /// <summary>Shows the download and install of an update as it happens.</summary>
    internal sealed class UpdateForm : Form
    {
        public bool Installed { get; private set; }

        readonly UpdateCheck.Release _r;
        readonly bool _demo;
        readonly Label _status, _detail;
        readonly Bar _bar;
        readonly FlatButton _cancel, _page, _close;
        readonly object _gate = new object();
        volatile bool _cancelled;
        bool _installing, _finished;

        public UpdateForm(UpdateCheck.Release r, bool demo)
        {
            _r = r; _demo = demo;
            Text = "Updating AllScope";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Panel; ForeColor = Theme.Text;

            int w = Theme.S(520), pad = Theme.S(24), inner = w - pad * 2, y = pad;
            var title = new Label { Text = "Updating to AllScope " + r.Version.ToString(3), UseMnemonic = false, Font = Theme.Big, ForeColor = Theme.Text, AutoSize = true, Location = new Point(pad, y), BackColor = Theme.Panel };
            Controls.Add(title);
            y += Theme.S(40);
            _status = new Label { Text = "Downloading it from GitHub…", UseMnemonic = false, Font = Theme.Ui, ForeColor = Theme.TextDim, AutoSize = false, Location = new Point(pad, y), Size = new Size(inner, Theme.S(22)), BackColor = Theme.Panel };
            Controls.Add(_status);
            y += Theme.S(28);
            _bar = new Bar { Location = new Point(pad, y), Size = new Size(inner, Theme.S(8)) };
            Controls.Add(_bar);
            y += Theme.S(16);
            _detail = new Label { Text = "", UseMnemonic = false, Font = Theme.UiSmall, ForeColor = Theme.TextDim, AutoSize = false, Location = new Point(pad, y), Size = new Size(inner, Theme.S(54)), BackColor = Theme.Panel };
            Controls.Add(_detail);
            y += Theme.S(60);

            int bh = Theme.S(34);
            _cancel = new FlatButton("Cancel") { BackColor = Theme.Panel };
            _cancel.SetBounds(w - pad - Theme.S(100), y, Theme.S(100), bh);
            _cancel.Click += (s, e) => Close();
            _close = new FlatButton("Close") { BackColor = Theme.Panel, On = true, Visible = false };
            _close.SetBounds(w - pad - Theme.S(100), y, Theme.S(100), bh);
            _close.Click += (s, e) => Close();
            _page = new FlatButton("Open the download page") { BackColor = Theme.Panel, Visible = false };
            int pw = Math.Max(Theme.S(150), _page.PreferredWidth() + Theme.S(8));
            _page.SetBounds(_close.Left - Theme.S(10) - pw, y, pw, bh);
            _page.Click += (s, e) => { try { using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_r.Url) { UseShellExecute = true })) { } } catch { } Close(); };
            Controls.Add(_cancel); Controls.Add(_close); Controls.Add(_page);
            ClientSize = new Size(w, y + bh + pad);
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            Shown += (s, e) => Run();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            lock (_gate)
            {
                // once files are being swapped, let that finish (it takes a moment, and is put back if it fails)
                if (_installing && !_finished) { e.Cancel = true; return; }
                _cancelled = true;
            }
            base.OnFormClosing(e);
        }

        void Ui(Action a)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(a); } catch { }
        }

        void Run()
        {
            string dir = Path.GetDirectoryName(Program.ExePath), exe = Path.GetFileName(Program.ExePath);
            Task.Run(() =>
            {
                try
                {
                    if (_demo) { Simulate(); return; }
                    SelfUpdate.DeleteTemp();
                    string zip = SelfUpdate.Download(_r, SelfUpdate.TempFolder, (got, total) => Ui(() => Progress(got, total)), () => _cancelled);
                    Ui(() => Step("Checking it…", "Matches GitHub's checksum. Unpacking and checking AllScope.exe."));
                    string root = SelfUpdate.Extract(zip, SelfUpdate.TempFolder);
                    SelfUpdate.CheckExe(root, _r.Version);
                    lock (_gate)
                    {
                        if (_cancelled) throw new OperationCanceledException();
                        _installing = true;
                    }
                    Ui(() => { _cancel.Enabled = false; Step("Putting it in place…", "In " + dir); });
                    int n = SelfUpdate.Install(root, dir, exe);
                    Log.Write("Update: installed " + n + " files from " + _r.Tag + " into " + dir);
                    Installed = true;
                    lock (_gate) _finished = true;
                    Ui(() => { Step("Restarting…", ""); _bar.Value = 1; Close(); });
                }
                catch (OperationCanceledException) { lock (_gate) _finished = true; Ui(Close); }
                catch (Exception ex)
                {
                    Log.Write("Update failed: " + ex);
                    lock (_gate) _finished = true;
                    Ui(() => Failed(ex));
                }
            });
        }

        void Simulate()
        {
            long total = _r.ZipSize > 0 ? _r.ZipSize : 700000;
            for (int i = 1; i <= 25 && !_cancelled; i++) { Thread.Sleep(90); long got = total * i / 25; Ui(() => Progress(got, total)); }
            lock (_gate) _finished = true;
            Ui(() =>
            {
                Step("Demo mode: nothing was installed.", "This is where AllScope would check the download against GitHub's checksum, put " + _r.Version.ToString(3) + " in place of this copy and restart.");
                _cancel.Visible = false; _close.Visible = true;
            });
        }

        void Progress(long got, long total)
        {
            _bar.Value = total > 0 ? Math.Min(1f, (float)got / total) : 0;
            _detail.Text = (total > 0 ? Mb(got) + " of " + Mb(total) + " MB" : Mb(got) + " MB") + " from github.com";
        }

        static string Mb(long b) { return (b / 1048576.0).ToString("0.0"); }

        void Step(string status, string detail)
        {
            _status.Text = status; _status.ForeColor = Theme.TextDim;
            _detail.Text = detail;
        }

        void Failed(Exception ex)
        {
            string why = ex.Message;
            var we = ex as WebException;
            if (we != null) why = "Couldn't download it: " + (we.Response is HttpWebResponse ? (int)((HttpWebResponse)we.Response).StatusCode + " " + ((HttpWebResponse)we.Response).StatusDescription : we.Message);
            else if (ex is UnauthorizedAccessException || ex is IOException) why = "Couldn't replace AllScope's files: " + ex.Message;
            _status.Text = "The update didn't go through. This copy of AllScope is unchanged.";
            _status.ForeColor = Theme.Warn;
            _detail.Text = why + " You can download it yourself and unzip it over this copy.";
            _bar.Value = 0;
            _cancel.Visible = false; _close.Visible = true; _page.Visible = true;
        }

        sealed class Bar : Control
        {
            float _v;
            public float Value { get { return _v; } set { _v = value; Invalidate(); } }
            public Bar() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Theme.Panel);
                Theme.Quality(g);
                var r = new RectangleF(0, 0, Width - 1, Height - 1);
                Theme.FillRound(g, Theme.Field, r, Height / 2f);
                if (_v > 0) Theme.FillRound(g, Theme.Accent, new RectangleF(0, 0, Math.Max(Height, (Width - 1) * _v), Height - 1), Height / 2f);
            }
        }
    }
}
