using System;
using System.Drawing;
using System.Windows.Forms;

namespace AllScope
{
    // One easter egg: type "wavedash" anywhere (outside a text box). Melee players count lag in frames,
    // so it tells you your ping in frames at 60 fps.
    internal sealed partial class MainForm
    {
        string _typed = "";
        Panel _egg;
        Timer _eggTimer;

        void EggKey(Keys keyData)
        {
            if (ActiveControl is TextBoxBase) return;
            if (keyData < Keys.A || keyData > Keys.Z) { _typed = ""; return; }
            _typed = (_typed + (char)('a' + (keyData - Keys.A)));
            if (_typed.Length > 8) _typed = _typed.Substring(_typed.Length - 8);
            if (_typed == "wavedash") { _typed = ""; ShowEgg(); }
        }

        void ShowEgg()
        {
            bool lost;
            float ms = _connView.LatestInternetMs(out lost);
            string head = "Wavedash!", line;
            if (!_connView.Monitoring || float.IsNaN(ms))
                line = "Start the Connection check and try again: AllScope will count your ping in frames.";
            else if (lost)
                line = "Your connection just dropped. That's a missed tech, not your fault.";
            else
            {
                double frames = ms / (1000.0 / 60);
                string f = frames < 10 ? frames.ToString("0.0") : Math.Round(frames).ToString();
                line = "Your ping is " + f + (frames >= 0.95 && frames < 1.05 ? " frame" : " frames") + " at 60 fps. " +
                       (frames <= 2 ? "Frame-perfect. No johns." : frames <= 6 ? "Totally playable. No johns." : "That's a lot of frames. Johns accepted.");
            }
            if (_egg == null)
            {
                _egg = new Panel { Visible = false, BackColor = Theme.PanelAlt };
                _egg.Paint += (s, e) =>
                {
                    var g = e.Graphics; Theme.Quality(g);
                    var r = new RectangleF(0.5f, 0.5f, _egg.Width - 1.5f, _egg.Height - 1.5f);
                    g.Clear(Theme.Bg);
                    Theme.FillRound(g, Theme.PanelAlt, r, Theme.F(14));
                    Theme.DrawRound(g, Theme.Accent, 1.5f, r, Theme.F(14));
                    var parts = ((string)_egg.Tag ?? "|").Split('|');
                    float x = Theme.F(20);
                    // a little shine: the diagonal slide of a wavedash
                    using (var p = new Pen(Theme.Accent, Theme.F(3)) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
                    {
                        float cy = _egg.Height / 2f;
                        g.DrawLine(p, x, cy - Theme.F(8), x + Theme.F(10), cy + Theme.F(8));
                        g.DrawLine(p, x + Theme.F(10), cy + Theme.F(8), x + Theme.F(34), cy + Theme.F(8));
                    }
                    x += Theme.F(48);
                    g.DrawString(parts[0], Theme.Title, Theme.Brush(Theme.Accent), x, Theme.F(10));
                    g.DrawString(parts.Length > 1 ? parts[1] : "", Theme.Ui, Theme.Brush(Theme.Text), x, Theme.F(10) + Theme.Title.GetHeight(g) + Theme.F(2));
                };
                Controls.Add(_egg);
                _eggTimer = new Timer { Interval = 6000 };
                _eggTimer.Tick += (s, e) => { _eggTimer.Stop(); _egg.Visible = false; };
            }
            _egg.Tag = head + "|" + line;
            using (var g = CreateGraphics())
            {
                float w = Math.Max(g.MeasureString(head, Theme.Title).Width, g.MeasureString(line, Theme.Ui).Width) + Theme.F(90);
                _egg.Size = new Size((int)Math.Min(ClientSize.Width - Theme.S(40), w), Theme.S(76));
            }
            using (var path = Theme.RoundRect(new RectangleF(0, 0, _egg.Width, _egg.Height), Theme.F(14))) _egg.Region = new Region(path);
            _egg.Location = new Point((ClientSize.Width - _egg.Width) / 2, ClientSize.Height - _egg.Height - Theme.S(36));
            _egg.Visible = true;
            _egg.BringToFront();
            _egg.Invalidate();
            _eggTimer.Stop(); _eggTimer.Start();
        }
    }
}
