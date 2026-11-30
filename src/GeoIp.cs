using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Threading;

namespace AllScope
{
    /// <summary>
    /// Which country an IP address is registered in, looked up on this PC from DB-IP's free
    /// "IP to Country Lite" list (CC BY 4.0, https://db-ip.com). The list is downloaded once,
    /// kept in a small compact file and refreshed about once a month. Addresses are never sent anywhere.
    /// </summary>
    internal sealed class GeoIp
    {
        public const string Attribution = "IP Geolocation by DB-IP";
        public const string AttributionUrl = "https://db-ip.com";

        uint[] _s4 = new uint[0], _e4 = new uint[0];
        ushort[] _c4 = new ushort[0];
        ulong[] _s6 = new ulong[0], _e6 = new ulong[0];   // first 64 bits of the address (country blocks are never smaller)
        ushort[] _c6 = new ushort[0];
        string[] _codes = new string[0];
        public DateTime Month;

        public int Ranges4 { get { return _s4.Length; } }
        public int Ranges6 { get { return _s6.Length; } }

        /// <summary>Two-letter country code, or null when the address isn't in the list (or is a home/LAN address).</summary>
        public string Lookup(NetAddr a)
        {
            if (a.IsLocal) return null;
            int i;
            if (!a.V6)
            {
                uint v = Swap32((uint)a.Lo);
                i = Find(_s4, v);
                return i >= 0 && v <= _e4[i] ? Code(_c4[i]) : null;
            }
            ulong h = Swap64(a.Hi);
            i = Find(_s6, h);
            return i >= 0 && h <= _e6[i] ? Code(_c6[i]) : null;
        }

        public string Lookup(IPAddress ip) { return ip == null ? null : Lookup(NetAddr.FromIP(ip)); }

        string Code(ushort c) { string s = _codes[c]; return s == "ZZ" ? null : s; }

        static int Find(uint[] a, uint v)
        {
            int lo = 0, hi = a.Length - 1, best = -1;
            while (lo <= hi) { int m = (lo + hi) >> 1; if (a[m] <= v) { best = m; lo = m + 1; } else hi = m - 1; }
            return best;
        }

        static int Find(ulong[] a, ulong v)
        {
            int lo = 0, hi = a.Length - 1, best = -1;
            while (lo <= hi) { int m = (lo + hi) >> 1; if (a[m] <= v) { best = m; lo = m + 1; } else hi = m - 1; }
            return best;
        }

        static uint Swap32(uint x) { return (x >> 24) | ((x >> 8) & 0xFF00) | ((x << 8) & 0xFF0000) | (x << 24); }

        static ulong Swap64(ulong x)
        {
            ulong r = 0;
            for (int i = 0; i < 8; i++) { r = (r << 8) | (x & 0xFF); x >>= 8; }
            return r;
        }

        // ------------------------------------------------------------------ reading DB-IP's CSV ("start,end,CC" per line)

        /// <summary>Parses the CSV. Neighbouring blocks in the same country are merged, so the result is small.</summary>
        public static GeoIp Parse(TextReader r, DateTime month)
        {
            var codes = new List<string>();
            var codeIx = new Dictionary<string, ushort>(StringComparer.Ordinal);
            var s4 = new List<uint>(300000); var e4 = new List<uint>(300000); var c4 = new List<ushort>(300000);
            var s6 = new List<ulong>(200000); var e6 = new List<ulong>(200000); var c6 = new List<ushort>(200000);
            string line;
            while ((line = r.ReadLine()) != null)
            {
                var f = line.Split(',');
                if (f.Length < 3) continue;
                string cc = f[2].Trim().Trim('"').ToUpperInvariant();
                if (cc.Length != 2 || cc == "ZZ") continue;   // ZZ = not known; nothing to keep
                string a = f[0].Trim().Trim('"'), b = f[1].Trim().Trim('"');
                ushort ix;
                if (!codeIx.TryGetValue(cc, out ix)) { ix = (ushort)codes.Count; codes.Add(cc); codeIx[cc] = ix; }
                uint va, vb;
                if (ParseV4(a, out va) && ParseV4(b, out vb))
                {
                    int n = s4.Count;
                    if (n > 0 && c4[n - 1] == ix && e4[n - 1] != uint.MaxValue && e4[n - 1] + 1 >= va) { if (vb > e4[n - 1]) e4[n - 1] = vb; }
                    else if (n == 0 || va > s4[n - 1]) { s4.Add(va); e4.Add(vb); c4.Add(ix); }
                    continue;
                }
                IPAddress ia, ib;
                if (a.IndexOf(':') < 0 || !IPAddress.TryParse(a, out ia) || !IPAddress.TryParse(b, out ib)) continue;
                ulong ha = High(ia), hb = High(ib);
                int m = s6.Count;
                if (m > 0 && c6[m - 1] == ix && (e6[m - 1] == ulong.MaxValue || e6[m - 1] + 1 >= ha)) { if (hb > e6[m - 1]) e6[m - 1] = hb; }
                else if (m == 0 || ha > s6[m - 1]) { s6.Add(ha); e6.Add(hb); c6.Add(ix); }
                // (a second block inside the same /64 adds nothing a lookup by the first 64 bits could use)
            }
            return new GeoIp { _codes = codes.ToArray(), _s4 = s4.ToArray(), _e4 = e4.ToArray(), _c4 = c4.ToArray(), _s6 = s6.ToArray(), _e6 = e6.ToArray(), _c6 = c6.ToArray(), Month = month };
        }

        static ulong High(IPAddress ip)
        {
            var b = ip.GetAddressBytes();
            ulong h = 0;
            for (int i = 0; i < 8 && i < b.Length; i++) h = (h << 8) | b[i];
            return h;
        }

        static bool ParseV4(string s, out uint v)
        {
            v = 0;
            int part = 0, val = -1;
            foreach (char ch in s)
            {
                if (ch >= '0' && ch <= '9') { val = (val < 0 ? 0 : val * 10) + (ch - '0'); if (val > 255) return false; }
                else if (ch == '.') { if (val < 0 || part == 3) return false; v = (v << 8) | (uint)val; part++; val = -1; }
                else return false;
            }
            if (part != 3 || val < 0) return false;
            v = (v << 8) | (uint)val;
            return true;
        }

        // ------------------------------------------------------------------ compact cache file

        const int Magic = 0x50494741;   // "AGIP"

        public void Save(string path)
        {
            string tmp = path + ".tmp";
            using (var w = new BinaryWriter(File.Create(tmp)))
            {
                w.Write(Magic); w.Write(1); w.Write(Month.Ticks);
                w.Write(_codes.Length); foreach (var c in _codes) w.Write(c);
                w.Write(_s4.Length);
                for (int i = 0; i < _s4.Length; i++) { w.Write(_s4[i]); w.Write(_e4[i]); w.Write(_c4[i]); }
                w.Write(_s6.Length);
                for (int i = 0; i < _s6.Length; i++) { w.Write(_s6[i]); w.Write(_e6[i]); w.Write(_c6[i]); }
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public static GeoIp Load(string path)
        {
            using (var r = new BinaryReader(new BufferedStream(File.OpenRead(path), 1 << 16)))
            {
                if (r.ReadInt32() != Magic || r.ReadInt32() != 1) return null;
                var g = new GeoIp { Month = new DateTime(r.ReadInt64()) };
                g._codes = new string[r.ReadInt32()];
                for (int i = 0; i < g._codes.Length; i++) g._codes[i] = r.ReadString();
                int n = r.ReadInt32();
                g._s4 = new uint[n]; g._e4 = new uint[n]; g._c4 = new ushort[n];
                for (int i = 0; i < n; i++) { g._s4[i] = r.ReadUInt32(); g._e4[i] = r.ReadUInt32(); g._c4[i] = r.ReadUInt16(); }
                n = r.ReadInt32();
                g._s6 = new ulong[n]; g._e6 = new ulong[n]; g._c6 = new ushort[n];
                for (int i = 0; i < n; i++) { g._s6[i] = r.ReadUInt64(); g._e6[i] = r.ReadUInt64(); g._c6[i] = r.ReadUInt16(); }
                return g;
            }
        }
    }

    /// <summary>Loads (and when allowed, downloads or refreshes) the country list in the background.</summary>
    internal static class GeoIpStore
    {
        static readonly object Sync = new object();
        static volatile GeoIp _db;
        static volatile bool _busy;
        static bool _triedLoad;
        static DateTime _lastTry = DateTime.MinValue;

        public static GeoIp Current { get { return _db; } }
        public static bool Busy { get { return _busy; } }
        /// <summary>What's happening, for the globe ("Downloading… 3.2 MB"), or the last error.</summary>
        public static volatile string Status;
        public static volatile bool Failed;
        /// <summary>Raised (on a background thread) when the list is ready or the status changes.</summary>
        public static event Action Changed;

        public static string CacheFile { get { return Path.Combine(AppPaths.DataDir, "geoip.dat"); } }
        public static bool HaveFile { get { try { return File.Exists(CacheFile); } catch { return false; } } }

        /// <summary>For tests and demo mode.</summary>
        public static void Use(GeoIp db) { _db = db; }

        /// <summary>
        /// Loads the saved list if there is one. With <paramref name="download"/>, also fetches it when
        /// there isn't one yet, or refreshes it when it's over a month old.
        /// </summary>
        public static void Ensure(bool download, bool force = false)
        {
            lock (Sync)
            {
                if (_busy) return;
                bool needLoad = _db == null && !_triedLoad && HaveFile;
                bool stale = _db == null ? !HaveFile : (DateTime.UtcNow - _db.Month).TotalDays > 45;
                bool canTry = force || (DateTime.UtcNow - _lastTry).TotalMinutes > 20;
                if (!needLoad && !(download && stale && canTry)) return;
                _busy = true;
            }
            ThreadPool.QueueUserWorkItem(_ => Work(download));
        }

        static void Work(bool download)
        {
            try
            {
                if (_db == null && !_triedLoad && HaveFile)
                {
                    _triedLoad = true;
                    try { _db = GeoIp.Load(CacheFile); }
                    catch (Exception ex) { Log.Write("GeoIp load: " + ex.Message); }
                    Raise();
                }
                if (!download) return;
                if (_db != null && (DateTime.UtcNow - _db.Month).TotalDays <= 45) return;
                _lastTry = DateTime.UtcNow;
                Failed = false;
                string err = null;
                var now = DateTime.UtcNow;
                // the new month's file appears a day or two into the month, so fall back to last month's
                foreach (var m in new[] { new DateTime(now.Year, now.Month, 1), new DateTime(now.Year, now.Month, 1).AddMonths(-1) })
                {
                    try
                    {
                        var db = Download(m);
                        if (db != null && db.Ranges4 > 1000)
                        {
                            _db = db;
                            try { db.Save(CacheFile); } catch (Exception ex) { Log.Write("GeoIp save: " + ex.Message); }
                            Status = null;
                            Raise();
                            return;
                        }
                    }
                    catch (Exception ex) { err = ex.Message; }
                }
                // keep using an older list if there is one
                if (_db == null) { Failed = true; Status = "Couldn't download the country list: " + (err ?? "no data"); }
                else Status = null;
                Log.Write("GeoIp download: " + err);
                Raise();
            }
            finally { _busy = false; Raise(); }
        }

        public static string UrlFor(DateTime month)
        {
            return "https://download.db-ip.com/free/dbip-country-lite-" + month.ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".csv.gz";
        }

        static GeoIp Download(DateTime month)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var req = (HttpWebRequest)WebRequest.Create(UrlFor(month));
            req.UserAgent = "AllScope/" + UpdateCheck.Current + " (+https://github.com/" + UpdateCheck.Repo + ")";
            req.Timeout = 30000;
            req.ReadWriteTimeout = 60000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var body = resp.GetResponseStream())
            {
                long total = resp.ContentLength;
                var counting = new CountingStream(body, n => Status = "Downloading the country list…  " + Theme.Bytes(n) + (total > 0 ? " of " + Theme.Bytes(total) : ""));
                using (var gz = new GZipStream(counting, CompressionMode.Decompress))
                using (var sr = new StreamReader(gz))
                    return GeoIp.Parse(sr, month);
            }
        }

        static void Raise() { var h = Changed; if (h != null) try { h(); } catch { } }

        sealed class CountingStream : Stream
        {
            readonly Stream _s; readonly Action<long> _progress; long _n, _last;
            public CountingStream(Stream s, Action<long> progress) { _s = s; _progress = progress; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                int r = _s.Read(buffer, offset, count);
                _n += r;
                if (_n - _last > 256 * 1024) { _last = _n; _progress(_n); Raise(); }
                return r;
            }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { return _n; } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }
    }
}
