using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>Traffic to one country, as the globe shows it.</summary>
    internal sealed class GlobePlace
    {
        public string Code;
        public long Sent, Recv;
        public Category Cat;          // the kind of company most of the bytes went to
        public bool Trackers;
        public int Apps;
        public List<KeyValuePair<string, long>> Companies = new List<KeyValuePair<string, long>>();
        /// <summary>The apps whose servers are in this country, busiest first (key, name, bytes).</summary>
        public List<Tuple<string, string, long>> AppList = new List<Tuple<string, string, long>>();
        public long Bytes { get { return Sent + Recv; } }
    }

    /// <summary>Country outlines (Natural Earth 1:110m, public domain, via world-atlas), embedded as res/geo.bin.</summary>
    internal static class WorldMap
    {
        internal sealed class Shape
        {
            public string Code, Name;
            public double Lon, Lat;
            public double[] Vec;                          // centroid as a unit vector
            public readonly List<Ring> Rings = new List<Ring>();
        }

        /// <summary>One outline: x,y,z per point, and which way round it goes seen from outside the globe.</summary>
        internal sealed class Ring
        {
            public double[] V;
            public bool Ccw;
        }

        public static readonly List<Ring> Land = new List<Ring>();
        public static readonly Dictionary<string, Shape> Countries = new Dictionary<string, Shape>(StringComparer.OrdinalIgnoreCase);
        public static bool Loaded;

        static WorldMap()
        {
            try
            {
                using (var s = typeof(WorldMap).Assembly.GetManifestResourceStream("AllScope.geo.bin"))
                    if (s != null) Read(s);
            }
            catch (Exception ex) { Log.Write("WorldMap: " + ex.Message); }
        }

        static void Read(Stream s)
        {
            var r = new BinaryReader(s, Encoding.UTF8);
            if (new string(r.ReadChars(4)) != "AGEO" || r.ReadInt32() != 1) return;
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) Land.Add(ReadRing(r));
            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string code = Encoding.ASCII.GetString(r.ReadBytes(2));
                string name = Encoding.UTF8.GetString(r.ReadBytes(r.ReadByte()));
                double lon = r.ReadInt16() / 100.0, lat = r.ReadInt16() / 100.0;
                int rings = r.ReadInt32();
                Shape sh;
                if (!Countries.TryGetValue(code, out sh)) { sh = new Shape { Code = code, Name = name, Lon = lon, Lat = lat, Vec = Vec(lon, lat) }; Countries[code] = sh; }
                for (int k = 0; k < rings; k++) sh.Rings.Add(ReadRing(r));
            }
            Loaded = Countries.Count > 100;
        }

        static Ring ReadRing(BinaryReader r)
        {
            int n = r.ReadInt32();
            var v = new double[n * 3];
            double mx = 0, my = 0, mz = 0;
            for (int i = 0; i < n; i++)
            {
                double lon = r.ReadInt16() / 100.0 * Math.PI / 180, lat = r.ReadInt16() / 100.0 * Math.PI / 180;
                double cl = Math.Cos(lat);
                v[i * 3] = cl * Math.Cos(lon); v[i * 3 + 1] = cl * Math.Sin(lon); v[i * 3 + 2] = Math.Sin(lat);
                mx += v[i * 3]; my += v[i * 3 + 1]; mz += v[i * 3 + 2];
            }
            return new Ring { V = v, Ccw = Orientation(v, mx, my, mz) > 0 };
        }

        /// <summary>
        /// Signed area of a ring drawn flat around its own middle, seen from outside the globe
        /// (positive = anticlockwise). Every outline here is smaller than half the world, so this is reliable.
        /// </summary>
        public static double Orientation(double[] v, double mx, double my, double mz)
        {
            double l = Math.Sqrt(mx * mx + my * my + mz * mz);
            if (l < 1e-12) return 0;
            mx /= l; my /= l; mz /= l;
            // tangent frame (e, n) at the middle, right-handed with the outward normal
            double ex = -my, ey = mx, ez = 0;                 // z × m
            double el = Math.Sqrt(ex * ex + ey * ey);
            if (el < 1e-9) { ex = 1; ey = 0; el = 1; }
            ex /= el; ey /= el;
            double nx = my * ez - mz * ey, ny = mz * ex - mx * ez, nz = mx * ey - my * ex;   // m × e
            int n = v.Length / 3;
            double area = 0, px = 0, py = 0;
            for (int i = 0; i <= n; i++)
            {
                int k = i % n;
                double x = v[k * 3] * ex + v[k * 3 + 1] * ey + v[k * 3 + 2] * ez;
                double y = v[k * 3] * nx + v[k * 3 + 1] * ny + v[k * 3 + 2] * nz;
                if (i > 0) area += px * y - x * py;
                px = x; py = y;
            }
            return area / 2;
        }

        public static double[] Vec(double lonDeg, double latDeg)
        {
            double lon = lonDeg * Math.PI / 180, lat = latDeg * Math.PI / 180, cl = Math.Cos(lat);
            return new[] { cl * Math.Cos(lon), cl * Math.Sin(lon), Math.Sin(lat) };
        }

        public static string NameOf(string code)
        {
            if (code == null) return "Unknown";
            Shape sh;
            if (Countries.TryGetValue(code, out sh)) return sh.Name;
            try { return new System.Globalization.RegionInfo(code).EnglishName; } catch { return code; }
        }

        /// <summary>Great-circle distance in km.</summary>
        public static double Km(double[] a, double[] b)
        {
            double d = a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
            return Math.Acos(Math.Max(-1, Math.Min(1, d))) * 6371;
        }
    }

    /// <summary>
    /// The globe: your country, and an arc to every country your apps' servers sit in.
    /// Arc thickness is how much data went there; colour is the kind of company; dots fly along
    /// them as data moves (out from you, and dimmer, back in). Drag to spin, wheel to zoom.
    /// </summary>
    internal sealed class GlobeView : Control
    {
        sealed class Arc
        {
            public GlobePlace Place;
            public WorldMap.Shape Shape;
            public double[] A, B;          // unit vectors: home, destination
            public double Omega;           // angle between them
            public bool Domestic;
            public float Alpha, Width, Flash;
            public bool Dying;
            public Color Color;
        }

        sealed class Dot { public Arc Arc; public float T, Speed, Size; public bool Inbound; public Color Color; }
        sealed class Ring { public PointF At; public float T; public Color Color; public string Code; }

        const int MaxArcs = 60;
        const int MaxDots = 320;
        const int Segs = 48;

        readonly Dictionary<string, Arc> _arcs = new Dictionary<string, Arc>();
        readonly List<Dot> _dots = new List<Dot>();
        readonly List<Ring> _rings = new List<Ring>();
        readonly Random _rng = new Random();
        float _time;
        double _up, _down;
        long _unknown;

        // view
        double _lon = 0, _lat = 20, _flyLon, _flyLat, _fromLon, _fromLat;
        float _fly = -1;                // >= 0 while flying to a place
        double _spin;
        float _scale = 1, _targetScale = 1;
        bool _userMoved;
        double _idle = 99;
        double[] _c, _east, _north;     // view frame
        float _cx, _cy, _R;

        // mouse
        Point _mouse = new Point(-1000, -1000), _down0;
        bool _dragging, _pressed;
        double _dragLon, _dragLat;
        string _hover;
        readonly List<KeyValuePair<string, RectangleF>> _hitDots = new List<KeyValuePair<string, RectangleF>>();
        RectangleF _attribRect;

        public string Home = "US";
        public string Title = "All apps";
        public string Status = "LIVE";
        public bool Live = true;
        public bool ShowInbound = true;
        public bool Demo;
        public string EmptyMessage = "Waiting for network activity...";

        public event EventHandler ZoomChanged;
        public event Action<string> HomeChanged;        // the user picked a new home country
        public event Action DownloadRequested;
        /// <summary>The user picked one of a country's apps from the right-click menu (app key).</summary>
        public event Action<string> AppPicked;
        List<GlobePlace> _model = new List<GlobePlace>();

        public readonly FlatButton DownloadButton = new FlatButton("Download the country list") { Visible = false };
        public const float MaxZoom = 4f;
        public float Zoom { get { return _targetScale; } }
        public bool Zoomed { get { return _targetScale > 1.01f || _userMoved; } }

        public GlobeView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            DownloadButton.BackColor = Theme.PanelAlt;
            DownloadButton.On = true;
            DownloadButton.Click += (s, e) => { var h = DownloadRequested; if (h != null) h(); };
            Controls.Add(DownloadButton);
            Frame();
        }

        // ------------------------------------------------------------------ data in

        public void SetHome(string code)
        {
            if (code == null || !WorldMap.Countries.ContainsKey(code)) code = "US";
            bool changed = code != Home;
            Home = code;
            var h = WorldMap.Countries[code];
            foreach (var a in _arcs.Values) Route(a);
            if (changed || !_userMoved) { _lon = h.Lon; _lat = Clamp(h.Lat * 0.6 + 8, -60, 60); _userMoved = false; Frame(); }
            Invalidate();
        }

        public void SetModel(List<GlobePlace> places, long unknownBytes, double up, double down)
        {
            _up = up; _down = down; _unknown = unknownBytes;
            _model = places;
            var keep = new HashSet<string>();
            long max = 1;
            foreach (var p in places) if (p.Bytes > max) max = p.Bytes;
            foreach (var p in places.OrderByDescending(x => x.Bytes).Take(MaxArcs))
            {
                WorldMap.Shape sh;
                if (p.Code == null || !WorldMap.Countries.TryGetValue(p.Code, out sh)) continue;
                keep.Add(p.Code);
                Arc a;
                if (!_arcs.TryGetValue(p.Code, out a)) { a = new Arc { Shape = sh, Flash = 1 }; _arcs[p.Code] = a; a.Place = p; Route(a); }
                a.Place = p;
                a.Dying = false;
                a.Color = Categories.Get(p.Cat).Color;
                float f = (float)(Math.Log(1 + p.Bytes) / Math.Log(1 + max));
                a.Width = Theme.F(1.1f) + Theme.F(3.2f) * f * f;
            }
            foreach (var a in _arcs.Values) if (!keep.Contains(a.Shape.Code)) a.Dying = true;
            if (_hover != null && !_arcs.ContainsKey(_hover) && !WorldMap.Countries.ContainsKey(_hover)) _hover = null;
        }

        void Route(Arc a)
        {
            var home = WorldMap.Countries.ContainsKey(Home) ? WorldMap.Countries[Home] : null;
            a.A = home != null ? home.Vec : WorldMap.Vec(0, 0);
            a.B = a.Shape.Vec;
            a.Domestic = a.Shape.Code == Home;
            a.Omega = Math.Acos(Math.Max(-1, Math.Min(1, Dot3(a.A, a.B))));
            if (a.Omega < 0.02) a.Domestic = true;
        }

        /// <summary>Data just moved to or from a country: send a dot along its arc.</summary>
        public void Pulse(string code, Category cat, long sent, long recv)
        {
            if (code == null || Theme.ReducedMotion) return;
            Arc a;
            if (!_arcs.TryGetValue(code, out a) || a.Dying) return;
            a.Flash = Math.Min(1, a.Flash + 0.25f);
            if (_dots.Count >= MaxDots) return;
            var col = Categories.Get(cat).Color;
            if (sent > 0 && _rng.NextDouble() < Math.Min(1, 0.25 + sent / 6000.0)) AddDot(a, false, col, sent);
            if (ShowInbound && recv > 0 && _rng.NextDouble() < Math.Min(0.8, 0.12 + recv / 40000.0)) AddDot(a, true, col, recv);
        }

        void AddDot(Arc a, bool inbound, Color col, long bytes)
        {
            float dur = a.Domestic ? 0.6f : (float)(0.9 + a.Omega * 0.55);
            _dots.Add(new Dot
            {
                Arc = a, Inbound = inbound, Color = col, T = 0,
                Speed = 1f / dur * (0.85f + (float)_rng.NextDouble() * 0.3f),
                Size = Theme.F(inbound ? 1.8f : 2.4f) + Theme.F(1.6f) * (float)Math.Min(1, Math.Log10(1 + bytes) / 5)
            });
        }

        public void Reset()
        {
            _arcs.Clear(); _dots.Clear(); _rings.Clear(); _hover = null;
            Invalidate();
        }

        // ------------------------------------------------------------------ animation

        public void Advance(float dt)
        {
            if (dt > 0.25f) dt = 0.25f;
            _time += dt;
            _idle += dt;
            if (_fly >= 0)
            {
                _fly = Math.Min(1, _fly + dt * 1.6f);
                double k = 1 - Math.Pow(1 - _fly, 3);   // ease out
                _lon = LerpLon(_fromLon, _flyLon, k);
                _lat = _fromLat + (_flyLat - _fromLat) * k;
                if (_fly >= 1) _fly = -1;
            }
            else if (!Theme.ReducedMotion && !_pressed && _hover == null && _idle > 6 && !Demo)
            {
                // a slow spin while nobody's using it, in steps of about half a pixel so the globe
                // picture is redrawn ~20 times a second instead of every frame
                _spin += dt * 2.2;
                double step = Math.Max(0.05, 0.5 / Math.Max(60, _R) * 180 / Math.PI);
                if (_spin >= step) { _lon = Norm(_lon + _spin); _spin = 0; }
            }
            float zs = Math.Min(1, dt * 10);
            _scale += (_targetScale - _scale) * zs;
            if (Math.Abs(_targetScale - _scale) < 0.002f) _scale = _targetScale;
            Frame();

            foreach (var a in _arcs.Values)
            {
                a.Alpha = a.Dying ? Math.Max(0, a.Alpha - dt * 1.5f) : Math.Min(1, a.Alpha + dt * 1.8f);
                a.Flash = Math.Max(0, a.Flash - dt * 0.8f);
            }
            foreach (var k in _arcs.Where(kv => kv.Value.Dying && kv.Value.Alpha <= 0).Select(kv => kv.Key).ToList()) _arcs.Remove(k);

            for (int i = _dots.Count - 1; i >= 0; i--)
            {
                var d = _dots[i];
                d.T += d.Speed * dt;
                if (d.T >= 1 || !_arcs.ContainsKey(d.Arc.Shape.Code))
                {
                    if (d.T >= 1 && !d.Inbound && _rings.Count < 40) _rings.Add(new Ring { Code = d.Arc.Shape.Code, Color = d.Color });
                    _dots.RemoveAt(i);
                }
            }
            for (int i = _rings.Count - 1; i >= 0; i--) { _rings[i].T += dt; if (_rings[i].T > 1.1f) _rings.RemoveAt(i); }
        }

        // ------------------------------------------------------------------ projection

        void Frame()
        {
            double lon = _lon * Math.PI / 180, lat = _lat * Math.PI / 180;
            _c = new[] { Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat) };
            _east = new[] { -Math.Sin(lon), Math.Cos(lon), 0 };
            _north = new[] { -Math.Sin(lat) * Math.Cos(lon), -Math.Sin(lat) * Math.Sin(lon), Math.Cos(lat) };
        }

        void Geometry(Size sz)
        {
            float top = Theme.F(58), bottom = Theme.F(30);
            float avail = Math.Max(Theme.F(80), Math.Min(sz.Width - Theme.F(40), sz.Height - top - bottom));
            _R = avail * 0.5f * _scale;
            _cx = sz.Width / 2f;
            _cy = top + (sz.Height - top - bottom) / 2f;
        }

        static double Dot3(double[] a, double[] b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }

        /// <summary>Screen position of a point given as x,y,z (any length); depth &gt;= 0 means the side facing you.</summary>
        PointF Project(double x, double y, double z, out double depth)
        {
            depth = x * _c[0] + y * _c[1] + z * _c[2];
            double ex = x * _east[0] + y * _east[1], ny = x * _north[0] + y * _north[1] + z * _north[2];
            return new PointF(_cx + (float)(ex * _R), _cy - (float)(ny * _R));
        }

        sealed class Run { public List<PointF> Pts = new List<PointF>(); public double In, Out; public bool Used; }

        double AngleOf(double x, double y, double z)
        {
            double ex = x * _east[0] + y * _east[1], ny = x * _north[0] + y * _north[1] + z * _north[2];
            return Math.Atan2(ny, ex);
        }

        PointF OnLimb(double angle) { return new PointF(_cx + (float)(Math.Cos(angle) * _R), _cy - (float)(Math.Sin(angle) * _R)); }

        /// <summary>
        /// The part of a closed outline that faces you, as one or more polygons. Where the outline goes round
        /// the back, the polygon follows the edge of the globe instead, on the side the land is on (known
        /// from which way round the outline runs). Empty when none of it faces you.
        /// </summary>
        List<PointF[]> Clip(WorldMap.Ring ring)
        {
            var result = new List<PointF[]>();
            var v = ring.V;
            int n = v.Length / 3;
            if (n < 3) return result;
            var depth = new double[n];
            int visible = 0;
            for (int i = 0; i < n; i++) { depth[i] = v[i * 3] * _c[0] + v[i * 3 + 1] * _c[1] + v[i * 3 + 2] * _c[2]; if (depth[i] >= 0) visible++; }
            if (visible == 0) return result;
            if (visible == n)
            {
                var all = new PointF[n];
                double d;
                for (int i = 0; i < n; i++) all[i] = Project(v[i * 3], v[i * 3 + 1], v[i * 3 + 2], out d);
                result.Add(all);
                return result;
            }
            // start just before a point where the outline comes round to the front
            int s0 = -1;
            for (int i = 0; i < n; i++) if (depth[i] < 0 && depth[(i + 1) % n] >= 0) { s0 = i; break; }
            if (s0 < 0) return result;
            var runs = new List<Run>();
            Run cur = null;
            for (int k = 0; k < n; k++)
            {
                int a = (s0 + k) % n, b = (a + 1) % n;
                bool va = depth[a] >= 0, vb = depth[b] >= 0;
                double dd;
                if (va != vb)
                {
                    double t = depth[a] / (depth[a] - depth[b]);
                    double qx = v[a * 3] + (v[b * 3] - v[a * 3]) * t, qy = v[a * 3 + 1] + (v[b * 3 + 1] - v[a * 3 + 1]) * t, qz = v[a * 3 + 2] + (v[b * 3 + 2] - v[a * 3 + 2]) * t;
                    double ang = AngleOf(qx, qy, qz);
                    if (vb) { cur = new Run { In = ang }; cur.Pts.Add(OnLimb(ang)); cur.Pts.Add(Project(v[b * 3], v[b * 3 + 1], v[b * 3 + 2], out dd)); }
                    else if (cur != null) { cur.Pts.Add(OnLimb(ang)); cur.Out = ang; runs.Add(cur); cur = null; }
                }
                else if (va && cur != null) cur.Pts.Add(Project(v[b * 3], v[b * 3 + 1], v[b * 3 + 2], out dd));
            }
            if (runs.Count == 0) return result;
            // join each exit to the next entry along the edge, going round the way the land lies
            double dir = ring.Ccw ? 1 : -1;
            const double TwoPi = Math.PI * 2;
            foreach (var r0 in runs)
            {
                if (r0.Used) continue;
                var poly = new List<PointF>();
                var r = r0;
                for (int guard = 0; guard <= runs.Count; guard++)
                {
                    r.Used = true;
                    poly.AddRange(r.Pts);
                    Run next = null;
                    double best = double.MaxValue;
                    foreach (var c in runs)
                    {
                        if (c.Used && c != r0) continue;
                        double gap = dir > 0 ? c.In - r.Out : r.Out - c.In;
                        gap = ((gap % TwoPi) + TwoPi) % TwoPi;
                        if (gap < best) { best = gap; next = c; }
                    }
                    if (next == null) break;
                    int steps = (int)Math.Ceiling(best / (Math.PI / 36));
                    for (int i = 1; i < steps; i++) poly.Add(OnLimb(r.Out + dir * best * i / steps));
                    if (next == r0) break;
                    r = next;
                }
                if (poly.Count >= 3) result.Add(poly.ToArray());
            }
            return result;
        }

        /// <summary>Visible stretches of a ring's outline (for borders): only the parts facing you.</summary>
        void Outline(Graphics g, Pen pen, WorldMap.Ring ring, List<PointF> buf) { Outline(g, pen, ring.V, buf); }

        /// <summary>Adds the parts of a line facing you to a path (one draw call for all of them is much faster).</summary>
        void AddVisible(GraphicsPath path, double[] v, List<PointF> buf, bool closed)
        {
            buf.Clear();
            int n = v.Length / 3, end = closed ? n : n - 1;
            for (int i = 0; i <= end; i++)
            {
                int k = i % n;
                double d;
                var p = Project(v[k * 3], v[k * 3 + 1], v[k * 3 + 2], out d);
                if (d >= 0) buf.Add(p);
                else { if (buf.Count >= 2) { path.StartFigure(); path.AddLines(buf.ToArray()); } buf.Clear(); }
            }
            if (buf.Count >= 2) { path.StartFigure(); path.AddLines(buf.ToArray()); }
        }

        void Outline(Graphics g, Pen pen, double[] v, List<PointF> buf)
        {
            buf.Clear();
            int n = v.Length / 3;
            for (int i = 0; i <= n; i++)
            {
                int k = i % n;
                double d;
                var p = Project(v[k * 3], v[k * 3 + 1], v[k * 3 + 2], out d);
                if (d >= 0) buf.Add(p);
                else { if (buf.Count >= 2) g.DrawLines(pen, buf.ToArray()); buf.Clear(); }
            }
            if (buf.Count >= 2) g.DrawLines(pen, buf.ToArray());
        }

        /// <summary>Point s (0..1) along an arc, lifted off the surface in the middle. Visible when in front or sticking out past the edge.</summary>
        PointF ArcPoint(Arc a, double s, out bool visible)
        {
            double w = a.Omega, sw = Math.Sin(w);
            double ka, kb;
            if (sw < 1e-6) { ka = 1 - s; kb = s; }
            else { ka = Math.Sin((1 - s) * w) / sw; kb = Math.Sin(s * w) / sw; }
            double lift = 1 + (0.03 + 0.20 * w / Math.PI) * Math.Sin(Math.PI * s);
            double x = (ka * a.A[0] + kb * a.B[0]) * lift, y = (ka * a.A[1] + kb * a.B[1]) * lift, z = (ka * a.A[2] + kb * a.B[2]) * lift;
            double d;
            var p = Project(x, y, z, out d);
            float dx = p.X - _cx, dy = p.Y - _cy;
            visible = d >= 0 || dx * dx + dy * dy > _R * _R;
            return p;
        }

        // ------------------------------------------------------------------ mouse

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left) return;
            _pressed = true; _dragging = false; _down0 = e.Location; _dragLon = _lon; _dragLat = _lat; _fly = -1; _idle = 0;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouse = e.Location;
            _idle = 0;
            if (_pressed)
            {
                int dx = e.X - _down0.X, dy = e.Y - _down0.Y;
                if (!_dragging && dx * dx + dy * dy > Theme.S(4) * Theme.S(4)) _dragging = true;
                if (_dragging)
                {
                    double k = 180 / Math.PI / Math.Max(40, _R);
                    _lon = Norm(_dragLon - dx * k);
                    _lat = Clamp(_dragLat + dy * k, -80, 80);
                    Frame();
                    if (Cursor != Cursors.SizeAll) Cursor = Cursors.SizeAll;
                    if (!_userMoved) { _userMoved = true; var h = ZoomChanged; if (h != null) h(this, EventArgs.Empty); }
                }
            }
            else
            {
                string was = _hover;
                _hover = HitTest(e.Location);
                Cursor = _attribRect.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
                if (was != _hover) Invalidate();
            }
            if (Demo) Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right) { RightClick(e.Location); return; }
            if (e.Button != MouseButtons.Left) return;
            bool click = _pressed && !_dragging;
            _pressed = false; _dragging = false;
            Cursor = Cursors.Default;
            if (!click) return;
            if (_attribRect.Contains(e.Location)) { Open(GeoIp.AttributionUrl); return; }
            string code = HitTest(e.Location);
            WorldMap.Shape sh;
            if (code != null && WorldMap.Countries.TryGetValue(code, out sh)) FlyTo(sh.Lon, Clamp(sh.Lat, -60, 60));
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && HitTest(e.Location) == null) ResetZoom();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ZoomBy(e.Delta > 0 ? 1.25f : 1 / 1.25f);
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _mouse = new Point(-1000, -1000); _hover = null; Invalidate(); }

        void RightClick(Point at)
        {
            string code = HitTest(at);
            var m = DarkMenus.New();
            var place = code == null ? null : _model.FirstOrDefault(p => p.Code == code);
            if (place != null && place.AppList.Count > 0)
            {
                var head = DarkMenus.Item("Apps using servers in " + WorldMap.NameOf(code), null);
                head.Enabled = false;
                m.Items.Add(head);
                foreach (var a in place.AppList.Take(12))
                {
                    string key = a.Item1;
                    m.Items.Add(DarkMenus.Item("   " + a.Item2.Replace("&", "&&") + "   ·   " + Theme.Bytes(a.Item3), () => { var h = AppPicked; if (h != null) h(key); }));
                }
                if (place.AppList.Count > 12) { var more = DarkMenus.Item("   +" + (place.AppList.Count - 12) + " more", null); more.Enabled = false; m.Items.Add(more); }
                m.Items.Add(new ToolStripSeparator());
            }
            else if (code != null)
            {
                var none = DarkMenus.Item("No app's servers are in " + WorldMap.NameOf(code) + (Home == code ? "" : " right now"), null);
                none.Enabled = false;
                m.Items.Add(none);
                m.Items.Add(new ToolStripSeparator());
            }
            if (code != null && code != Home)
            {
                string c = code;
                m.Items.Add(DarkMenus.Item("Make " + WorldMap.NameOf(code) + " my home country", () => { var h = HomeChanged; if (h != null) h(c); }));
            }
            m.Items.Add(DarkMenus.Item("Back to my country", ResetZoom));
            m.Items.Add(DarkMenus.Item("About the country data (DB-IP)…", () => Open(GeoIp.AttributionUrl)));
            m.Show(this, at);
        }

        static void Open(string url) { try { System.Diagnostics.Process.Start(url); } catch { } }

        public void ZoomBy(float f)
        {
            _targetScale = Math.Max(1f, Math.Min(MaxZoom, _targetScale * f));
            var h = ZoomChanged; if (h != null) h(this, EventArgs.Empty);
            Invalidate();
        }

        public void ResetZoom()
        {
            _targetScale = 1;
            _userMoved = false;
            WorldMap.Shape sh;
            if (WorldMap.Countries.TryGetValue(Home, out sh)) FlyTo(sh.Lon, Clamp(sh.Lat * 0.6 + 8, -60, 60));
            _userMoved = false;
            var h = ZoomChanged; if (h != null) h(this, EventArgs.Empty);
        }

        void FlyTo(double lon, double lat)
        {
            _fromLon = _lon; _fromLat = _lat; _flyLon = lon; _flyLat = lat; _fly = 0; _idle = 0; _userMoved = true;
            if (Theme.ReducedMotion || Demo) { _lon = lon; _lat = lat; _fly = -1; Frame(); }
            Invalidate();
        }

        /// <summary>Points the globe straight at a country (for demo screenshots and "show me").</summary>
        public void LookAt(double lon, double lat) { _lon = lon; _lat = Clamp(lat, -80, 80); _fly = -1; Frame(); Invalidate(); }

        string HitTest(Point p)
        {
            foreach (var kv in _hitDots) if (kv.Value.Contains(p)) return kv.Key;
            float dx = p.X - _cx, dy = p.Y - _cy;
            if (dx * dx + dy * dy > _R * _R) return null;
            // which country is under the point: only the outlines worked out for this view, on demand
            foreach (var sh in WorldMap.Countries.Values)
                foreach (var ring in sh.Rings)
                    foreach (var poly in Clip(ring))
                        if (Inside(poly, p)) return sh.Code;
            return null;
        }

        static bool Inside(PointF[] poly, Point p)
        {
            bool c = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
                if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) && p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) c = !c;
            return c;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutButton(); }

        void LayoutButton()
        {
            var bw = DownloadButton.PreferredWidth();
            DownloadButton.Size = new Size(Math.Max(bw, Theme.S(200)), Theme.S(32));
            var card = CardRect(ClientSize);
            DownloadButton.Location = new Point((int)(card.X + (card.Width - DownloadButton.Width) / 2), (int)(card.Bottom - Theme.F(48)));
        }

        // ------------------------------------------------------------------ drawing

        protected override void OnPaint(PaintEventArgs e) { Render(e.Graphics, ClientSize, false); }

        public Bitmap Snapshot()
        {
            var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
            using (var g = Graphics.FromImage(bmp)) Render(g, ClientSize, true);
            return bmp;
        }

        static Color Ocean { get { return Theme.Mix(Theme.Bg, Theme.Accent, 0.07f); } }
        static Color LandCol { get { return Theme.Mix(Theme.Mix(Theme.Panel, Theme.Text, 0.13f), Theme.Accent, 0.06f); } }

        // The globe is drawn in two layers. The base (sky glow, ocean, grid, land, borders and the tinted
        // countries) only changes when the globe turns, zooms or the traffic shading changes, so it's kept
        // as a picture and reused; arcs, dots, markers and text go on top every frame.
        Bitmap _back, _base;
        string _backKey, _baseKey;
        readonly List<PointF> _buf = new List<PointF>(1024);

        /// <summary>Country shading for the base layer (no per-frame flicker in it, so the picture can be reused).</summary>
        List<KeyValuePair<WorldMap.Shape, Color>> Fills(out long max)
        {
            max = 1;
            foreach (var a in _arcs.Values) if (a.Place != null && a.Place.Bytes > max) max = a.Place.Bytes;
            var list = new List<KeyValuePair<WorldMap.Shape, Color>>();
            foreach (var a in _arcs.Values)
            {
                if (a.Place == null || a.Shape.Code == Home || a.Shape.Rings.Count == 0) continue;
                float f = (float)(Math.Log(1 + a.Place.Bytes) / Math.Log(1 + max));
                float alpha = (float)Math.Round(a.Alpha * 8) / 8;   // fades in eight steps
                if (alpha <= 0) continue;
                list.Add(new KeyValuePair<WorldMap.Shape, Color>(a.Shape, Theme.A(a.Color, (int)((40 + 90 * (float)Math.Round(f * 10) / 10) * alpha))));
            }
            WorldMap.Shape home;
            if (WorldMap.Countries.TryGetValue(Home, out home)) list.Add(new KeyValuePair<WorldMap.Shape, Color>(home, Theme.A(Theme.Accent, 70)));
            return list;
        }

        void Render(Graphics g, Size sz, bool snapshot)
        {
            Geometry(sz);
            _hitDots.Clear();
            if (sz.Width < 4 || sz.Height < 4) return;
            long max;
            var fills = Fills(out max);
            var kb = new StringBuilder(256);
            kb.Append(sz.Width).Append('x').Append(sz.Height).Append('|').Append(_cx).Append(',').Append(_cy).Append(',').Append(_R.ToString("0.0"))
              .Append('|').Append(_lon.ToString("0.###")).Append(',').Append(_lat.ToString("0.###")).Append('|').Append(Theme.Accent.ToArgb()).Append(Theme.Bg.ToArgb())
              .Append(Moving && !snapshot ? "|fast" : "");
            foreach (var f in fills) kb.Append('|').Append(f.Key.Code).Append(f.Value.ToArgb());
            string key = kb.ToString();
            if (_base == null || _base.Width != sz.Width || _base.Height != sz.Height || key != _baseKey) { RenderBase(sz, fills, Moving && !snapshot); _baseKey = key; }
            g.CompositingMode = Environment.OSVersion.Platform == PlatformID.Win32NT ? CompositingMode.SourceCopy : CompositingMode.SourceOver;   // (Mono's GDI+ draws nothing with SourceCopy here)
            Blit(g, _base, 0, 0);
            g.CompositingMode = CompositingMode.SourceOver;
            Theme.Quality(g);

            if (!WorldMap.Loaded)
            {
                g.DrawString("The world map couldn't be loaded.", Theme.Ui, Theme.Brush(Theme.TextDim), new RectangleF(0, _cy - Theme.F(10), sz.Width, Theme.F(20)), Theme.Center);
                DrawHud(g, sz, snapshot);
                return;
            }

            // the country under the mouse
            if (_hover != null && WorldMap.Countries.ContainsKey(_hover))
            {
                var oldClip = g.Clip;
                using (var disk = new GraphicsPath())
                {
                    disk.AddEllipse(_cx - _R - 1, _cy - _R - 1, _R * 2 + 2, _R * 2 + 2);
                    g.SetClip(disk, CombineMode.Intersect);
                }
                var sh = WorldMap.Countries[_hover];
                foreach (var ring in sh.Rings) foreach (var poly in Clip(ring)) g.FillPolygon(Theme.Brush(Theme.A(Theme.Text, 34)), poly);
                using (var path = new GraphicsPath())
                {
                    foreach (var ring in sh.Rings) AddVisible(path, ring.V, _buf, true);
                    g.DrawPath(Theme.Pen(Theme.A(Theme.Text, 200), Theme.F(1.4f)), path);
                }
                g.Clip = oldClip;
                oldClip.Dispose();
            }

            // rim light
            g.DrawEllipse(Theme.Pen(Theme.A(Theme.Accent, 90), Theme.F(1.2f)), _cx - _R, _cy - _R, _R * 2, _R * 2);

            // arcs
            foreach (var a in _arcs.Values.OrderBy(x => x.Place != null ? x.Place.Bytes : 0))
                if (!a.Domestic && a.Alpha > 0.01f) DrawArc(g, a);

            // dots in flight
            foreach (var d in _dots)
            {
                if (d.Arc.Domestic) continue;
                bool vis;
                double s = d.Inbound ? 1 - d.T : d.T;
                var p = ArcPoint(d.Arc, s, out vis);
                if (!vis) continue;
                float sz2 = d.Size;
                int alpha = d.Inbound ? 150 : 240;
                Sprite(g, p, sz2 * 3.2f, d.Color, d.Inbound ? 50 : 90);
                g.FillEllipse(Theme.Brush(Theme.A(Theme.Mix(d.Color, Color.White, d.Inbound ? 0.1f : 0.35f), alpha)), p.X - sz2, p.Y - sz2, sz2 * 2, sz2 * 2);
            }

            // landing rings
            foreach (var r in _rings)
            {
                WorldMap.Shape sh;
                if (!WorldMap.Countries.TryGetValue(r.Code, out sh)) continue;
                double dep;
                var p = Project(sh.Vec[0], sh.Vec[1], sh.Vec[2], out dep);
                if (dep < 0) continue;
                float rr = Theme.F(4) + Theme.F(16) * r.T;
                g.DrawEllipse(Theme.Pen(Theme.A(r.Color, (int)(170 * (1 - r.T / 1.1f))), Theme.F(1.3f)), p.X - rr, p.Y - rr, rr * 2, rr * 2);
            }

            // destination markers and labels
            var labels = new List<Tuple<PointF, Arc, float>>();
            int rank = 0;
            foreach (var a in _arcs.Values.Where(x => x.Place != null).OrderByDescending(x => x.Place.Bytes))
            {
                double dep;
                var p = Project(a.B[0], a.B[1], a.B[2], out dep);
                if (dep < 0.05 || a.Alpha < 0.05f) { rank++; continue; }
                float f = (float)(Math.Log(1 + a.Place.Bytes) / Math.Log(1 + max));
                float rr = Theme.F(2.5f) + Theme.F(4) * f;
                if (!a.Domestic)
                {
                    Sprite(g, p, rr * 3, a.Color, (int)(70 * a.Alpha));
                    g.FillEllipse(Theme.Brush(Theme.A(a.Color, (int)(235 * a.Alpha))), p.X - rr, p.Y - rr, rr * 2, rr * 2);
                    g.DrawEllipse(Theme.Pen(Theme.A(Theme.Bg, (int)(200 * a.Alpha)), Theme.F(1)), p.X - rr, p.Y - rr, rr * 2, rr * 2);
                }
                _hitDots.Add(new KeyValuePair<string, RectangleF>(a.Shape.Code, new RectangleF(p.X - rr - Theme.F(5), p.Y - rr - Theme.F(5), rr * 2 + Theme.F(10), rr * 2 + Theme.F(10))));
                if (rank < 8 || a.Shape.Code == _hover) labels.Add(Tuple.Create(new PointF(p.X, p.Y), a, rr));
                rank++;
            }

            DrawHome(g, snapshot);

            // labels last so lines don't cross them; skip any that would overlap one already placed
            var placed = new List<RectangleF>();
            foreach (var l in labels)
            {
                var a = l.Item2;
                if (a.Domestic) continue;
                string text = a.Shape.Name + "  " + Theme.Bytes(a.Place.Bytes);
                var ts = g.MeasureString(text, Theme.Tiny);
                var rect = new RectangleF(l.Item1.X + l.Item3 + Theme.F(5), l.Item1.Y - ts.Height / 2, ts.Width + Theme.F(8), ts.Height);
                if (rect.Right > sz.Width - Theme.F(6)) rect.X = l.Item1.X - l.Item3 - Theme.F(5) - rect.Width;
                if (placed.Any(p => p.IntersectsWith(rect))) continue;
                placed.Add(rect);
                Theme.FillRound(g, Theme.A(Theme.Bg, 190), rect, Theme.F(4));
                g.DrawString(text, Theme.Tiny, Theme.Brush(Theme.Text), new RectangleF(rect.X + Theme.F(4), rect.Y, rect.Width, rect.Height), Theme.LeftMid);
            }

            DrawHud(g, sz, snapshot);
            DrawLegend(g, sz);
            DrawFooter(g, sz);
            if (GeoIpStore.Current == null) DrawDownloadCard(g, sz);
            else if (_arcs.Count == 0)
                g.DrawString(EmptyMessage, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(0, _cy + _R + Theme.F(4), sz.Width, Theme.F(20)), Theme.Center);
            if (_hover != null && !_pressed && !snapshot) DrawTooltip(g, sz);
        }

        /// <summary>The colour theme changed: everything kept as a picture is drawn again.</summary>
        public void ThemeChanged()
        {
            _baseKey = _backKey = null;
            foreach (var b in _sprites.Values) b.Dispose();
            _sprites.Clear();
            DownloadButton.BackColor = Theme.PanelAlt;
            Invalidate();
        }

        /// <summary>Being dragged, flown or zoomed: thin lines are drawn without smoothing until it settles (several times faster).</summary>
        bool Moving { get { return _dragging || _fly >= 0 || Math.Abs(_targetScale - _scale) > 0.002f; } }

        void RenderBase(Size sz, List<KeyValuePair<WorldMap.Shape, Color>> fills, bool fast)
        {
            if (_base == null || _base.Width != sz.Width || _base.Height != sz.Height)
            {
                if (_base != null) _base.Dispose();
                _base = new Bitmap(sz.Width, sz.Height, PixelFormat.Format32bppPArgb);
            }
            // sky glow and ocean: these only change with size and zoom
            string bk = sz.Width + "x" + sz.Height + "|" + _cx + "," + _cy + "," + _R.ToString("0.0") + "|" + Theme.Accent.ToArgb() + Theme.Bg.ToArgb();
            if (_back == null || _back.Width != sz.Width || _back.Height != sz.Height || bk != _backKey)
            {
                if (_back == null || _back.Width != sz.Width || _back.Height != sz.Height)
                {
                    if (_back != null) _back.Dispose();
                    _back = new Bitmap(sz.Width, sz.Height, PixelFormat.Format32bppPArgb);
                }
                using (var g = Graphics.FromImage(_back))
                {
                    Theme.Quality(g);
                    g.Clear(Theme.Bg);
                    DrawGlow(g, new PointF(_cx, _cy), _R * 1.18f, Theme.Accent, 46);
                    using (var path = new GraphicsPath())
                    {
                        path.AddEllipse(_cx - _R, _cy - _R, _R * 2, _R * 2);
                        using (var pg = new PathGradientBrush(path) { CenterPoint = new PointF(_cx - _R * 0.3f, _cy - _R * 0.35f), CenterColor = Theme.Mix(Ocean, Theme.Accent, 0.08f), SurroundColors = new[] { Theme.Mix(Theme.Bg, Ocean, 0.6f) } })
                            g.FillPath(pg, path);
                    }
                }
                _backKey = bk;
            }
            using (var g = Graphics.FromImage(_base))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                Blit(g, _back, 0, 0);
                g.CompositingMode = CompositingMode.SourceOver;
                if (!WorldMap.Loaded) return;
                Theme.Quality(g);
                using (var disk = new GraphicsPath())
                {
                    disk.AddEllipse(_cx - _R - 1, _cy - _R - 1, _R * 2 + 2, _R * 2 + 2);
                    g.SetClip(disk, CombineMode.Intersect);
                }
                using (var grid = new GraphicsPath())
                {
                    for (int lon = -180; lon < 180; lon += 30) AddVisible(grid, Meridian(lon), _buf, false);
                    for (int lat = -60; lat <= 60; lat += 30) AddVisible(grid, Parallel(lat), _buf, true);
                    if (fast) g.SmoothingMode = SmoothingMode.None;
                    g.DrawPath(Theme.Pen(Theme.A(Theme.Accent, 26), 1f), grid);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                }
                var land = Theme.Brush(LandCol);
                foreach (var ring in WorldMap.Land)
                    foreach (var poly in Clip(ring)) g.FillPolygon(land, poly);
                foreach (var f in fills)
                {
                    var brush = Theme.Brush(f.Value);
                    foreach (var ring in f.Key.Rings)
                        foreach (var poly in Clip(ring)) g.FillPolygon(brush, poly);
                }
                using (var borders = new GraphicsPath())
                {
                    foreach (var sh in WorldMap.Countries.Values)
                        foreach (var ring in sh.Rings) AddVisible(borders, ring.V, _buf, true);
                    if (fast) g.SmoothingMode = SmoothingMode.None;
                    g.DrawPath(Theme.Pen(Theme.A(Theme.Bg, fast ? 120 : 150), fast ? 1f : Theme.F(0.8f)), borders);
                }
            }
        }

        void Outline(Graphics g, Pen pen, double[] v, List<PointF> buf, bool closed)
        {
            if (closed) { Outline(g, pen, v, buf); return; }
            buf.Clear();
            int n = v.Length / 3;
            for (int i = 0; i < n; i++)
            {
                double d;
                var p = Project(v[i * 3], v[i * 3 + 1], v[i * 3 + 2], out d);
                if (d >= 0) buf.Add(p);
                else { if (buf.Count >= 2) g.DrawLines(pen, buf.ToArray()); buf.Clear(); }
            }
            if (buf.Count >= 2) g.DrawLines(pen, buf.ToArray());
        }

        static readonly Dictionary<int, double[]> _meridians = new Dictionary<int, double[]>(), _parallels = new Dictionary<int, double[]>();

        static double[] Meridian(int lon)
        {
            double[] v;
            if (_meridians.TryGetValue(lon, out v)) return v;
            var pts = new List<double>();
            for (int lat = -80; lat <= 80; lat += 4) pts.AddRange(WorldMap.Vec(lon, lat));
            return _meridians[lon] = pts.ToArray();
        }

        static double[] Parallel(int lat)
        {
            double[] v;
            if (_parallels.TryGetValue(lat, out v)) return v;
            var pts = new List<double>();
            for (int lon = -180; lon < 180; lon += 4) pts.AddRange(WorldMap.Vec(lon, lat));
            return _parallels[lat] = pts.ToArray();
        }

        void DrawArc(Graphics g, Arc a)
        {
            var pts = new List<PointF>(Segs + 1);
            float alpha = a.Alpha * (0.55f + 0.45f * a.Flash);
            bool hot = a.Shape.Code == _hover;
            var col = hot ? Theme.Mix(a.Color, Color.White, 0.25f) : a.Color;
            float w = a.Width * (hot ? 1.5f : 1);
            for (int i = 0; i <= Segs; i++)
            {
                bool vis;
                var p = ArcPoint(a, i / (double)Segs, out vis);
                if (vis) pts.Add(p);
                else { Stroke(g, pts, col, alpha, w); pts.Clear(); }
            }
            Stroke(g, pts, col, alpha, w);
        }

        static void Stroke(Graphics g, List<PointF> pts, Color col, float alpha, float w)
        {
            if (pts.Count < 2) return;
            var arr = pts.ToArray();
            using (var glow = new Pen(Theme.A(col, (int)(45 * alpha)), w * 3.2f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLines(glow, arr);
            using (var pen = new Pen(Theme.A(col, (int)(225 * alpha)), w) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLines(pen, arr);
        }

        void DrawHome(Graphics g, bool snapshot)
        {
            WorldMap.Shape h;
            if (!WorldMap.Countries.TryGetValue(Home, out h)) return;
            double dep;
            var p = Project(h.Vec[0], h.Vec[1], h.Vec[2], out dep);
            if (dep < 0) return;
            Arc dom;
            _arcs.TryGetValue(Home, out dom);
            float pulse = snapshot || Theme.ReducedMotion ? 0.5f : (float)((_time * 0.8) % 1.0);
            float pr = Theme.F(6) + Theme.F(18) * pulse;
            g.DrawEllipse(Theme.Pen(Theme.A(Theme.Accent, (int)(160 * (1 - pulse))), Theme.F(1.5f)), p.X - pr, p.Y - pr, pr * 2, pr * 2);
            // traffic that stayed in your own country: rings round home instead of an arc
            if (dom != null && dom.Alpha > 0.05f)
            {
                float dr = Theme.F(11) + Theme.F(3) * dom.Flash;
                g.DrawEllipse(Theme.Pen(Theme.A(dom.Color, (int)(200 * dom.Alpha)), Theme.F(2)), p.X - dr, p.Y - dr, dr * 2, dr * 2);
            }
            Sprite(g, p, Theme.F(16), Theme.Accent, 110);
            g.FillEllipse(Theme.Brush(Theme.Accent), p.X - Theme.F(5), p.Y - Theme.F(5), Theme.F(10), Theme.F(10));
            g.DrawEllipse(Theme.Pen(Color.White, Theme.F(1.5f)), p.X - Theme.F(5), p.Y - Theme.F(5), Theme.F(10), Theme.F(10));
            string you = "You";
            var ts = g.MeasureString(you, Theme.TinyBold);
            var r = new RectangleF(p.X - ts.Width / 2 - Theme.F(5), p.Y + Theme.F(10), ts.Width + Theme.F(10), ts.Height);
            Theme.FillRound(g, Theme.A(Theme.Accent, 220), r, r.Height / 2);
            g.DrawString(you, Theme.TinyBold, Theme.Brush(Theme.Bg), r, Theme.Center);
            _hitDots.Add(new KeyValuePair<string, RectangleF>(Home, new RectangleF(p.X - Theme.F(10), p.Y - Theme.F(10), Theme.F(20), Theme.F(20))));
        }

        // soft glows are pictures made once per colour and size: drawing a gradient for each dot every frame is slow
        readonly Dictionary<long, Bitmap> _sprites = new Dictionary<long, Bitmap>();

        void Sprite(Graphics g, PointF c, float radius, Color color, int alpha)
        {
            if (radius < 1 || alpha <= 0) return;
            int r = Math.Max(2, (int)Math.Round(radius));
            int a = Math.Min(255, alpha) / 8 * 8;
            if (a <= 0) return;
            long key = ((long)(color.ToArgb() & 0xFFFFFF) << 20) | ((long)a << 12) | (long)Math.Min(r, 4095);
            Bitmap bmp;
            if (!_sprites.TryGetValue(key, out bmp))
            {
                if (_sprites.Count > 300) { foreach (var b in _sprites.Values) b.Dispose(); _sprites.Clear(); }
                bmp = new Bitmap(r * 2 + 2, r * 2 + 2, PixelFormat.Format32bppPArgb);
                using (var sg = Graphics.FromImage(bmp))
                {
                    sg.SmoothingMode = SmoothingMode.AntiAlias;
                    DrawGlow(sg, new PointF(r + 1, r + 1), r, color, a);
                }
                _sprites[key] = bmp;
            }
            Blit(g, bmp, (int)Math.Round(c.X) - r - 1, (int)Math.Round(c.Y) - r - 1);
        }

        /// <summary>Copies a picture pixel for pixel (DrawImageUnscaled would scale it on a high-DPI screen).</summary>
        static void Blit(Graphics g, Bitmap b, int x, int y)
        {
            var im = g.InterpolationMode; var pm = g.PixelOffsetMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(b, new Rectangle(x, y, b.Width, b.Height), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel);
            g.InterpolationMode = im; g.PixelOffsetMode = pm;
        }

        void DrawGlow(Graphics g, PointF c, float radius, Color color, int alpha)
        {
            if (radius < 1 || alpha <= 0) return;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(c.X - radius, c.Y - radius, radius * 2, radius * 2);
                using (var pg = new PathGradientBrush(path) { CenterColor = Theme.A(color, Math.Min(255, alpha)), SurroundColors = new[] { Theme.A(color, 0) } })
                    g.FillPath(pg, path);
            }
        }

        void DrawHud(Graphics g, Size sz, bool snapshot)
        {
            float x = Theme.F(16), y = Theme.F(12);
            g.DrawString(Title, Theme.Big, Theme.Brush(Theme.Text), new RectangleF(x, y, sz.Width / 2f, Theme.F(24)), Theme.Left);
            var tsz = g.MeasureString(Title, Theme.Big);
            float px = x + Math.Min(tsz.Width, sz.Width / 2f) + Theme.F(8), py = y + Theme.F(4);
            var pillCol = Live ? Theme.Good : Theme.Warn;
            var ps = g.MeasureString(Status, Theme.TinyBold);
            var pill = new RectangleF(px, py, ps.Width + Theme.F(20), Theme.F(17));
            Theme.FillRound(g, Theme.A(pillCol, 40), pill, pill.Height / 2);
            float pulse = Live && !snapshot ? 0.55f + 0.45f * (float)Math.Abs(Math.Sin(_time * 2.6)) : 1f;
            g.FillEllipse(Theme.Brush(Theme.A(pillCol, (int)(255 * pulse))), pill.X + Theme.F(6), pill.Y + pill.Height / 2 - Theme.F(3), Theme.F(6), Theme.F(6));
            g.DrawString(Status, Theme.TinyBold, Theme.Brush(pillCol), new RectangleF(pill.X + Theme.F(14), pill.Y, pill.Width - Theme.F(14), pill.Height), Theme.LeftMid);

            int countries = _arcs.Values.Count(a => !a.Dying && a.Place != null);
            string rates = "↑ " + Theme.Rate(_up) + "     ↓ " + Theme.Rate(_down);
            if (countries > 0) rates += "     " + countries + (countries == 1 ? " country" : " countries");
            g.DrawString(rates, Theme.Mono, Theme.Brush(Theme.TextDim), new RectangleF(x, y + Theme.F(26), sz.Width - x * 2, Theme.F(18)), Theme.Left);
        }

        void DrawLegend(Graphics g, Size sz)
        {
            var present = new HashSet<Category>();
            foreach (var a in _arcs.Values) if (a.Place != null && !a.Dying) present.Add(a.Place.Cat);
            if (present.Count == 0) return;
            float x = Theme.F(16), y = sz.Height - Theme.F(22);
            float maxX = sz.Width - Theme.F(200);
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

        void DrawFooter(Graphics g, Size sz)
        {
            // DB-IP's licence (CC BY 4.0) asks for this credit wherever the data is shown
            string attrib = GeoIp.Attribution;
            var ts = g.MeasureString(attrib, Theme.Tiny);
            _attribRect = new RectangleF(sz.Width - ts.Width - Theme.F(14), sz.Height - Theme.F(22), ts.Width + Theme.F(4), ts.Height);
            g.DrawString(attrib, Theme.Tiny, Theme.Brush(Theme.TextFaint), _attribRect.Location);
            if (_unknown > 0 && GeoIpStore.Current != null)
            {
                string u = Theme.Bytes(_unknown) + " to addresses with no known country";
                var us = g.MeasureString(u, Theme.Tiny);
                g.DrawString(u, Theme.Tiny, Theme.Brush(Theme.TextFaint), sz.Width - us.Width - Theme.F(14), sz.Height - Theme.F(38));
            }
        }

        RectangleF CardRect(Size sz)
        {
            float w = Math.Min(sz.Width - Theme.F(40), Theme.F(460)), h = Theme.F(178);
            return new RectangleF((sz.Width - w) / 2, Math.Max(Theme.F(60), (sz.Height - h) / 2), w, h);
        }

        void DrawDownloadCard(Graphics g, Size sz)
        {
            var r = CardRect(sz);
            Theme.FillRound(g, Theme.A(Theme.PanelAlt, 245), r, Theme.F(10));
            Theme.DrawRound(g, Theme.A(Theme.Accent, 140), 1f, r, Theme.F(10));
            float pad = Theme.F(18);
            g.DrawString("Where in the world is your data going?", Theme.UiBold, Theme.Brush(Theme.Text), new RectangleF(r.X + pad, r.Y + pad - Theme.F(2), r.Width - pad * 2, Theme.F(22)), Theme.Left);
            string body = GeoIpStore.Busy
                ? (GeoIpStore.Status ?? "Getting the country list ready…")
                : GeoIpStore.Failed
                    ? (GeoIpStore.Status ?? "The download didn't work.") + "\nCheck your connection and try again."
                    : "To place servers on the globe, AllScope uses DB-IP's free list of which country each internet address belongs to: a one-time download of a few megabytes, refreshed monthly. Lookups happen on this PC; your addresses are never sent anywhere.";
            g.DrawString(body, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(r.X + pad, r.Y + pad + Theme.F(26), r.Width - pad * 2, r.Height - Theme.F(110)));
            bool show = !GeoIpStore.Busy;
            if (DownloadButton.Visible != show) DownloadButton.Visible = show;
            DownloadButton.Text = GeoIpStore.Failed ? "Try again" : "Download the country list";
            LayoutButton();
        }

        public void UpdateCard()
        {
            bool need = GeoIpStore.Current == null && !GeoIpStore.Busy;
            if (DownloadButton.Visible != need) DownloadButton.Visible = need;
            Invalidate();
        }

        void DrawTooltip(Graphics g, Size sz)
        {
            WorldMap.Shape sh;
            if (!WorldMap.Countries.TryGetValue(_hover, out sh)) return;
            Arc a;
            _arcs.TryGetValue(_hover, out a);
            var p = a != null && !a.Dying ? a.Place : null;
            var lines = new List<KeyValuePair<string, Color>>();
            Color accent = p != null ? Categories.Get(p.Cat).Color : Theme.TextDim;
            if (_hover == Home) lines.Add(new KeyValuePair<string, Color>("Your country", Theme.Accent));
            if (p != null)
            {
                lines.Add(new KeyValuePair<string, Color>("Sent ↑ " + Theme.Bytes(p.Sent) + "   Received ↓ " + Theme.Bytes(p.Recv), Theme.TextDim));
                lines.Add(new KeyValuePair<string, Color>("Mostly " + Categories.Get(p.Cat).Label.ToLowerInvariant() + (p.Trackers && !Categories.Get(p.Cat).IsTracker ? ", some trackers" : ""), accent));
                if (p.Companies.Count > 0)
                {
                    lines.Add(new KeyValuePair<string, Color>("Companies:", Theme.TextFaint));
                    foreach (var c in p.Companies.Take(5)) lines.Add(new KeyValuePair<string, Color>("•  " + c.Key + "   " + Theme.Bytes(c.Value), Theme.Text));
                    if (p.Companies.Count > 5) lines.Add(new KeyValuePair<string, Color>("   +" + (p.Companies.Count - 5) + " more", Theme.TextFaint));
                }
                lines.Add(new KeyValuePair<string, Color>(p.Apps == 1 ? "Used by 1 app" : "Used by " + p.Apps + " apps", Theme.TextDim));
            }
            else lines.Add(new KeyValuePair<string, Color>("Nothing on this PC has talked to a server here yet.", Theme.TextFaint));
            WorldMap.Shape home;
            if (_hover != Home && WorldMap.Countries.TryGetValue(Home, out home))
                lines.Add(new KeyValuePair<string, Color>("About " + (Math.Round(WorldMap.Km(home.Vec, sh.Vec) / 100) * 100).ToString("N0") + " km away", Theme.TextFaint));
            lines.Add(new KeyValuePair<string, Color>("Click to turn the globe here · right-click for more", Theme.TextFaint));

            float w = Theme.F(300), pad = Theme.F(12), h = pad + Theme.F(20);
            foreach (var l in lines) h += g.MeasureString(l.Key, Theme.UiSmall, (int)(w - pad * 2)).Height;
            h += pad - Theme.F(2);
            float x = _mouse.X + Theme.F(16), y = _mouse.Y + Theme.F(12);
            if (x + w > sz.Width - 4) x = _mouse.X - w - Theme.F(12);
            if (y + h > sz.Height - 4) y = sz.Height - h - 4;
            if (x < 4) x = 4;
            var r = new RectangleF(x, y, w, h);
            Theme.FillRound(g, Theme.A(Theme.PanelAlt, 248), r, Theme.F(8));
            Theme.DrawRound(g, Theme.A(accent, 150), 1f, r, Theme.F(8));
            float cy = y + pad;
            g.DrawString(sh.Name, Theme.UiBold, Theme.Brush(Theme.Text), new RectangleF(x + pad, cy - Theme.F(2), w - pad * 2, Theme.F(20)), Theme.Left);
            cy += Theme.F(20);
            foreach (var l in lines)
            {
                var ls = g.MeasureString(l.Key, Theme.UiSmall, (int)(w - pad * 2));
                g.DrawString(l.Key, Theme.UiSmall, Theme.Brush(l.Value), new RectangleF(x + pad, cy, w - pad * 2, ls.Height + 2));
                cy += ls.Height;
            }
        }

        // ------------------------------------------------------------------ helpers

        static double Clamp(double v, double lo, double hi) { return v < lo ? lo : v > hi ? hi : v; }
        static double Norm(double lon) { while (lon > 180) lon -= 360; while (lon < -180) lon += 360; return lon; }
        static double LerpLon(double a, double b, double k) { double d = Norm(b - a); return Norm(a + d * Math.Min(1, k)); }
    }
}
