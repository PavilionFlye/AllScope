using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    internal sealed class RadarApp
    {
        public string Key, Name, Grade;
        public Bitmap Icon;
        public long Sent, Recv;
        public double UpRate;
        public int Trackers;
        public bool Blocked;
    }

    internal sealed class RadarDest
    {
        public string Key, Label, Hosts, Note, FirstAppKey;
        public Category Cat;
        public long Sent, Recv;
        public bool Guess;
        public int Apps;
        public bool Blocked;
        public bool Self;          // AllScope's own connection: Note says why
        public List<KeyValuePair<string, string>> Users = new List<KeyValuePair<string, string>>();   // app key, "Name  ↑ 3 KB · 2m ago"
    }

    /// <summary>
    /// The live map: your games in the middle, every company they talk to around the edge,
    /// and a particle for every burst of data flying out (and, dimmer, coming back).
    /// </summary>
    internal sealed class RadarView : Control
    {
        sealed class Node
        {
            public string Key;
            public bool IsApp;
            public RadarApp App;
            public RadarDest Dest;
            public PointF Pos, Target;
            public float R, TargetR, Alpha, Flash, Angle;
            public bool Dying;
            public int Slot;
        }

        sealed class Pair
        {
            public Node App, Dest;
            public float Bend, Budget = 5, InBudget = 2, LastActive = -100;
            public Color Color;
            public bool Removed;
        }

        sealed class Particle
        {
            public Pair Pair;
            public float T, Speed, Size;
            public bool Inbound, Blocked;
            public Color Color;
        }

        sealed class Fizzle { public PointF At; public float T; public Color Color; }

        sealed class Ring { public Node At; public float T, Delay; public Color Color; }
        sealed class Banner { public string Title, Text; public Color Color; public float T; }

        const int MaxDests = 30;
        const int MaxParticles = 420;

        readonly Dictionary<string, Node> _apps = new Dictionary<string, Node>();
        readonly Dictionary<string, Node> _dests = new Dictionary<string, Node>();
        readonly Dictionary<string, Pair> _pairs = new Dictionary<string, Pair>();
        readonly List<Particle> _particles = new List<Particle>();
        readonly List<Ring> _rings = new List<Ring>();
        readonly List<Fizzle> _fizzles = new List<Fizzle>();
        readonly Queue<Banner> _bannerQueue = new Queue<Banner>();
        readonly Random _rng = new Random();
        Banner _banner;
        float _time;
        bool _single;
        double _up, _down;
        float _cx, _cy, _rxOut, _ryOut, _rxIn, _ryIn;
        Point _mouse = new Point(-1000, -1000);
        float _hudRight;
        bool _quietNextModel;
        Node _hover;

        public string Title = "All games";
        public string Status = "LIVE";
        public bool Live = true;
        public bool ShowInbound = true;
        public bool Demo;
        public string EmptyMessage = "Waiting for network activity...";
        public string EmptyHint = "Start a game and AllScope will map every company it talks to.";
        public event EventHandler<string> DestClicked;
        public event Action<string, bool, Point> NodeRightClicked;   // key, isApp, screen position
        public event Action<string> AppClicked;
        string _selectedDest;

        /// <summary>Highlights a server and every app that has used it.</summary>
        public void SelectDest(string key) { _selectedDest = key; Invalidate(); }

        // action bar shown when one app is focused
        public readonly FlatButton ActTrackers = new FlatButton("Block trackers") { Glyph = "shield", On = true, OnColor = Theme.Bad, Visible = false };
        public readonly FlatButton ActInternet = new FlatButton("Block internet") { Glyph = "block", Visible = false };
        public readonly FlatButton ActKill = new FlatButton("End task") { Glyph = "x", Visible = false };
        bool _actionsVisible;

        public RadarView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            foreach (var b in new[] { ActTrackers, ActInternet, ActKill }) { b.BackColor = Theme.Bg; Controls.Add(b); }
        }

        /// <summary>Shows/updates the action buttons for the focused app.</summary>
        public void SetActions(bool show, int unblockedTrackers, int trackers, bool internetBlocked, bool canAct)
        {
            _actionsVisible = show;
            ActTrackers.Visible = show && trackers > 0;
            ActTrackers.Enabled = unblockedTrackers > 0;
            ActTrackers.On = unblockedTrackers > 0;
            ActTrackers.Text = unblockedTrackers > 0 ? "Block " + unblockedTrackers + (unblockedTrackers == 1 ? " tracker" : " trackers") : "Trackers blocked";
            ActInternet.Visible = show;
            ActInternet.Enabled = canAct;
            ActInternet.Text = internetBlocked ? "Allow internet" : "Block internet";
            ActInternet.On = internetBlocked;
            ActInternet.OnColor = Theme.Good;
            ActKill.Visible = show;
            ActKill.Enabled = canAct;
            LayoutActions();
        }

        void LayoutActions()
        {
            int h = Theme.S(30), gap = Theme.S(8);
            int x = Width - Theme.S(14), y = Height - h - Theme.S(12);
            foreach (var b in new[] { ActKill, ActInternet, ActTrackers })
            {
                if (!b.Visible) continue;
                int w = b.PreferredWidth();
                x -= w;
                b.SetBounds(x, y, w, h);
                x -= gap;
            }
            _actionsLeft = x;
        }

        float _actionsLeft;

        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutActions(); }

        // ---------------- zoom & pan ----------------
        // Semantic zoom: positions spread apart, but dots and labels keep their size, so crowded corners become readable.
        // screen = anchorS + (world - anchorW) * zoom. Zooming keeps the point under the mouse still; dragging moves anchorS.
        public const float MaxZoom = 8f;
        float _zoom = 1, _zoomTarget = 1;
        PointF _anchorW, _anchorS, _anchorSTarget;
        bool _screenSpace, _panning, _dragged;
        Point _downAt, _panLast;
        public event EventHandler ZoomChanged;

        public float Zoom { get { return _zoomTarget; } }
        public bool Zoomed { get { return _zoomTarget > 1.01f || Math.Abs(_zoom - 1) > 0.01f; } }
        bool Animating { get { return Math.Abs(_zoom - _zoomTarget) > 0.002f || Dist(_anchorS, _anchorSTarget) > 0.3f; } }

        static float Dist(PointF a, PointF b) { float dx = a.X - b.X, dy = a.Y - b.Y; return (float)Math.Sqrt(dx * dx + dy * dy); }
        PointF Map(PointF w) { return new PointF(_anchorS.X + (w.X - _anchorW.X) * _zoom, _anchorS.Y + (w.Y - _anchorW.Y) * _zoom); }
        PointF Unmap(PointF s) { return new PointF(_anchorW.X + (s.X - _anchorS.X) / _zoom, _anchorW.Y + (s.Y - _anchorS.Y) / _zoom); }

        /// <summary>Zooms by a factor around a point on screen (the view centre when null).</summary>
        public void ZoomBy(float factor, Point? at = null)
        {
            var p = at ?? new Point(Width / 2, Height / 2);
            var w = Unmap(p);
            // re-anchor at the cursor without moving anything: the world point under it maps to it right now
            _anchorW = w; _anchorS = p; _anchorSTarget = p;
            _zoomTarget = Math.Max(1f, Math.Min(MaxZoom, _zoomTarget * factor));
            if (_zoomTarget <= 1.001f) { _zoomTarget = 1; _anchorSTarget = _anchorW; }   // all the way out: glide back to the normal view
            ClampPan();
            Invalidate();
            var h = ZoomChanged; if (h != null) h(this, EventArgs.Empty);
        }

        public void ResetZoom()
        {
            if (!Zoomed) return;
            var w = Unmap(new PointF(Width / 2f, Height / 2f));
            _anchorW = w; _anchorS = new PointF(Width / 2f, Height / 2f);
            _zoomTarget = 1; _anchorSTarget = _anchorW;
            Invalidate();
            var h = ZoomChanged; if (h != null) h(this, EventArgs.Empty);
        }

        /// <summary>Keeps the radar on screen: the middle of the view must stay over the radar area.</summary>
        void ClampPan()
        {
            if (_zoomTarget <= 1.001f) return;
            Geometry(ClientSize);
            float bx = _rxOut * 1.2f, by = _ryOut * 1.2f;
            // where the view centre will be once the animation settles
            var c = new PointF(Width / 2f, Height / 2f);
            var u = new PointF(_anchorW.X + (c.X - _anchorSTarget.X) / _zoomTarget, _anchorW.Y + (c.Y - _anchorSTarget.Y) / _zoomTarget);
            float ux = Math.Max(_cx - bx, Math.Min(_cx + bx, u.X)), uy = Math.Max(_cy - by, Math.Min(_cy + by, u.Y));
            _anchorSTarget = new PointF(_anchorSTarget.X + (u.X - ux) * _zoomTarget, _anchorSTarget.Y + (u.Y - uy) * _zoomTarget);
        }

        void StepZoom(float dt)
        {
            float k = 1 - (float)Math.Exp(-dt * 11);
            _zoom += (_zoomTarget - _zoom) * k;
            _anchorS = new PointF(_anchorS.X + (_anchorSTarget.X - _anchorS.X) * k, _anchorS.Y + (_anchorSTarget.Y - _anchorS.Y) * k);
            if (!Animating) { _zoom = _zoomTarget; _anchorS = _anchorSTarget; }
            if (_zoom <= 1.0005f && Dist(_anchorS, _anchorW) < 0.5f) { _zoom = 1; _anchorW = _anchorS = _anchorSTarget = PointF.Empty; }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            // so the mouse wheel zooms without clicking first (only while AllScope is the active window)
            var f = FindForm();
            if (f != null && Form.ActiveForm == f && !Focused) Focus();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            float steps = e.Delta / 120f;
            ZoomBy((float)Math.Pow(1.3, steps), e.Location);
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            _downAt = _panLast = e.Location;
            _dragged = false;
            _panning = e.Button == MouseButtons.Left && Zoomed || e.Button == MouseButtons.Middle;
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_panning && _dragged) Cursor = Cursors.Default;
            _panning = false;
            base.OnMouseUp(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && HitTest(e.Location) == null)
            {
                if (Zoomed) ResetZoom(); else ZoomBy(2.2f, e.Location);
            }
            base.OnMouseDoubleClick(e);
        }

        void Geometry(Size sz)
        {
            float top = Theme.F(64), bottom = sz.Height - Theme.F(78);
            _cx = sz.Width / 2f;
            _cy = (top + bottom) / 2f;
            _rxOut = Math.Max(Theme.F(110), sz.Width / 2f - Theme.F(150));
            _ryOut = Math.Max(Theme.F(70), (bottom - top) / 2f - Theme.F(24));
            _rxIn = _rxOut * 0.42f;
            _ryIn = _ryOut * 0.42f;
        }

        PointF OnEllipse(double ang, float rx, float ry) { return new PointF(_cx + (float)Math.Cos(ang) * rx, _cy + (float)Math.Sin(ang) * ry); }

        static float NodeRadius(RadarDest d)
        {
            double bytes = d.Sent + d.Recv * 0.25;
            double r = 5 + 2.4 * Math.Log10(1 + bytes / 512.0);
            return Theme.F((float)Math.Max(5, Math.Min(19, r)));
        }

        public void SetModel(List<RadarApp> apps, List<RadarDest> dests, double up, double down, string focusKey)
        {
            _up = up;
            _down = down;
            Geometry(ClientSize);

            var shown = focusKey != null ? apps.Where(a => a.Key == focusKey).ToList() : apps.Take(9).ToList();
            _single = shown.Count <= 1;
            var seen = new HashSet<string>();
            for (int i = 0; i < shown.Count; i++)
            {
                var a = shown[i];
                seen.Add(a.Key);
                Node n;
                if (!_apps.TryGetValue(a.Key, out n))
                {
                    n = new Node { Key = a.Key, IsApp = true, Pos = new PointF(_cx, _cy), R = Theme.F(4) };
                    _apps[a.Key] = n;
                }
                n.App = a;
                n.Dying = false;
                if (_single) { n.Target = new PointF(_cx, _cy); n.TargetR = Theme.F(30); n.Angle = (float)(Math.PI / 2); }
                else
                {
                    double ang = -Math.PI / 2 + 2 * Math.PI * i / shown.Count;
                    n.Angle = (float)ang;
                    n.Target = OnEllipse(ang, _rxIn, _ryIn);
                    n.TargetR = Theme.F(21);
                }
            }
            foreach (var n in _apps.Values) if (!seen.Contains(n.Key)) n.Dying = true;

            // Destinations: the biggest ones get their own node, the rest are folded into "+N more"
            var ordered = dests.OrderByDescending(d => d.Sent * 4 + d.Recv).ToList();
            var top = ordered.Take(MaxDests).ToList();
            if (ordered.Count > MaxDests)
            {
                var rest = ordered.Skip(MaxDests).ToList();
                top.Add(new RadarDest
                {
                    Key = "__more", Label = "+" + rest.Count + " more", Cat = Category.Unknown,
                    Sent = rest.Sum(d => d.Sent), Recv = rest.Sum(d => d.Recv), Hosts = string.Join(", ", rest.Take(6).Select(d => d.Label)),
                    Note = "Smaller destinations, grouped together. See the table below for all of them."
                });
            }
            // stable placement: grouped by category so colours cluster into sectors
            top.Sort((x, y) =>
            {
                if (x.Key == "__more") return 1;
                if (y.Key == "__more") return -1;
                int c = ((int)x.Cat).CompareTo((int)y.Cat);
                return c != 0 ? c : string.CompareOrdinal(x.Key, y.Key);
            });

            seen.Clear();
            int count = top.Count;
            for (int i = 0; i < count; i++)
            {
                var d = top[i];
                seen.Add(d.Key);
                double phi = 2 * Math.PI * (i + 0.5) / Math.Max(1, count);
                double ang = -Math.PI / 2 + phi + 0.18 * Math.Sin(2 * phi);
                Node n;
                bool isNew = false;
                if (!_dests.TryGetValue(d.Key, out n))
                {
                    Node origin = null;
                    if (d.FirstAppKey != null) _apps.TryGetValue(d.FirstAppKey, out origin);
                    n = new Node { Key = d.Key, Pos = origin != null ? origin.Pos : new PointF(_cx, _cy), R = Theme.F(2) };
                    _dests[d.Key] = n;
                    isNew = true;
                }
                n.Dest = d;
                n.Dying = false;
                n.Angle = (float)ang;
                n.Slot = i;
                n.Target = OnEllipse(ang, _rxOut, _ryOut);
                n.TargetR = NodeRadius(d);
                if (isNew && d.Key != "__more" && !_quietNextModel)
                {
                    var info = Categories.Get(d.Cat);
                    int rings = info.IsTracker ? 3 : 1;
                    for (int k = 0; k < rings; k++) _rings.Add(new Ring { At = n, Delay = 0.45f + k * 0.35f, Color = info.Color });
                }
            }
            foreach (var n in _dests.Values) if (!seen.Contains(n.Key)) n.Dying = true;
            _quietNextModel = false;
        }

        public void ShowBanner(string title, string text, Color color)
        {
            if (_bannerQueue.Count > 4) _bannerQueue.Dequeue();
            _bannerQueue.Enqueue(new Banner { Title = title, Text = text, Color = color });
        }

        /// <summary>Spawns particles for bytes moved between an app and a destination group.</summary>
        public void Pulse(string appKey, string destKey, Category cat, long sent, long recv)
        {
            Node a, d;
            if (!_apps.TryGetValue(appKey, out a) || a.Dying) return;
            if (!_dests.TryGetValue(destKey, out d) || d.Dying)
            {
                if (!_dests.TryGetValue("__more", out d) || d.Dying) return;
            }
            string pk = appKey + "\n" + d.Key;
            Pair p;
            if (!_pairs.TryGetValue(pk, out p))
            {
                int h = pk.GetHashCode();
                p = new Pair { App = a, Dest = d, Bend = ((Math.Abs(h) % 1000) / 1000f - 0.5f) * 0.45f };
                _pairs[pk] = p;
            }
            p.LastActive = _time;
            var col = Categories.Get(cat).Color;
            p.Color = col;
            if (sent > 0)
            {
                int n = 1 + (int)Math.Min(5, Math.Log(1 + sent / 700.0, 2.4));
                if (Theme.ReducedMotion) { n = 1; if (_particles.Count > 60) return; }
                float size = Theme.F(sent < 1024 ? 2.2f : sent < 10240 ? 2.9f : sent < 102400 ? 3.6f : 4.4f);
                for (int i = 0; i < n && p.Budget >= 1 && _particles.Count < MaxParticles; i++)
                {
                    p.Budget -= 1;
                    _particles.Add(new Particle { Pair = p, T = -i * 0.07f, Speed = 0.55f + (float)_rng.NextDouble() * 0.35f, Size = size, Color = col });
                }
            }
            if (recv > 0 && ShowInbound && p.InBudget >= 1 && _particles.Count < MaxParticles)
            {
                p.InBudget -= 1;
                _particles.Add(new Particle { Pair = p, T = 0, Speed = 0.6f + (float)_rng.NextDouble() * 0.3f, Size = Theme.F(recv < 10240 ? 1.8f : 2.6f), Color = col, Inbound = true });
            }
        }

        /// <summary>A request that a block stopped: a particle that hits a wall halfway.</summary>
        public void PulseBlocked(string appKey, string destKey)
        {
            Node a, d;
            if (!_apps.TryGetValue(appKey, out a) || a.Dying) return;
            if (!_dests.TryGetValue(destKey, out d) || d.Dying) return;
            string pk = appKey + "\n" + d.Key;
            Pair p;
            if (!_pairs.TryGetValue(pk, out p))
            {
                int h = pk.GetHashCode();
                p = new Pair { App = a, Dest = d, Bend = ((Math.Abs(h) % 1000) / 1000f - 0.5f) * 0.45f, Color = Categories.Get(d.Dest != null ? d.Dest.Cat : Category.Unknown).Color };
                _pairs[pk] = p;
            }
            if (_particles.Count < MaxParticles)
                _particles.Add(new Particle { Pair = p, T = 0, Speed = 0.9f, Size = Theme.F(3.2f), Color = p.Color, Blocked = true });
        }

        public void Reset()
        {
            foreach (var p in _pairs.Values) p.Removed = true;
            _apps.Clear(); _dests.Clear(); _pairs.Clear(); _particles.Clear(); _rings.Clear(); _fizzles.Clear();
            _quietNextModel = true;   // don't fire "new destination" rings for everything after a view switch
        }

        public void Advance(float dt)
        {
            if (dt <= 0) return;
            if (dt > 0.1f) dt = 0.1f;
            _time += dt;
            StepZoom(dt);
            float k = 1 - (float)Math.Exp(-dt * 4.5);
            var dead = new List<string>();
            foreach (var dict in new[] { _apps, _dests })
            {
                dead.Clear();
                foreach (var n in dict.Values)
                {
                    n.Pos = new PointF(n.Pos.X + (n.Target.X - n.Pos.X) * k, n.Pos.Y + (n.Target.Y - n.Pos.Y) * k);
                    n.R += (n.TargetR - n.R) * k;
                    n.Alpha = n.Dying ? Math.Max(0, n.Alpha - dt * 2.5f) : Math.Min(1, n.Alpha + dt * 2.2f);
                    n.Flash = Math.Max(0, n.Flash - dt * 3f);
                    if (n.Dying && n.Alpha <= 0) dead.Add(n.Key);
                }
                foreach (var key in dead) dict.Remove(key);
            }
            if (dead.Count > 0 || _pairs.Count > 0)
            {
                var gone = _pairs.Where(kv => !_apps.ContainsKey(kv.Value.App.Key) || !_dests.ContainsKey(kv.Value.Dest.Key)
                                              || _apps[kv.Value.App.Key] != kv.Value.App || _dests[kv.Value.Dest.Key] != kv.Value.Dest).Select(kv => kv.Key).ToList();
                foreach (var g in gone) { _pairs[g].Removed = true; _pairs.Remove(g); }
            }
            foreach (var p in _pairs.Values)
            {
                p.Budget = Math.Min(6, p.Budget + dt * 9);
                p.InBudget = Math.Min(2, p.InBudget + dt * 3);
            }
            for (int i = _particles.Count - 1; i >= 0; i--)
            {
                var p = _particles[i];
                p.T += p.Speed * dt;
                if (p.Blocked && p.T >= 0.55f)
                {
                    var a = p.Pair.App.Pos; var b = p.Pair.Dest.Pos;
                    _fizzles.Add(new Fizzle { At = Bez(a, Control(a, b, p.Pair.Bend), b, 0.55f), Color = Theme.Good });
                    _particles.RemoveAt(i);
                }
                else if (p.T >= 1)
                {
                    var target = p.Inbound ? p.Pair.App : p.Pair.Dest;
                    target.Flash = Math.Min(1, target.Flash + (p.Inbound ? 0.15f : 0.45f));
                    _particles.RemoveAt(i);
                }
                else if (p.Pair.Removed) _particles.RemoveAt(i);
            }
            for (int i = _fizzles.Count - 1; i >= 0; i--)
            {
                _fizzles[i].T += dt;
                if (_fizzles[i].T > 0.9f) _fizzles.RemoveAt(i);
            }
            for (int i = _rings.Count - 1; i >= 0; i--)
            {
                _rings[i].T += dt;
                if (_rings[i].T > _rings[i].Delay + 1.6f || _rings[i].At.Dying) _rings.RemoveAt(i);
            }
            if (_banner == null && _bannerQueue.Count > 0) _banner = _bannerQueue.Dequeue();
            if (_banner != null)
            {
                _banner.T += dt;
                if (_banner.T > 6f) _banner = null;
            }
        }

        // ---------------- input ----------------

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _mouse = e.Location;
            if (_panning && (e.Button & (MouseButtons.Left | MouseButtons.Middle)) != 0)
            {
                if (!_dragged && Math.Abs(e.X - _downAt.X) + Math.Abs(e.Y - _downAt.Y) > Theme.S(4)) _dragged = true;
                if (_dragged)
                {
                    float dx = e.X - _panLast.X, dy = e.Y - _panLast.Y;
                    _anchorS = new PointF(_anchorS.X + dx, _anchorS.Y + dy);
                    _anchorSTarget = new PointF(_anchorSTarget.X + dx, _anchorSTarget.Y + dy);
                    ClampPan();
                    _anchorS = _anchorSTarget;
                    Cursor = Cursors.SizeAll;
                    Invalidate();
                }
                _panLast = e.Location;
                base.OnMouseMove(e);
                return;
            }
            Cursor = HitTest(e.Location) != null ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { _mouse = new Point(-1000, -1000); _hover = null; base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (_dragged) { _dragged = false; return; }   // that was a pan, not a click
            var n = HitTest(e.Location);
            if (n != null && e.Button == MouseButtons.Right)
            {
                var h = NodeRightClicked;
                if (h != null) h(n.Key, n.IsApp, PointToScreen(e.Location));
                return;
            }
            if (n != null && n.IsApp && e.Button == MouseButtons.Left)
            {
                var h = AppClicked;
                if (h != null) h(n.Key);
                return;
            }
            if (n != null && !n.IsApp)
            {
                var h = DestClicked;
                if (h != null) h(this, n.Key);
            }
            base.OnMouseClick(e);
        }

        Node HitTest(Point p)
        {
            Node best = null;
            float bestD = float.MaxValue;
            foreach (var n in _apps.Values.Concat(_dests.Values))
            {
                if (n.Alpha < 0.3f) continue;
                var sp = _screenSpace ? n.Pos : Map(n.Pos);
                float dx = sp.X - p.X, dy = sp.Y - p.Y;
                float d = (float)Math.Sqrt(dx * dx + dy * dy);
                float reach = Math.Max(n.R + Theme.F(5), Theme.F(12));
                if (d < reach && d < bestD) { best = n; bestD = d; }
            }
            return best;
        }

        // ---------------- drawing ----------------

        protected override void OnPaint(PaintEventArgs e)
        {
            Render(e.Graphics, ClientSize, false);
        }

        public Bitmap Snapshot()
        {
            var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
            using (var g = Graphics.FromImage(bmp)) Render(g, ClientSize, true);
            return bmp;
        }

        static PointF Bez(PointF a, PointF c, PointF b, float t)
        {
            float u = 1 - t;
            return new PointF(u * u * a.X + 2 * u * t * c.X + t * t * b.X, u * u * a.Y + 2 * u * t * c.Y + t * t * b.Y);
        }

        static PointF Control(PointF a, PointF b, float bend)
        {
            float mx = (a.X + b.X) / 2, my = (a.Y + b.Y) / 2;
            float dx = b.X - a.X, dy = b.Y - a.Y;
            return new PointF(mx - dy * bend, my + dx * bend);
        }

        void Render(Graphics g, Size sz, bool snapshot)
        {
            if (_zoom == 1 && _anchorS == _anchorW) { RenderScene(g, sz, snapshot); return; }
            // Draw with every position moved to where the zoom puts it; sizes stay as they are.
            var saved = new List<KeyValuePair<Node, PointF>>();
            foreach (var n in _apps.Values.Concat(_dests.Values)) { saved.Add(new KeyValuePair<Node, PointF>(n, n.Pos)); n.Pos = Map(n.Pos); }
            var fz = _fizzles.Select(f => f.At).ToList();
            foreach (var f in _fizzles) f.At = Map(f.At);
            _screenSpace = true;
            try { RenderScene(g, sz, snapshot); }
            finally
            {
                _screenSpace = false;
                foreach (var kv in saved) kv.Key.Pos = kv.Value;
                for (int i = 0; i < _fizzles.Count && i < fz.Count; i++) _fizzles[i].At = fz[i];
                Geometry(sz);
            }
        }

        void RenderScene(Graphics g, Size sz, bool snapshot)
        {
            Geometry(sz);
            if (_screenSpace)
            {
                var c = Map(new PointF(_cx, _cy));
                _cx = c.X; _cy = c.Y;
                _rxOut *= _zoom; _ryOut *= _zoom; _rxIn *= _zoom; _ryIn *= _zoom;
            }
            Theme.Quality(g);
            g.Clear(Theme.Bg);
            DrawBackdrop(g, sz);

            bool empty = _dests.Count == 0 && _apps.Count == 0;

            // hub ("your PC") when several apps share the inner ring
            if (!_single && _apps.Count > 1)
            {
                foreach (var a in _apps.Values)
                    g.DrawLine(Theme.Pen(Theme.A(Theme.Accent, (int)(35 * a.Alpha)), Theme.F(1)), _cx, _cy, a.Pos.X, a.Pos.Y);
            }

            // links between apps and destinations that were active recently
            foreach (var p in _pairs.Values)
            {
                float age = _time - p.LastActive;
                if (age > 10) continue;
                float vis = Math.Min(p.App.Alpha, p.Dest.Alpha);
                int alpha = (int)((16 + 64 * Math.Max(0, 1 - age / 10)) * vis);
                var a = p.App.Pos; var b = p.Dest.Pos;
                var c = Control(a, b, p.Bend);
                var c1 = new PointF(a.X + 2f / 3 * (c.X - a.X), a.Y + 2f / 3 * (c.Y - a.Y));
                var c2 = new PointF(b.X + 2f / 3 * (c.X - b.X), b.Y + 2f / 3 * (c.Y - b.Y));
                g.DrawBezier(Theme.Pen(Theme.A(p.Color, alpha), Theme.F(1.1f)), a, c1, c2, b);
            }

            // the hovered or selected server: connect it to every app that ever used it
            Node focusDest = null;
            var hovered = HitTest(_mouse);
            if (!snapshot && hovered != null && !hovered.IsApp) focusDest = hovered;
            else if (_selectedDest != null) _dests.TryGetValue(_selectedDest, out focusDest);
            if (focusDest != null && focusDest.Dest != null)
            {
                var c = Categories.Get(focusDest.Dest.Cat).Color;
                foreach (var u in focusDest.Dest.Users)
                {
                    Node a;
                    if (!_apps.TryGetValue(u.Key, out a)) continue;
                    using (var dash = new Pen(Theme.A(c, 190), Theme.F(1.6f)) { DashPattern = new[] { 4f, 3f } })
                        g.DrawLine(dash, a.Pos, focusDest.Pos);
                    float rr = a.R + Theme.F(9);
                    g.DrawEllipse(Theme.Pen(Theme.A(c, 200), Theme.F(2f)), a.Pos.X - rr, a.Pos.Y - rr, rr * 2, rr * 2);
                }
                float dr = focusDest.R + Theme.F(7);
                g.DrawEllipse(Theme.Pen(Theme.A(Theme.Text, 220), Theme.F(1.8f)), focusDest.Pos.X - dr, focusDest.Pos.Y - dr, dr * 2, dr * 2);
            }

            // particles
            foreach (var p in _particles)
            {
                if (p.T < 0) continue;
                var a = p.Pair.App.Pos; var b = p.Pair.Dest.Pos;
                var c = Control(a, b, p.Pair.Bend);
                float t = p.Inbound ? 1 - p.T : p.T;
                float tt = p.Inbound ? Math.Min(1, t + 0.035f) : Math.Max(0, t - 0.035f);
                var pos = Bez(a, c, b, t);
                var trail = Bez(a, c, b, tt);
                float fade = Math.Min(1, Math.Min(p.T * 6, (1 - p.T) * 6)) * Math.Min(p.Pair.App.Alpha, p.Pair.Dest.Alpha);
                float s = p.Size;
                if (p.Inbound)
                {
                    g.FillEllipse(Theme.Brush(Theme.A(p.Color, (int)(70 * fade))), pos.X - s, pos.Y - s, s * 2, s * 2);
                    continue;
                }
                if (p.Blocked) fade = Math.Min(1, p.T * 6) * Math.Min(p.Pair.App.Alpha, p.Pair.Dest.Alpha);
                g.FillEllipse(Theme.Brush(Theme.A(p.Color, (int)(38 * fade))), pos.X - s * 2.6f, pos.Y - s * 2.6f, s * 5.2f, s * 5.2f);
                g.FillEllipse(Theme.Brush(Theme.A(p.Color, (int)(110 * fade))), trail.X - s * 0.75f, trail.Y - s * 0.75f, s * 1.5f, s * 1.5f);
                g.FillEllipse(Theme.Brush(Theme.A(Theme.Mix(p.Color, Color.White, 0.35f), (int)(240 * fade))), pos.X - s, pos.Y - s, s * 2, s * 2);
            }

            // blocked requests hitting the wall
            foreach (var f in _fizzles)
            {
                float k = f.T / 0.9f;
                float rad = Theme.F(4) + k * Theme.F(13);
                int alpha = (int)(230 * (1 - k));
                g.DrawEllipse(Theme.Pen(Theme.A(f.Color, alpha), Theme.F(1.8f)), f.At.X - rad, f.At.Y - rad, rad * 2, rad * 2);
                float xs = Theme.F(4.5f);
                var xp = Theme.Pen(Theme.A(Theme.Bad, alpha), Theme.F(2f));
                g.DrawLine(xp, f.At.X - xs, f.At.Y - xs, f.At.X + xs, f.At.Y + xs);
                g.DrawLine(xp, f.At.X - xs, f.At.Y + xs, f.At.X + xs, f.At.Y - xs);
            }

            // "new destination" pulse rings
            foreach (var r in _rings)
            {
                float t = r.T - r.Delay;
                if (t < 0) continue;
                float rad = r.At.R + t * Theme.F(34);
                int alpha = (int)(190 * Math.Max(0, 1 - t / 1.6f));
                g.DrawEllipse(Theme.Pen(Theme.A(r.Color, alpha), Theme.F(2f)), r.At.Pos.X - rad, r.At.Pos.Y - rad, rad * 2, rad * 2);
            }

            foreach (var n in _dests.Values) DrawDest(g, n, sz);
            if (!_single && _apps.Count > 1) DrawHub(g);
            foreach (var n in _apps.Values) DrawApp(g, n);

            if (_screenSpace)
            {
                // zoomed in: keep the title and legend readable over whatever is under them
                var top = new RectangleF(Theme.F(6), Theme.F(6), Math.Min(sz.Width * 0.55f, Theme.F(340)), Theme.F(52));
                Theme.FillRound(g, Theme.A(Theme.Bg, 225), top, Theme.F(8));
                float legendRight = _actionsVisible ? _actionsLeft : sz.Width - Theme.F(130);
                var bot = new RectangleF(Theme.F(6), sz.Height - Theme.F(46), Math.Max(Theme.F(100), legendRight - Theme.F(6)), Theme.F(40));
                Theme.FillRound(g, Theme.A(Theme.Bg, 225), bot, Theme.F(8));
            }
            DrawHud(g, sz, snapshot);
            DrawLegend(g, sz);
            if (!snapshot && Zoomed)
            {
                string zt = _zoomTarget.ToString(_zoomTarget >= 10 ? "0" : "0.0") + "×   scroll to zoom · drag to move · double-click to reset";
                float zw = Theme.W(g, zt, Theme.UiSmall) + Theme.F(20);
                var zr = new RectangleF(sz.Width - zw - Theme.F(14), sz.Height - Theme.F(36), zw, Theme.F(24));
                Theme.FillRound(g, Theme.A(Theme.PanelAlt, 230), zr, zr.Height / 2);
                Theme.DrawRound(g, Theme.A(Theme.Accent, 120), 1f, zr, zr.Height / 2);
                g.DrawString(zt, Theme.UiSmall, Theme.Brush(Theme.TextDim), zr, Theme.CenterMid);
            }
            if (empty) DrawEmpty(g, sz);
            if (_banner != null) DrawBanner(g, sz);
            if (Demo) g.DrawString("DEMO DATA", Theme.Stat, Theme.Brush(Theme.A(Theme.Warn, 60)), new RectangleF(0, Theme.F(snapshot ? 70 : 14), sz.Width - Theme.F(14), Theme.F(28)), Theme.Right);
            if (snapshot)
                g.DrawString("AllScope  ·  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"), Theme.UiSmall, Theme.Brush(Theme.TextFaint),
                    new RectangleF(0, sz.Height - Theme.F(22), sz.Width - Theme.F(14), Theme.F(18)), Theme.Right);
            else
            {
                _hover = HitTest(_mouse);
                if (_hover != null) DrawTooltip(g, _hover, sz);
            }
        }

        void DrawBackdrop(Graphics g, Size sz)
        {
            float gr = Math.Max(_rxOut, _ryOut) * 1.35f;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(_cx - gr, _cy - gr * (_ryOut / _rxOut), gr * 2, gr * 2 * (_ryOut / _rxOut));
                using (var pg = new PathGradientBrush(path) { CenterColor = Theme.Glow, SurroundColors = new[] { Theme.Bg } })
                    g.FillPath(pg, path);
            }
            var ringPen = Theme.Pen(Theme.A(Theme.Border, 190), 1f);
            foreach (float f in new[] { 1f, 0.71f, 0.42f })
                g.DrawEllipse(ringPen, _cx - _rxOut * f, _cy - _ryOut * f, _rxOut * 2 * f, _ryOut * 2 * f);
            var faint = Theme.Pen(Theme.A(Theme.Border, 90), 1f);
            g.DrawLine(faint, _cx - _rxOut, _cy, _cx + _rxOut, _cy);
            g.DrawLine(faint, _cx, _cy - _ryOut, _cx, _cy + _ryOut);

            // rotating sweep (off with reduced motion)
            if (Theme.ReducedMotion) return;
            float deg = (_time * 72f) % 360f;
            var rect = new RectangleF(_cx - _rxOut, _cy - _ryOut, _rxOut * 2, _ryOut * 2);
            for (int i = 0; i < 16; i++)
                g.FillPie(Theme.Brush(Theme.A(Theme.Accent, (int)(26 * (1 - i / 16f)))), rect.X, rect.Y, rect.Width, rect.Height, deg - (i + 1) * 2.5f, 2.5f);
            double rad = deg * Math.PI / 180;
            g.DrawLine(Theme.Pen(Theme.A(Theme.Accent, 70), Theme.F(1.2f)), _cx, _cy, _cx + (float)Math.Cos(rad) * _rxOut, _cy + (float)Math.Sin(rad) * _ryOut);
        }

        void DrawGlow(Graphics g, PointF c, float radius, Color color, int alpha)
        {
            if (radius < 1 || alpha <= 0) return;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(c.X - radius, c.Y - radius, radius * 2, radius * 2);
                using (var pg = new PathGradientBrush(path) { CenterColor = Theme.A(color, alpha), SurroundColors = new[] { Theme.A(color, 0) } })
                    g.FillPath(pg, path);
            }
        }

        void DrawDest(Graphics g, Node n, Size sz)
        {
            var d = n.Dest;
            if (d == null || n.Alpha <= 0.01f) return;
            var info = Categories.Get(d.Cat);
            bool more = d.Key == "__more";
            Color col = more ? Theme.TextFaint : d.Self ? Theme.Accent : info.Color;
            float a = n.Alpha;
            float r = n.R;
            DrawGlow(g, n.Pos, r * 2.7f, col, (int)((70 + n.Flash * 110) * a));
            g.FillEllipse(Theme.Brush(Theme.A(Theme.Mix(col, Theme.Bg, 0.25f), (int)(235 * a))), n.Pos.X - r, n.Pos.Y - r, r * 2, r * 2);
            g.FillEllipse(Theme.Brush(Theme.A(Color.White, (int)((40 + n.Flash * 120) * a))), n.Pos.X - r * 0.45f, n.Pos.Y - r * 0.45f, r * 0.9f, r * 0.9f);
            if (d.Blocked)
            {
                float rr = r + Theme.F(4);
                using (var dash = new Pen(Theme.A(Theme.Good, (int)(220 * a)), Theme.F(1.6f)) { DashPattern = new[] { 2.5f, 2f } })
                    g.DrawEllipse(dash, n.Pos.X - rr, n.Pos.Y - rr, rr * 2, rr * 2);
                g.DrawLine(Theme.Pen(Theme.A(Theme.Text, (int)(200 * a)), Theme.F(1.8f)), n.Pos.X - r * 0.75f, n.Pos.Y + r * 0.75f, n.Pos.X + r * 0.75f, n.Pos.Y - r * 0.75f);
            }
            else if (info.IsTracker && !more)
                g.DrawEllipse(Theme.Pen(Theme.A(Theme.Bad, (int)(200 * a)), Theme.F(1.5f)), n.Pos.X - r - Theme.F(3), n.Pos.Y - r - Theme.F(3), (r + Theme.F(3)) * 2, (r + Theme.F(3)) * 2);
            if (n == _hover) g.DrawEllipse(Theme.Pen(Theme.A(Theme.Text, 200), Theme.F(1.5f)), n.Pos.X - r - Theme.F(5), n.Pos.Y - r - Theme.F(5), (r + Theme.F(5)) * 2, (r + Theme.F(5)) * 2);

            // label, pushed outward from the centre
            float cos = (float)Math.Cos(n.Angle), sin = (float)Math.Sin(n.Angle);
            float gap = r + Theme.F(7) + (Math.Abs(sin) > 0.8f && n.Slot % 2 == 1 ? Theme.F(15) : 0);
            float lx = n.Pos.X + cos * gap, ly = n.Pos.Y + sin * gap;
            string title = d.Label.Length > 24 ? d.Label.Substring(0, 23) + "…" : d.Label;
            string sub = d.Blocked ? "BLOCKED  ↑ " + Theme.Bytes(d.Sent) : (more ? "" : (d.Self ? "ALLSCOPE" : info.Tag + (d.Guess ? "?" : "")) + "  ") + "↑ " + Theme.Bytes(d.Sent);
            var ts = g.MeasureString(title, Theme.UiSmallBold);
            var ss = g.MeasureString(sub, Theme.Tiny);
            float w = Math.Max(ts.Width, ss.Width);
            float h = ts.Height + ss.Height - Theme.F(3);
            float x0;
            if (cos > 0.25f) x0 = lx;
            else if (cos < -0.25f) x0 = lx - w;
            else x0 = lx - w / 2;
            float y0 = sin > 0.25f ? ly : sin < -0.25f ? ly - h : ly - h / 2;
            x0 = Math.Max(Theme.F(4), Math.Min(sz.Width - w - Theme.F(4), x0));
            y0 = Math.Max(Theme.F(4), Math.Min(sz.Height - h - Theme.F(4), y0));
            var align = cos > 0.25f ? Theme.Left : cos < -0.25f ? Theme.Right : Theme.Center;
            g.DrawString(title, Theme.UiSmallBold, Theme.Brush(Theme.A(Theme.Text, (int)(235 * a))), new RectangleF(x0, y0, w + 2, ts.Height), align);
            g.DrawString(sub, Theme.Tiny, Theme.Brush(Theme.A(d.Blocked ? Theme.Good : more ? Theme.TextDim : col, (int)(220 * a))), new RectangleF(x0, y0 + ts.Height - Theme.F(3), w + 2, ss.Height), align);
        }

        void DrawHub(Graphics g)
        {
            float r = Theme.F(15);
            var c = new PointF(_cx, _cy);
            DrawGlow(g, c, r * 3, Theme.Accent, 90);
            g.FillEllipse(Theme.Brush(Theme.PanelAlt), c.X - r, c.Y - r, r * 2, r * 2);
            g.DrawEllipse(Theme.Pen(Theme.Accent, Theme.F(2)), c.X - r, c.Y - r, r * 2, r * 2);
            g.DrawString("PC", Theme.TinyBold, Theme.Brush(Theme.Accent), new RectangleF(c.X - r, c.Y - r, r * 2, r * 2), Theme.CenterMid);
        }

        void DrawApp(Graphics g, Node n)
        {
            var app = n.App;
            if (app == null || n.Alpha <= 0.01f) return;
            float a = n.Alpha, r = n.R;
            var gc = Theme.GradeColor(app.Grade);
            DrawGlow(g, n.Pos, r * 2.2f, gc, (int)((55 + n.Flash * 60) * a));
            g.FillEllipse(Theme.Brush(Theme.A(Theme.PanelAlt, (int)(250 * a))), n.Pos.X - r, n.Pos.Y - r, r * 2, r * 2);
            g.DrawEllipse(Theme.Pen(Theme.A(gc, (int)(230 * a)), Theme.F(2.5f)), n.Pos.X - r, n.Pos.Y - r, r * 2, r * 2);
            if (app.Blocked)
            {
                float rr = r + Theme.F(6);
                using (var dash = new Pen(Theme.A(Theme.Good, (int)(230 * a)), Theme.F(2f)) { DashPattern = new[] { 3f, 2f } })
                    g.DrawEllipse(dash, n.Pos.X - rr, n.Pos.Y - rr, rr * 2, rr * 2);
            }
            float isz = r * 1.15f;
            var ir = new RectangleF(n.Pos.X - isz / 2, n.Pos.Y - isz / 2, isz, isz);
            if (app.Icon != null) g.DrawImage(app.Icon, ir);
            else
            {
                string ch = string.IsNullOrEmpty(app.Name) ? "?" : app.Name.Substring(0, 1).ToUpperInvariant();
                g.DrawString(ch, _single ? Theme.Stat : Theme.Big, Theme.Brush(Theme.A(Theme.Text, (int)(230 * a))), new RectangleF(n.Pos.X - r, n.Pos.Y - r, r * 2, r * 2 + Theme.F(1)), Theme.CenterMid);
            }
            // grade badge
            float br = Math.Max(Theme.F(8), r * 0.38f);
            var bc = new PointF(n.Pos.X + r * 0.74f, n.Pos.Y - r * 0.74f);
            g.FillEllipse(Theme.Brush(Theme.A(Theme.Bg, (int)(255 * a))), bc.X - br - 1, bc.Y - br - 1, br * 2 + 2, br * 2 + 2);
            g.FillEllipse(Theme.Brush(Theme.A(gc, (int)(255 * a))), bc.X - br, bc.Y - br, br * 2, br * 2);
            g.DrawString(app.Grade, Theme.TinyBold, Theme.Brush(Theme.A(Theme.Bg, (int)(255 * a))), new RectangleF(bc.X - br - 2, bc.Y - br, br * 2 + 4, br * 2 + Theme.F(1)), Theme.CenterMid);

            float ly = n.Pos.Y + r + Theme.F(5);
            var font = _single ? Theme.UiBold : Theme.UiSmallBold;
            g.DrawString(app.Name, font, Theme.Brush(Theme.A(Theme.Text, (int)(240 * a))), new RectangleF(n.Pos.X - Theme.F(90), ly, Theme.F(180), Theme.F(20)), Theme.Center);
            string rate = app.Blocked ? "INTERNET BLOCKED" : "↑ " + Theme.Rate(app.UpRate);
            g.DrawString(rate, Theme.Tiny, Theme.Brush(Theme.A(app.Blocked ? Theme.Good : Theme.Accent, (int)(220 * a))), new RectangleF(n.Pos.X - Theme.F(90), ly + Theme.F(_single ? 19 : 16), Theme.F(180), Theme.F(16)), Theme.Center);
        }

        void DrawHud(Graphics g, Size sz, bool snapshot)
        {
            float x = Theme.F(16), y = Theme.F(12);
            g.DrawString(Title, Theme.Big, Theme.Brush(Theme.Text), new RectangleF(x, y, sz.Width / 2f, Theme.F(24)), Theme.Left);
            var tsz = g.MeasureString(Title, Theme.Big);
            // LIVE / PAUSED pill
            float px = x + Math.Min(tsz.Width, sz.Width / 2f) + Theme.F(8), py = y + Theme.F(4);
            var pillCol = Live ? Theme.Good : Theme.Warn;
            var ps = g.MeasureString(Status, Theme.TinyBold);
            var pill = new RectangleF(px, py, ps.Width + Theme.F(20), Theme.F(17));
            Theme.FillRound(g, Theme.A(pillCol, 40), pill, pill.Height / 2);
            float pulse = Live && !snapshot ? 0.55f + 0.45f * (float)Math.Abs(Math.Sin(_time * 2.6)) : 1f;
            g.FillEllipse(Theme.Brush(Theme.A(pillCol, (int)(255 * pulse))), pill.X + Theme.F(6), pill.Y + pill.Height / 2 - Theme.F(3), Theme.F(6), Theme.F(6));
            g.DrawString(Status, Theme.TinyBold, Theme.Brush(pillCol), new RectangleF(pill.X + Theme.F(14), pill.Y, pill.Width - Theme.F(14), pill.Height), Theme.LeftMid);

            string rates = "↑ " + Theme.Rate(_up) + "     ↓ " + Theme.Rate(_down);
            g.DrawString(rates, Theme.Mono, Theme.Brush(Theme.TextDim), new RectangleF(x, y + Theme.F(26), sz.Width / 2f, Theme.F(18)), Theme.Left);
            _hudRight = Math.Max(pill.Right, x + Theme.W(g, rates, Theme.Mono)) + Theme.F(14);
        }

        void DrawLegend(Graphics g, Size sz)
        {
            var present = new HashSet<Category>();
            foreach (var n in _dests.Values) if (n.Dest != null && n.Dest.Key != "__more" && n.Alpha > 0.2f) present.Add(n.Dest.Cat);
            if (present.Count == 0) return;
            float x = Theme.F(16), y = sz.Height - Theme.F(22);
            float maxX = _actionsVisible ? _actionsLeft - Theme.F(10) : sz.Width - Theme.F(130);
            foreach (var info in Categories.All)
            {
                if (!present.Contains(info.Id)) continue;
                float w = Theme.F(12) + Theme.W(g, info.Short, Theme.Tiny) + Theme.F(14);
                if (x + w > maxX) { x = Theme.F(16); y -= Theme.F(16); }
                g.FillEllipse(Theme.Brush(info.Color), x, y + Theme.F(4), Theme.F(8), Theme.F(8));
                g.DrawString(info.Short, Theme.Tiny, Theme.Brush(Theme.TextDim), x + Theme.F(12), y);
                x += w;
            }
        }

        void DrawEmpty(Graphics g, Size sz)
        {
            var r1 = new RectangleF(0, _cy - Theme.F(30), sz.Width, Theme.F(24));
            g.DrawString(EmptyMessage, Theme.Big, Theme.Brush(Theme.TextDim), r1, Theme.Center);
            var r2 = new RectangleF(sz.Width * 0.15f, _cy - Theme.F(4), sz.Width * 0.7f, Theme.F(40));
            using (var sf = new StringFormat { Alignment = StringAlignment.Center })
                g.DrawString(EmptyHint, Theme.UiSmall, Theme.Brush(Theme.TextFaint), r2, sf);
        }

        void DrawBanner(Graphics g, Size sz)
        {
            var b = _banner;
            float a = b.T < 0.35f ? b.T / 0.35f : b.T > 5.3f ? Math.Max(0, (6f - b.T) / 0.7f) : 1f;
            float slide = (1 - Math.Min(1, b.T / 0.35f)) * Theme.F(-16);
            var ts = g.MeasureString(b.Title, Theme.TinyBold);
            var xs = g.MeasureString(b.Text, Theme.UiBold);
            float w = Math.Min(sz.Width - Theme.F(40), Math.Max(ts.Width, xs.Width) + Theme.F(48));
            float h = Theme.F(48);
            float bx = Math.Max((sz.Width - w) / 2, _hudRight);
            if (bx + w > sz.Width - Theme.F(12)) w = Math.Max(Theme.F(160), sz.Width - Theme.F(12) - bx);
            var r = new RectangleF(bx, Theme.F(12) + slide, w, h);
            Theme.FillRound(g, Theme.A(Theme.Mix(Theme.Panel, b.Color, 0.12f), (int)(245 * a)), r, Theme.F(10));
            Theme.DrawRound(g, Theme.A(b.Color, (int)(230 * a)), Theme.F(1.5f), r, Theme.F(10));
            float ix = r.X + Theme.F(14), iy = r.Y + h / 2;
            float pr = Theme.F(5) + Theme.F(3) * (float)Math.Abs(Math.Sin(b.T * 5));
            g.FillEllipse(Theme.Brush(Theme.A(b.Color, (int)(90 * a))), ix - pr, iy - pr, pr * 2, pr * 2);
            g.FillEllipse(Theme.Brush(Theme.A(b.Color, (int)(255 * a))), ix - Theme.F(4), iy - Theme.F(4), Theme.F(8), Theme.F(8));
            g.DrawString(b.Title, Theme.TinyBold, Theme.Brush(Theme.A(b.Color, (int)(255 * a))), new RectangleF(r.X + Theme.F(28), r.Y + Theme.F(7), r.Width - Theme.F(36), Theme.F(16)), Theme.Left);
            g.DrawString(b.Text, Theme.UiBold, Theme.Brush(Theme.A(Theme.Text, (int)(255 * a))), new RectangleF(r.X + Theme.F(28), r.Y + Theme.F(22), r.Width - Theme.F(36), Theme.F(20)), Theme.Left);
        }

        void DrawTooltip(Graphics g, Node n, Size sz)
        {
            var lines = new List<KeyValuePair<string, Color>>();
            string title;
            Color accent;
            string desc = null;
            if (n.IsApp)
            {
                var a = n.App;
                title = a.Name;
                accent = Theme.GradeColor(a.Grade);
                lines.Add(new KeyValuePair<string, Color>("Privacy grade " + a.Grade + (a.Trackers > 0 ? "  ·  " + a.Trackers + (a.Trackers == 1 ? " tracker" : " trackers") : ""), accent));
                lines.Add(new KeyValuePair<string, Color>("Sent ↑ " + Theme.Bytes(a.Sent) + "   Received ↓ " + Theme.Bytes(a.Recv), Theme.TextDim));
                lines.Add(new KeyValuePair<string, Color>("Right now ↑ " + Theme.Rate(a.UpRate), Theme.TextDim));
                lines.Add(new KeyValuePair<string, Color>(_single ? "Click to go back to all games · right-click for actions" : "Click to focus · right-click for actions", Theme.TextFaint));
            }
            else
            {
                var d = n.Dest;
                var info = Categories.Get(d.Cat);
                title = d.Label;
                accent = d.Key == "__more" ? Theme.TextDim : info.Color;
                if (d.Self) accent = Theme.Accent;
                if (d.Key != "__more") lines.Add(new KeyValuePair<string, Color>(d.Self ? "AllScope's own connection" : info.Label + (d.Guess ? " (best guess)" : ""), accent));
                lines.Add(new KeyValuePair<string, Color>("Sent ↑ " + Theme.Bytes(d.Sent) + "   Received ↓ " + Theme.Bytes(d.Recv), Theme.TextDim));
                if (d.Users.Count > 0)
                {
                    lines.Add(new KeyValuePair<string, Color>("Used by:", Theme.TextFaint));
                    foreach (var u in d.Users.Take(5)) lines.Add(new KeyValuePair<string, Color>("•  " + u.Value, Theme.Accent));
                    if (d.Users.Count > 5) lines.Add(new KeyValuePair<string, Color>("   +" + (d.Users.Count - 5) + " more", Theme.TextFaint));
                }
                if (!string.IsNullOrEmpty(d.Hosts)) lines.Add(new KeyValuePair<string, Color>(d.Hosts, Theme.TextFaint));
                desc = d.Key == "__more" || d.Self ? d.Note : info.Description;
            }
            float w = Theme.F(310);
            float pad = Theme.F(12);
            float h = pad + Theme.F(20);
            foreach (var l in lines) h += g.MeasureString(l.Key, Theme.UiSmall, (int)(w - pad * 2)).Height;
            SizeF dsz = SizeF.Empty;
            if (desc != null) { dsz = g.MeasureString(desc, Theme.UiSmall, (int)(w - pad * 2)); h += dsz.Height + Theme.F(6); }
            h += pad - Theme.F(2);
            float x = _mouse.X + Theme.F(16), y = _mouse.Y + Theme.F(12);
            if (x + w > sz.Width - 4) x = _mouse.X - w - Theme.F(12);
            if (y + h > sz.Height - 4) y = sz.Height - h - 4;
            var r = new RectangleF(x, y, w, h);
            Theme.FillRound(g, Theme.A(Theme.PanelAlt, 248), r, Theme.F(8));
            Theme.DrawRound(g, Theme.A(accent, 150), 1f, r, Theme.F(8));
            float cy = y + pad;
            g.DrawString(title, Theme.UiBold, Theme.Brush(Theme.Text), new RectangleF(x + pad, cy - Theme.F(2), w - pad * 2, Theme.F(20)), Theme.Left);
            cy += Theme.F(20);
            foreach (var l in lines)
            {
                var ls = g.MeasureString(l.Key, Theme.UiSmall, (int)(w - pad * 2));
                g.DrawString(l.Key, Theme.UiSmall, Theme.Brush(l.Value), new RectangleF(x + pad, cy, w - pad * 2, ls.Height + 2));
                cy += ls.Height;
            }
            if (desc != null)
            {
                cy += Theme.F(6);
                g.DrawString(desc, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(x + pad, cy, w - pad * 2, dsz.Height + 2));
            }
        }
    }
}
