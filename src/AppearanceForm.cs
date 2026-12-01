using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>Options > Appearance: theme, accent colour, text size, font, bolder text and motion, with a live preview.</summary>
    internal sealed class AppearanceForm : Form
    {
        public string ThemeName, Accent, TextSize, FontFamily, DisplayFont, Scene;
        public int CardOpacity;
        public bool BoldText, ReducedMotion;
        public bool Applied;
        /// <summary>Text size, font or bold changed: those need a restart (colours switch straight away).</summary>
        public bool NeedsRestart { get { return TextSize != _origSize || FontFamily != _origFont || BoldText != _origBold || (DisplayFont ?? "") != (_origDisplay ?? ""); } }
        readonly string _origSize, _origFont, _origDisplay;
        readonly bool _origBold;
        DarkButton _apply;
        Label _note;

        readonly ThemePicker _themes;
        readonly AccentPicker _accents;
        readonly PillTabs _size, _font, _display;
        readonly ScenePicker _scenes;
        readonly OpacitySlider _opacity;
        readonly CheckBox _bold, _motion;
        readonly Preview _preview;

        public AppearanceForm(Settings s)
        {
            ThemeName = s.ThemeName; Accent = s.Accent; TextSize = s.TextSize; FontFamily = s.FontFamily;
            DisplayFont = string.IsNullOrEmpty(s.DisplayFont) ? "Same as text" : s.DisplayFont; Scene = s.Scene ?? "None"; CardOpacity = s.CardOpacity;
            BoldText = s.BoldText; ReducedMotion = s.ReducedMotion;
            _origSize = TextSize; _origFont = FontFamily; _origBold = BoldText; _origDisplay = DisplayFont;

            Text = "AllScope – Appearance";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            KeyPreview = true;
            KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape) Close(); };

            int pad = Theme.S(22), W = Theme.S(860), inner = W - pad * 2;
            int y = pad;
            var title = new Label { Text = "Appearance", Font = Theme.Big, ForeColor = Theme.Text, AutoSize = true, Location = new Point(pad, y) };
            Controls.Add(title);
            y += Theme.S(32);

            y = Caption("THEME", pad, y);
            _themes = new ThemePicker { Location = new Point(pad, y), Size = new Size(inner, Theme.S(150)), Selected = ThemeName };
            _themes.Changed += () => { ThemeName = _themes.Selected; _accents.Light = Palette.Find(ThemeName).Light; _accents.Invalidate(); Update(); };
            Controls.Add(_themes);
            y += _themes.Height + Theme.S(12);

            y = Caption("ACCENT COLOUR", pad, y);
            _accents = new AccentPicker { Location = new Point(pad, y), Size = new Size(inner, Theme.S(34)), Selected = Accent, Light = Palette.Find(ThemeName).Light };
            _accents.Changed += () => { Accent = _accents.Selected; Update(); };
            Controls.Add(_accents);
            y += _accents.Height + Theme.S(12);

            int half = (inner - Theme.S(20)) / 2;
            Caption("TEXT SIZE", pad, y);
            y = Caption("BACKGROUND SCENE", pad + half + Theme.S(20), y);
            _size = new PillTabs(Palette.TextSizes) { Location = new Point(pad, y), Size = new Size(half, Theme.S(32)) };
            _size.Selected = Math.Max(0, Array.IndexOf(Palette.TextSizes, TextSize));
            _size.SelectedChanged += (o, e) => { TextSize = Palette.TextSizes[_size.Selected]; Update(); };
            Controls.Add(_size);
            // scenes: little previews, and how solid the cards are over them
            _scenes = new ScenePicker { Location = new Point(pad + half + Theme.S(20), y), Size = new Size(half, Theme.S(78)), Selected = Scene };
            _scenes.Changed += () => { Scene = _scenes.Selected; _opacity.Enabled = Scene != "None"; _opacity.Invalidate(); Update(); };
            Controls.Add(_scenes);
            y += Theme.S(44);
            // Segoe UI Variable (Windows 11's own UI font) is only offered where it's installed
            var fonts = Theme.FontChoices();
            y = Caption("TEXT FONT", pad, y);
            _font = new PillTabs(fonts) { Location = new Point(pad, y), Size = new Size(half, Theme.S(32)) };
            _font.Selected = Math.Max(0, Array.IndexOf(fonts, FontFamily));
            _font.SelectedChanged += (o, e) => { FontFamily = fonts[_font.Selected]; Update(); };
            Controls.Add(_font);
            _opacity = new OpacitySlider { Location = new Point(pad + half + Theme.S(20), y - Theme.S(6)), Size = new Size(half, Theme.S(46)), Value = CardOpacity, Enabled = Scene != "None" };
            _opacity.Changed += () => { CardOpacity = _opacity.Value; Update(); };
            Controls.Add(_opacity);
            y += Theme.S(44);
            // headings, big numbers and section labels: the bundled fonts give AllScope its character
            var displays = Theme.DisplayChoices();
            y = Caption("HEADINGS & NUMBERS", pad, y);
            _display = new PillTabs(displays) { Location = new Point(pad, y), Size = new Size(inner, Theme.S(32)) };
            _display.Selected = Math.Max(0, Array.IndexOf(displays, DisplayFont));
            _display.SelectedChanged += (o, e) => { DisplayFont = displays[_display.Selected]; Update(); };
            Controls.Add(_display);
            y += Theme.S(44);

            _bold = new CheckBox { Text = "Bolder text (easier to read on small or dim screens)", Checked = BoldText, AutoSize = true, Location = new Point(pad, y), ForeColor = Theme.Text, Font = Theme.Ui };
            _bold.CheckedChanged += (o, e) => { BoldText = _bold.Checked; Update(); };
            _motion = new CheckBox { Text = "Reduce motion (no radar sweep, fewer flying dots)", Checked = ReducedMotion, AutoSize = true, Location = new Point(pad + half + Theme.S(20), y), ForeColor = Theme.Text, Font = Theme.Ui };
            _motion.CheckedChanged += (o, e) => { ReducedMotion = _motion.Checked; Update(); };
            Controls.Add(_bold); Controls.Add(_motion);
            y += Theme.S(36);

            y = Caption("PREVIEW", pad, y);
            _preview = new Preview { Location = new Point(pad, y), Size = new Size(inner, Theme.S(130)) };
            Controls.Add(_preview);
            y += _preview.Height + Theme.S(14);

            var note = new Label { Text = "", ForeColor = Theme.TextDim, Font = Theme.UiSmall, AutoSize = true, Location = new Point(pad, y + Theme.S(2)), BackColor = Theme.Panel };
            _note = note;
            Controls.Add(note);
            var apply = new DarkButton("Apply", true) { Size = new Size(Theme.S(160), Theme.S(34)) };
            _apply = apply;
            var cancel = new DarkButton("Cancel") { Size = new Size(Theme.S(96), Theme.S(34)) };
            var reset = new DarkButton("Defaults") { Size = new Size(Theme.S(96), Theme.S(34)) };
            apply.Location = new Point(W - pad - apply.Width, y);
            cancel.Location = new Point(apply.Left - Theme.S(10) - cancel.Width, y);
            reset.Location = new Point(cancel.Left - Theme.S(10) - reset.Width, y);
            note.MaximumSize = new Size(reset.Left - pad - Theme.S(10), 0);
            apply.Click += (o, e) => { Applied = true; Close(); };
            cancel.Click += (o, e) => Close();
            reset.Click += (o, e) =>
            {
                _themes.Selected = "Midnight"; _themes.Invalidate();
                _accents.Selected = "Theme default"; _accents.Invalidate();
                _size.Selected = 0; _font.Selected = 0; _display.Selected = 0; _bold.Checked = false; _motion.Checked = false;
                _scenes.Selected = "None"; _scenes.Invalidate(); _opacity.Value = 82; _opacity.Enabled = false; _opacity.Invalidate();
                ThemeName = "Midnight"; Accent = "Theme default"; TextSize = "Normal"; FontFamily = "Segoe UI"; DisplayFont = "Same as text"; Scene = "None"; CardOpacity = 82;
                Update();
            };
            Controls.Add(apply); Controls.Add(cancel); Controls.Add(reset);
            AcceptButton = apply;
            ClientSize = new Size(W, y + Theme.S(34) + pad);
            Update();
        }

        int Caption(string text, int x, int y)
        {
            Controls.Add(new Label { Text = text, UseMnemonic = false, Font = Theme.TinyBold, ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(x, y), BackColor = Theme.Panel });
            return y + Theme.S(20);
        }

        new void Update()
        {
            _preview.Set(Palette.Find(ThemeName), Accent, FontFamily, Palette.TextScaleOf(TextSize), BoldText, DisplayFont, Scene, CardOpacity);
            if (_apply == null) return;
            _apply.Text = NeedsRestart ? "Apply and Restart" : "Apply";
            _apply.Invalidate();
            _note.Text = NeedsRestart
                ? "Text size and font changes restart AllScope. It picks up right where it left off."
                : "Colours, scenes and motion change straight away.";
        }

        // ------------------------------------------------------------------ pickers and preview

        sealed class ThemePicker : Control
        {
            public string Selected;
            public event Action Changed;
            int _hover = -1;

            public ThemePicker()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Panel;
                Cursor = Cursors.Hand;
            }

            RectangleF Cell(int i)
            {
                int cols = 4, rows = (Palette.All.Count + cols - 1) / cols;
                float gap = Theme.F(10), w = (Width - gap * (cols - 1)) / cols, h = (Height - gap * (rows - 1)) / rows;
                return new RectangleF((i % cols) * (w + gap), (i / cols) * (h + gap), w - 1, h - 1);
            }

            int Hit(Point p) { for (int i = 0; i < Palette.All.Count; i++) if (Cell(i).Contains(p)) return i; return -1; }
            protected override void OnMouseMove(MouseEventArgs e) { int h = Hit(e.Location); if (h != _hover) { _hover = h; Invalidate(); } base.OnMouseMove(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseClick(MouseEventArgs e)
            {
                int h = Hit(e.Location);
                if (h >= 0) { Selected = Palette.All[h].Name; Invalidate(); var c = Changed; if (c != null) c(); }
                base.OnMouseClick(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                Theme.Quality(g);
                for (int i = 0; i < Palette.All.Count; i++)
                {
                    var p = Palette.All[i];
                    var r = Cell(i);
                    bool sel = string.Equals(p.Name, Selected, StringComparison.OrdinalIgnoreCase);
                    Theme.FillRound(g, p.Bg, r, Theme.F(8));
                    var inner = new RectangleF(r.X + Theme.F(8), r.Y + Theme.F(8), r.Width - Theme.F(16), r.Height - Theme.F(34));
                    Theme.FillRound(g, p.Panel, inner, Theme.F(5));
                    Theme.DrawRound(g, p.Border, 1f, inner, Theme.F(5));
                    // sample text lines and an accent bar
                    float lx = inner.X + Theme.F(8), ly = inner.Y + Theme.F(9);
                    g.FillRectangle(Theme.Brush(p.Text), lx, ly, inner.Width * 0.45f, Theme.F(4));
                    g.FillRectangle(Theme.Brush(p.TextDim), lx, ly + Theme.F(9), inner.Width * 0.65f, Theme.F(3));
                    g.FillRectangle(Theme.Brush(p.TextFaint), lx, ly + Theme.F(16), inner.Width * 0.5f, Theme.F(3));
                    g.FillRectangle(Theme.Brush(p.Accent), lx, inner.Bottom - Theme.F(10), inner.Width * 0.3f, Theme.F(4));
                    g.FillEllipse(Theme.Brush(p.Bad), inner.Right - Theme.F(30), inner.Bottom - Theme.F(12), Theme.F(7), Theme.F(7));
                    g.FillEllipse(Theme.Brush(p.Warn), inner.Right - Theme.F(21), inner.Bottom - Theme.F(12), Theme.F(7), Theme.F(7));
                    g.FillEllipse(Theme.Brush(p.Good), inner.Right - Theme.F(12), inner.Bottom - Theme.F(12), Theme.F(7), Theme.F(7));
                    g.DrawString(p.Name, Theme.UiSmallBold, Theme.Brush(p.Text), new RectangleF(r.X + Theme.F(10), r.Bottom - Theme.F(24), r.Width - Theme.F(20), Theme.F(20)), Theme.LeftMid);
                    Theme.DrawRound(g, sel ? Theme.Accent : i == _hover ? Theme.TextFaint : Theme.Border, sel ? 2f : 1f, r, Theme.F(8));
                }
            }
        }

        sealed class AccentPicker : Control
        {
            public string Selected;
            public bool Light;
            public event Action Changed;
            int _hover = -1;

            public AccentPicker()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Panel;
                Cursor = Cursors.Hand;
            }

            RectangleF Cell(int i)
            {
                float w = Theme.F(i == 0 ? 120 : 30);
                float x = i == 0 ? 0 : Theme.F(130) + (i - 1) * Theme.F(40);
                return new RectangleF(x, (Height - Theme.F(30)) / 2, w, Theme.F(30));
            }

            int Hit(Point p) { for (int i = 0; i < Palette.AccentNames.Length; i++) if (Cell(i).Contains(p)) return i; return -1; }
            protected override void OnMouseMove(MouseEventArgs e) { int h = Hit(e.Location); if (h != _hover) { _hover = h; Invalidate(); } base.OnMouseMove(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseClick(MouseEventArgs e)
            {
                int h = Hit(e.Location);
                if (h >= 0) { Selected = Palette.AccentNames[h]; Invalidate(); var c = Changed; if (c != null) c(); }
                base.OnMouseClick(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                Theme.Quality(g);
                for (int i = 0; i < Palette.AccentNames.Length; i++)
                {
                    var r = Cell(i);
                    string n = Palette.AccentNames[i];
                    bool sel = n == Selected || (Selected == null && i == 0);
                    if (i == 0)
                    {
                        Theme.FillRound(g, sel ? Theme.PanelAlt : Theme.PanelHover, r, r.Height / 2);
                        Theme.DrawRound(g, sel ? Theme.Accent : i == _hover ? Theme.TextFaint : Theme.Border, sel ? 2f : 1f, r, r.Height / 2);
                        g.DrawString("Theme's own", Theme.UiSmallBold, Theme.Brush(sel ? Theme.Text : Theme.TextDim), r, Theme.CenterMid);
                        continue;
                    }
                    var c = Palette.AccentByName(n, Light) ?? Theme.Accent;
                    g.FillEllipse(Theme.Brush(c), Rectangle.Round(RectangleF.Inflate(r, -Theme.F(4), -Theme.F(4))));
                    if (sel || i == _hover) g.DrawEllipse(Theme.Pen(sel ? Theme.Text : Theme.TextFaint, sel ? 2f : 1f), r);
                }
            }
        }

        /// <summary>The background scenes as little pictures, plus None.</summary>
        sealed class ScenePicker : Control
        {
            public string Selected = "None";
            public event Action Changed;
            int _hover = -1;
            readonly Dictionary<string, Bitmap> _thumbs = new Dictionary<string, Bitmap>();

            public ScenePicker()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Panel; Cursor = Cursors.Hand;
            }

            protected override void Dispose(bool disposing) { if (disposing) foreach (var b in _thumbs.Values) b.Dispose(); base.Dispose(disposing); }

            RectangleF Cell(int i)
            {
                int n = Scenes.Names.Length;
                float gap = Theme.F(6), w = (Width - gap * (n - 1)) / n;
                return new RectangleF(i * (w + gap), 0, w - 1, Height - Theme.F(18));
            }

            int Hit(Point p) { for (int i = 0; i < Scenes.Names.Length; i++) if (Cell(i).Contains(p)) return i; return -1; }
            protected override void OnMouseMove(MouseEventArgs e) { int h = Hit(e.Location); if (h != _hover) { _hover = h; Invalidate(); } base.OnMouseMove(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseClick(MouseEventArgs e)
            {
                int h = Hit(e.Location);
                if (h >= 0) { Selected = Scenes.Names[h]; Invalidate(); var c = Changed; if (c != null) c(); }
                base.OnMouseClick(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                Theme.Quality(g);
                for (int i = 0; i < Scenes.Names.Length; i++)
                {
                    string name = Scenes.Names[i];
                    var r = Cell(i);
                    Bitmap b;
                    if (name != "None" && !_thumbs.TryGetValue(name, out b)) { b = Scenes.Render(name, Math.Max(8, (int)r.Width), Math.Max(8, (int)r.Height)); _thumbs[name] = b; }
                    using (var path = Theme.RoundRect(r, Theme.F(6)))
                    {
                        var st = g.Save();
                        g.SetClip(path, System.Drawing.Drawing2D.CombineMode.Intersect);
                        if (name == "None") g.Clear(Theme.Bg); else g.DrawImage(_thumbs[name], r.X, r.Y, r.Width, r.Height);
                        g.Restore(st);
                        bool sel = name == Selected;
                        g.DrawPath(Theme.Pen(sel ? Theme.Accent : i == _hover ? Theme.TextDim : Theme.CardBorder, sel ? Theme.F(2) : 1f), path);
                    }
                    g.DrawString(name, Theme.Tiny, Theme.Brush(name == Selected ? Theme.Text : Theme.TextDim), new RectangleF(r.X - Theme.F(4), r.Bottom + Theme.F(2), r.Width + Theme.F(8), Theme.F(16)), Theme.Center);
                }
            }
        }

        /// <summary>How solid the cards are over a scene (40-100%).</summary>
        sealed class OpacitySlider : Control
        {
            public int Value = 82;
            public event Action Changed;
            bool _drag;

            public OpacitySlider()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Panel; Cursor = Cursors.Hand;
            }

            RectangleF Track { get { return new RectangleF(Theme.F(6), Theme.F(28), Width - Theme.F(12), Theme.F(6)); } }

            void SetFrom(int x)
            {
                if (!Enabled) return;
                var t = Track;
                int v = (int)Math.Round(40 + Math.Max(0, Math.Min(1, (x - t.X) / t.Width)) * 60);
                v = (int)(Math.Round(v / 2.0) * 2);
                if (v == Value) return;
                Value = v; Invalidate(); var c = Changed; if (c != null) c();
            }

            protected override void OnMouseDown(MouseEventArgs e) { _drag = true; SetFrom(e.X); base.OnMouseDown(e); }
            protected override void OnMouseUp(MouseEventArgs e) { _drag = false; base.OnMouseUp(e); }
            protected override void OnMouseMove(MouseEventArgs e) { if (_drag) SetFrom(e.X); base.OnMouseMove(e); }
            protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                Theme.Quality(g);
                var c = Enabled ? Theme.Accent : Theme.TextFaint;
                g.DrawString("CARD OPACITY OVER THE SCENE", Theme.TinyBold, Theme.Brush(Theme.TextDim), 0, Theme.F(4));
                g.DrawString(Enabled ? Value + "%" : "pick a scene", Theme.UiSmallBold, Theme.Brush(c), new RectangleF(0, Theme.F(2), Width, Theme.F(18)), Theme.Right);
                var t = Track;
                Theme.FillRound(g, Theme.Field, t, t.Height / 2);
                float x = t.X + (Value - 40) / 60f * t.Width;
                Theme.FillRound(g, c, new RectangleF(t.X, t.Y, Math.Max(t.Height, x - t.X), t.Height), t.Height / 2);
                float r = Theme.F(7);
                g.FillEllipse(Theme.Brush(Theme.Text), x - r, t.Y + t.Height / 2 - r, r * 2, r * 2);
                g.FillEllipse(Theme.Brush(c), x - r + Theme.F(3), t.Y + t.Height / 2 - r + Theme.F(3), r * 2 - Theme.F(6), r * 2 - Theme.F(6));
                g.DrawString("see-through", Theme.Tiny, Theme.Brush(Theme.TextFaint), t.X, t.Bottom + Theme.F(2));
                g.DrawString("solid", Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(0, t.Bottom + Theme.F(2), t.Right, Theme.F(14)), Theme.Right);
            }
        }

        sealed class Preview : Control
        {
            Palette _p = Palette.All[0];
            Color _accent;
            Font _ui, _bold, _big, _small;
            string _scene = "None"; int _opacityPct = 82;
            Bitmap _sceneBmp; string _sceneKey;

            public Preview()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            }

            public void Set(Palette p, string accent, string family, float scale, bool bold, string display, string scene, int opacity)
            {
                _p = p; _scene = scene ?? "None"; _opacityPct = opacity;
                _accent = Palette.AccentByName(accent, p.Light) ?? p.Accent;
                foreach (var f in new[] { _ui, _bold, _big, _small }) if (f != null) f.Dispose();
                FontStyle b = bold ? FontStyle.Bold : FontStyle.Regular;
                if (family == "Segoe UI Variable") family = "Segoe UI Variable Text";
                Func<float, FontStyle, Font> mk = (size, st) => { try { return new Font(family, size * scale, st, GraphicsUnit.Point); } catch { return new Font(System.Drawing.FontFamily.GenericSansSerif, size * scale, st); } };
                _ui = mk(9f, b); _bold = mk(9.5f, FontStyle.Bold); _small = mk(8.25f, b);
                // the heading font: one of the bundled ones, when chosen
                var df = display != null && display != "Same as text" ? BundledFonts.Find(display + " SemiBold") ?? BundledFonts.Find(display) : null;
                try { _big = df != null ? new Font(df, 13f * scale, FontStyle.Regular, GraphicsUnit.Point) : display == "Bahnschrift" ? new Font("Bahnschrift SemiBold", 13f * scale, FontStyle.Regular, GraphicsUnit.Point) : mk(13f, FontStyle.Bold); }
                catch { _big = mk(13f, FontStyle.Bold); }
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var p = _p;
                g.Clear(p.Bg);
                bool scene = _scene != "None";
                if (scene)
                {
                    string key = _scene + "|" + Width + "x" + Height + "|" + p.Bg.ToArgb();
                    if (_sceneKey != key)
                    {
                        if (_sceneBmp != null) _sceneBmp.Dispose();
                        _sceneBmp = Scenes.Render(_scene, Math.Max(8, Width), Math.Max(8, Height));
                        using (var sg = Graphics.FromImage(_sceneBmp)) using (var veil = new SolidBrush(Color.FromArgb(p.Light ? 150 : 70, p.Bg))) sg.FillRectangle(veil, 0, 0, Width, Height);
                        _sceneKey = key;
                    }
                    g.DrawImage(_sceneBmp, 0, 0);
                }
                Theme.Quality(g);
                if (_ui == null) return;
                var card = new RectangleF(Theme.F(10), Theme.F(10), Width * 0.58f, Height - Theme.F(20));
                Theme.FillRound(g, scene ? Color.FromArgb(_opacityPct * 255 / 100, p.Panel) : p.Panel, card, Theme.F(8));
                Theme.DrawRound(g, p.Border, 1f, card, Theme.F(8));
                float x = card.X + Theme.F(14), y = card.Y + Theme.F(10);
                g.DrawString("GALAXY RAIDERS", _small, Theme.Brush(p.TextDim), x, y); y += _small.GetHeight(g) + Theme.F(2);
                g.DrawString("1.2 MB sent to 6 servers", _big, Theme.Brush(p.Text), x, y); y += _big.GetHeight(g) + Theme.F(2);
                g.DrawString("1 tracker  ·  ping 18 ms  ·  RAM 1.4 GB", _ui, Theme.Brush(p.TextDim), x, y); y += _ui.GetHeight(g) + Theme.F(2);
                g.DrawString("Last seen 12s ago", _small, Theme.Brush(p.TextFaint), x, y);
                var btn = new RectangleF(x, card.Bottom - Theme.F(36), Theme.F(130), Theme.F(26));
                Theme.FillRound(g, Theme.Mix(p.PanelAlt, _accent, 0.2f), btn, Theme.F(6));
                Theme.DrawRound(g, Theme.A(_accent, 200), 1f, btn, Theme.F(6));
                g.DrawString("Block trackers", _bold, Theme.Brush(p.Text), btn, Theme.CenterMid);
                // severity chips on the right
                float rx = card.Right + Theme.F(16), ry = card.Y + Theme.F(6);
                var chips = new[] { Tuple.Create("HIGH", p.Bad, "Leaking memory"), Tuple.Create("MEDIUM", p.Warn, "Lag spikes: mesh backhaul"), Tuple.Create("GOOD", p.Good, "No trackers seen") };
                foreach (var c in chips)
                {
                    float tw = g.MeasureString(c.Item1, _small).Width + Theme.F(10);
                    var tr = new RectangleF(rx, ry, tw, _small.GetHeight(g) + Theme.F(4));
                    Theme.FillRound(g, Theme.A(c.Item2, 45), tr, Theme.F(3));
                    g.DrawString(c.Item1, _small, Theme.Brush(c.Item2), tr, Theme.CenterMid);
                    g.DrawString(c.Item3, _ui, Theme.Brush(p.Text), tr.Right + Theme.F(8), ry);
                    ry += tr.Height + Theme.F(12);
                }
                g.FillRectangle(Theme.Brush(_accent), rx, card.Bottom - Theme.F(6), Width - rx - Theme.F(14), Theme.F(3));
            }
        }
    }
}
