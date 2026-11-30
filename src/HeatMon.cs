using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace AllScope
{
    internal sealed class HeatSample
    {
        public DateTime When;
        public double Cpu, Clock, Gpu;                 // percent (CPU can pass 100 when boosting, like Task Manager)
        public double Temp = double.NaN, GpuTemp = double.NaN, GpuFan = double.NaN;
        /// <summary>From LibreHardwareMonitor, when it's running: a real CPU temperature and each fan's speed.</summary>
        public double CpuTemp = double.NaN;
        public List<KeyValuePair<string, double>> Fans = new List<KeyValuePair<string, double>>();
        /// <summary>Per app disk reads (bytes/s), to explain "reads from the page file" spikes.</summary>
        public List<KeyValuePair<string, double>> TopRead = new List<KeyValuePair<string, double>>();
        public double PageReads = double.NaN;
        public List<KeyValuePair<string, double>> TopCpu = new List<KeyValuePair<string, double>>();
        public List<KeyValuePair<string, double>> TopGpu = new List<KeyValuePair<string, double>>();

        // picking up a saved session (Resume.cs)
        internal static void WriteList(System.IO.BinaryWriter w, List<KeyValuePair<string, double>> l)
        {
            w.Write(l.Count); foreach (var kv in l) { w.Write(kv.Key ?? ""); w.Write(kv.Value); }
        }

        internal static List<KeyValuePair<string, double>> ReadList(System.IO.BinaryReader r)
        {
            int n = r.ReadInt32(); var l = new List<KeyValuePair<string, double>>(n);
            for (int i = 0; i < n; i++) { string k = r.ReadString(); l.Add(new KeyValuePair<string, double>(k, r.ReadDouble())); }
            return l;
        }

        public void Write(System.IO.BinaryWriter w)
        {
            w.Write(When.ToBinary()); w.Write(Cpu); w.Write(Clock); w.Write(Gpu); w.Write(Temp); w.Write(GpuTemp); w.Write(GpuFan); w.Write(CpuTemp); w.Write(PageReads);
            WriteList(w, Fans); WriteList(w, TopRead); WriteList(w, TopCpu); WriteList(w, TopGpu);
        }

        public static HeatSample Read(System.IO.BinaryReader r)
        {
            return new HeatSample
            {
                When = DateTime.FromBinary(r.ReadInt64()), Cpu = r.ReadDouble(), Clock = r.ReadDouble(), Gpu = r.ReadDouble(), Temp = r.ReadDouble(), GpuTemp = r.ReadDouble(),
                GpuFan = r.ReadDouble(), CpuTemp = r.ReadDouble(), PageReads = r.ReadDouble(),
                Fans = ReadList(r), TopRead = ReadList(r), TopCpu = ReadList(r), TopGpu = ReadList(r),
            };
        }
    }

    /// <summary>A stretch where the PC worked hard (fans usually follow), with who was doing it.</summary>
    internal sealed class LoudMoment
    {
        public DateTime Start, End;
        public double PeakCpu, PeakGpu, PeakTemp = double.NaN, PeakGpuTemp = double.NaN, PeakFan;
        public bool Marked;   // you pressed "My fans just kicked up"
        public readonly Dictionary<string, double> CpuByApp = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, double> GpuByApp = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public int Samples;
        public bool Open;

        public void Write(System.IO.BinaryWriter w)
        {
            w.Write(Start.ToBinary()); w.Write(End.ToBinary()); w.Write(PeakCpu); w.Write(PeakGpu); w.Write(PeakTemp); w.Write(PeakGpuTemp); w.Write(PeakFan);
            w.Write(Marked); w.Write(Samples);
            HeatSample.WriteList(w, CpuByApp.ToList()); HeatSample.WriteList(w, GpuByApp.ToList());
        }

        public static LoudMoment Read(System.IO.BinaryReader r)
        {
            var m = new LoudMoment
            {
                Start = DateTime.FromBinary(r.ReadInt64()), End = DateTime.FromBinary(r.ReadInt64()), PeakCpu = r.ReadDouble(), PeakGpu = r.ReadDouble(),
                PeakTemp = r.ReadDouble(), PeakGpuTemp = r.ReadDouble(), PeakFan = r.ReadDouble(), Marked = r.ReadBoolean(), Samples = r.ReadInt32(),
            };
            foreach (var kv in HeatSample.ReadList(r)) m.CpuByApp[kv.Key] = kv.Value;
            foreach (var kv in HeatSample.ReadList(r)) m.GpuByApp[kv.Key] = kv.Value;
            return m;
        }
        public List<KeyValuePair<string, double>> Top(Dictionary<string, double> d, int n) { return d.Where(k => k.Value > 0).OrderByDescending(k => k.Value).Take(n).Select(k => new KeyValuePair<string, double>(k.Key, k.Value / Math.Max(1, Samples))).ToList(); }
    }

    /// <summary>
    /// Samples CPU and GPU load per app every 2 seconds with Windows' performance counters, plus whatever temperatures
    /// Windows and an NVIDIA driver expose. Fan speeds themselves need a kernel driver (what HWiNFO installs), so
    /// AllScope watches the cause instead: what made the PC work hard.
    /// </summary>
    internal sealed class HeatMonitor : IDisposable
    {
        public readonly List<HeatSample> History = new List<HeatSample>();
        public readonly List<LoudMoment> Moments = new List<LoudMoment>();
        public readonly object Sync = new object();
        public bool HasTemp, HasGpu, HasGpuTemp, HasGpuFan;
        public string GpuName;
        public event Action Sampled;

        readonly bool _demo;
        Timer _timer;
        IntPtr _q, _cCpu, _cClock, _cProc, _cGpu, _cTemp, _cIo, _cPageReads;
        DateTime _lastSensors; List<SensorBridge.Reading> _sensors = new List<SensorBridge.Reading>();
        public bool HasFans { get; private set; }
        public string SensorSource { get { return SensorBridge.Source; } }
        readonly int _cores = Math.Max(1, Environment.ProcessorCount);
        readonly Dictionary<int, string> _pidNames = new Dictionary<int, string>();
        string _smi; DateTime _lastSmi; double _gpuTemp = double.NaN, _gpuFan = double.NaN, _smiUtil = double.NaN;
        int _hot, _cool;
        readonly Random _rnd = new Random(7);
        int _tick;

        public HeatMonitor(bool demo) { _demo = demo; }

        public void Start()
        {
            if (_demo) { SeedDemo(); _timer = new Timer(_ => DemoTick(), null, 2000, 2000); return; }
            try
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out _q) != 0) _q = IntPtr.Zero;
                if (_q != IntPtr.Zero)
                {
                    if (PdhAddEnglishCounter(_q, @"\Processor Information(_Total)\% Processor Utility", IntPtr.Zero, out _cCpu) != 0)
                        PdhAddEnglishCounter(_q, @"\Processor(_Total)\% Processor Time", IntPtr.Zero, out _cCpu);
                    PdhAddEnglishCounter(_q, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _cClock);
                    PdhAddEnglishCounter(_q, @"\Process(*)\% Processor Time", IntPtr.Zero, out _cProc);
                    HasGpu = PdhAddEnglishCounter(_q, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _cGpu) == 0;
                    HasTemp = PdhAddEnglishCounter(_q, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out _cTemp) == 0;
                    PdhAddEnglishCounter(_q, @"\Process(*)\IO Read Bytes/sec", IntPtr.Zero, out _cIo);
                    PdhAddEnglishCounter(_q, @"\Memory\Page Reads/sec", IntPtr.Zero, out _cPageReads);
                    PdhCollectQueryData(_q);
                }
            }
            catch (Exception ex) { Log.Write("Heat counters: " + ex.Message); }
            try
            {
                string smi = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
                if (!File.Exists(smi)) smi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvidia-smi.exe");
                if (File.Exists(smi)) _smi = smi;
            }
            catch { }
            _timer = new Timer(_ => Tick(), null, 2000, 2000);
        }

        void Tick()
        {
            if (_q == IntPtr.Zero) return;
            try
            {
                if (PdhCollectQueryData(_q) != 0) return;
                var s = new HeatSample { When = DateTime.Now };
                var v = Values(_cCpu); if (v.Count > 0) s.Cpu = Math.Max(0, v[0].Value);
                v = Values(_cClock); if (v.Count > 0) s.Clock = v[0].Value;
                // per app CPU (a process counter is "% of one core": divide by cores for % of the whole CPU)
                var byApp = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in Values(_cProc))
                {
                    string n = kv.Key; int h = n.IndexOf('#'); if (h > 0) n = n.Substring(0, h);
                    if (n == "_Total" || n == "Idle") continue;
                    double val; byApp.TryGetValue(n, out val); byApp[n] = val + kv.Value / _cores;
                }
                s.TopCpu = byApp.Where(k => k.Value >= 0.5).OrderByDescending(k => k.Value).Take(8).ToList();
                // GPU: per engine type, add up the processes; the busiest engine is the GPU's load (like Task Manager)
                if (HasGpu)
                {
                    var perEng = new Dictionary<string, double>();
                    var perPid = new Dictionary<int, double>();
                    foreach (var kv in Values(_cGpu))
                    {
                        var m = Regex.Match(kv.Key, @"pid_(\d+)_.*engtype_([A-Za-z0-9]+)");
                        if (!m.Success) continue;
                        int pid = int.Parse(m.Groups[1].Value); string eng = m.Groups[2].Value;
                        double e; perEng.TryGetValue(eng, out e); perEng[eng] = e + kv.Value;
                        double p; perPid.TryGetValue(pid, out p); perPid[pid] = Math.Max(p, kv.Value);
                    }
                    s.Gpu = perEng.Count > 0 ? Math.Min(100, perEng.Values.Max()) : 0;
                    var gApps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in perPid.Where(k => k.Value >= 1))
                    {
                        string n = PidName(kv.Key); if (n == null) continue;
                        double g; gApps.TryGetValue(n, out g); gApps[n] = Math.Min(100, g + kv.Value);
                    }
                    s.TopGpu = gApps.OrderByDescending(k => k.Value).Take(6).ToList();
                }
                if (HasTemp)
                {
                    var t = Values(_cTemp).Select(k => k.Value - 273.15).Where(c => c > 5 && c < 125).ToList();
                    if (t.Count > 0) s.Temp = t.Max();
                }
                Smi();
                s.GpuTemp = _gpuTemp; s.GpuFan = _gpuFan;
                Sensors(s);
                // disk reads per app, and the system-wide "pages read from disk" that the Memory tab shows
                var rd = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in Values(_cIo))
                {
                    string n = kv.Key; int h = n.IndexOf('#'); if (h > 0) n = n.Substring(0, h);
                    if (n == "_Total" || n == "Idle") continue;
                    double val; rd.TryGetValue(n, out val); rd[n] = val + kv.Value;
                }
                s.TopRead = rd.Where(k => k.Value >= 512 * 1024).OrderByDescending(k => k.Value).Take(6).ToList();
                var pr = Values(_cPageReads); if (pr.Count > 0) s.PageReads = pr[0].Value;
                if (!HasGpu && !double.IsNaN(_smiUtil)) s.Gpu = _smiUtil;
                Add(s);
            }
            catch (Exception ex) { Log.Write("Heat sample: " + ex.Message); }
        }

        /// <summary>LibreHardwareMonitor's fans and CPU temperature (every 4 s; nothing if it isn't running).</summary>
        void Sensors(HeatSample s)
        {
            if ((DateTime.Now - _lastSensors).TotalSeconds >= 4)
            {
                _lastSensors = DateTime.Now;
                try { _sensors = SensorBridge.Poll(); } catch { _sensors = new List<SensorBridge.Reading>(); }
            }
            foreach (var r in _sensors.Where(x => x.Type == "Fan" && x.Value > 0 && x.Value < 10000))
                s.Fans.Add(new KeyValuePair<string, double>(r.Name ?? "Fan", r.Value));
            HasFans = s.Fans.Count > 0 || _sensors.Any(x => x.Type == "Fan");
            var cpuT = _sensors.Where(x => x.Type == "Temperature" && x.Value > 5 && x.Value < 125 && ((x.Hardware ?? "").IndexOf("cpu", StringComparison.OrdinalIgnoreCase) >= 0 || (x.Name ?? "").StartsWith("CPU", StringComparison.OrdinalIgnoreCase) || (x.Name ?? "").StartsWith("Core (Tctl", StringComparison.OrdinalIgnoreCase))).ToList();
            var pick = cpuT.FirstOrDefault(x => x.Name == "CPU Package" || (x.Name ?? "").StartsWith("Core (Tctl")) ?? cpuT.OrderByDescending(x => x.Value).FirstOrDefault();
            if (pick != null) s.CpuTemp = pick.Value;
        }

        string PidName(int pid)
        {
            string n;
            if (_pidNames.TryGetValue(pid, out n)) return n;
            try { using (var p = Process.GetProcessById(pid)) n = p.ProcessName; } catch { n = null; }
            if (_pidNames.Count > 2000) _pidNames.Clear();
            _pidNames[pid] = n;
            return n;
        }

        /// <summary>NVIDIA cards: temperature, load and the GPU fan from nvidia-smi (every 6 s).</summary>
        void Smi()
        {
            if (_smi == null || (DateTime.Now - _lastSmi).TotalSeconds < 6) return;
            _lastSmi = DateTime.Now;
            try
            {
                var psi = new ProcessStartInfo(_smi, "--query-gpu=name,temperature.gpu,utilization.gpu,fan.speed --format=csv,noheader,nounits") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (var p = Process.Start(psi))
                {
                    string line = p.StandardOutput.ReadLine();
                    p.WaitForExit(3000);
                    if (line == null) return;
                    var parts = line.Split(',').Select(x => x.Trim()).ToArray();
                    double d;
                    GpuName = parts[0];
                    if (parts.Length > 1 && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) { _gpuTemp = d; HasGpuTemp = true; }
                    if (parts.Length > 2 && double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) _smiUtil = d;
                    if (parts.Length > 3 && double.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) { _gpuFan = d; HasGpuFan = true; }
                }
            }
            catch { _smi = null; }
        }

        void Add(HeatSample s)
        {
            lock (Sync)
            {
                History.Add(s);
                if (History.Count > 3600) History.RemoveRange(0, History.Count - 3600);
                Detect(s);
            }
            Sampled?.Invoke();
        }

        /// <summary>Busy = CPU over 50% or GPU over 60% for 6 seconds; it ends after 10 calm seconds.</summary>
        void Detect(HeatSample s)
        {
            bool hot = s.Cpu >= 50 || s.Gpu >= 60;
            var open = Moments.LastOrDefault(m => m.Open);
            if (hot) { _hot++; _cool = 0; } else { _cool++; _hot = 0; }
            if (open == null && _hot >= 3)
            {
                open = new LoudMoment { Start = s.When.AddSeconds(-4), Open = true };
                // count the samples that got us here
                foreach (var h in History.Skip(Math.Max(0, History.Count - 3))) Accumulate(open, h);
                Moments.Add(open);
                if (Moments.Count > 200) Moments.RemoveAt(0);
                return;
            }
            if (open != null)
            {
                Accumulate(open, s);
                if (_cool >= 5) { open.Open = false; open.End = s.When; }
            }
        }

        static void Accumulate(LoudMoment m, HeatSample s)
        {
            m.Samples++;
            m.End = s.When;
            m.PeakCpu = Math.Max(m.PeakCpu, s.Cpu); m.PeakGpu = Math.Max(m.PeakGpu, s.Gpu);
            double tt = !double.IsNaN(s.CpuTemp) ? s.CpuTemp : s.Temp;
            if (!double.IsNaN(tt)) m.PeakTemp = double.IsNaN(m.PeakTemp) ? tt : Math.Max(m.PeakTemp, tt);
            if (s.Fans.Count > 0) m.PeakFan = Math.Max(m.PeakFan, s.Fans.Max(f => f.Value));
            if (!double.IsNaN(s.GpuTemp)) m.PeakGpuTemp = double.IsNaN(m.PeakGpuTemp) ? s.GpuTemp : Math.Max(m.PeakGpuTemp, s.GpuTemp);
            foreach (var kv in s.TopCpu) { double v; m.CpuByApp.TryGetValue(kv.Key, out v); m.CpuByApp[kv.Key] = v + kv.Value; }
            foreach (var kv in s.TopGpu) { double v; m.GpuByApp.TryGetValue(kv.Key, out v); m.GpuByApp[kv.Key] = v + kv.Value; }
        }

        /// <summary>"My fans just kicked up": what the last minute looked like.</summary>
        public LoudMoment Mark()
        {
            lock (Sync)
            {
                var m = new LoudMoment { Marked = true, Start = DateTime.Now.AddMinutes(-1), End = DateTime.Now };
                foreach (var h in History.Where(x => x.When >= m.Start)) Accumulate(m, h);
                m.Start = DateTime.Now.AddMinutes(-1); m.End = DateTime.Now;
                Moments.Add(m);
                return m;
            }
        }

        List<KeyValuePair<string, double>> Values(IntPtr counter)
        {
            var list = new List<KeyValuePair<string, double>>();
            if (counter == IntPtr.Zero) return list;
            uint size = 0, count;
            int r = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, IntPtr.Zero);
            if (r != PDH_MORE_DATA || size == 0) return list;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, buf) != 0) return list;
                int item = IntPtr.Size == 8 ? 24 : 16, valOff = IntPtr.Size == 8 ? 16 : 8;
                for (int i = 0; i < count; i++)
                {
                    IntPtr p = buf + i * item;
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p));
                    int status = Marshal.ReadInt32(p, IntPtr.Size);
                    if (status != 0 && status != 1) continue;   // PDH_CSTATUS_VALID_DATA / NEW_DATA
                    double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p, valOff));
                    list.Add(new KeyValuePair<string, double>(name, v));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return list;
        }

        // ------------------------------------------------------------------ demo

        void SeedDemo()
        {
            HasTemp = true; HasGpu = true; HasGpuTemp = true; HasGpuFan = true; GpuName = "Demo GPU";
            var start = DateTime.Now.AddMinutes(-40);
            for (int i = 0; i < 1200; i++) DemoSample(start.AddSeconds(i * 2), i, false);
        }

        void DemoTick() { DemoSample(DateTime.Now, 1200 + _tick++, true); }

        void DemoSample(DateTime t, int i, bool raise)
        {
            double phase = i % 600;
            bool defender = i > 250 && i < 330, game = i > 700 && i < 1000, shader = i > 1080 && i < 1120;
            var s = new HeatSample { When = t };
            s.Cpu = 6 + _rnd.NextDouble() * 5 + (defender ? 48 + _rnd.NextDouble() * 15 : 0) + (game ? 28 + _rnd.NextDouble() * 10 : 0) + (shader ? 70 : 0);
            s.Gpu = 3 + _rnd.NextDouble() * 4 + (game ? 70 + _rnd.NextDouble() * 20 : 0);
            s.Clock = 95 + (s.Cpu > 30 ? 30 : 0);
            s.Temp = 41 + s.Cpu * 0.35 + _rnd.NextDouble();
            s.GpuTemp = 38 + s.Gpu * 0.38;
            s.GpuFan = s.Gpu > 50 ? 30 + s.Gpu * 0.4 : 0;
            s.CpuTemp = 44 + s.Cpu * 0.42 + _rnd.NextDouble();
            s.Fans.Add(new KeyValuePair<string, double>("CPU fan", 620 + s.Cpu * 9 + _rnd.Next(20)));
            s.Fans.Add(new KeyValuePair<string, double>("Case fan 1", 540 + s.Cpu * 4 + s.Gpu * 3 + _rnd.Next(20)));
            s.Fans.Add(new KeyValuePair<string, double>("Case fan 2", 530 + s.Cpu * 4 + s.Gpu * 3 + _rnd.Next(20)));
            s.PageReads = (i % 97 == 0) ? 900 + _rnd.Next(400) : _rnd.Next(12);
            if (i % 97 == 0) s.TopRead.Add(new KeyValuePair<string, double>("steam", 180e6));
            if (defender) s.TopRead.Add(new KeyValuePair<string, double>("MsMpEng", 60e6));
            HasFans = true;
            s.TopCpu.Add(new KeyValuePair<string, double>("dwm", 1.5 + _rnd.NextDouble()));
            s.TopCpu.Add(new KeyValuePair<string, double>("msedge", 2 + _rnd.NextDouble() * 2));
            if (defender) s.TopCpu.Insert(0, new KeyValuePair<string, double>("MsMpEng", 45 + _rnd.NextDouble() * 10));
            if (game) { s.TopCpu.Insert(0, new KeyValuePair<string, double>("GalaxyRaiders", 30 + _rnd.NextDouble() * 6)); s.TopGpu.Add(new KeyValuePair<string, double>("GalaxyRaiders", s.Gpu - 4)); }
            if (shader) s.TopCpu.Insert(0, new KeyValuePair<string, double>("fossilize_replay", 68));
            s.TopGpu.Add(new KeyValuePair<string, double>("dwm", 2));
            if (raise) Add(s); else lock (Sync) { History.Add(s); Detect(s); }
        }

        public void Dispose()
        {
            try { _timer?.Dispose(); } catch { }
            try { if (_q != IntPtr.Zero) PdhCloseQuery(_q); } catch { }
            _q = IntPtr.Zero;
        }

        const uint PDH_FMT_DOUBLE = 0x00000200, PDH_FMT_NOCAP100 = 0x00008000;
        const int PDH_MORE_DATA = unchecked((int)0x800007D2);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string src, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArray(IntPtr counter, uint fmt, ref uint size, out uint count, IntPtr buffer);
        [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr q);

        // ------------------------------------------------------------------ what the usual suspects are

        public static string Explain(string proc)
        {
            switch ((proc ?? "").ToLowerInvariant())
            {
                case "msmpeng": case "mpdefendercoreservice": return "Microsoft Defender scanning files. Scheduled scans and big downloads or installs set it off; it calms down by itself.";
                case "tiworker": case "trustedinstaller": case "mousocoreworker": case "usoclient": case "wuauclt": return "Windows Update installing or cleaning up updates. It often runs when the PC has just been left idle.";
                case "searchindexer": case "searchprotocolhost": case "searchfilterhost": return "Windows Search indexing your files (after lots of new files, or after an update).";
                case "compattelrunner": return "Windows' compatibility/telemetry check (runs now and then for a few minutes).";
                case "fossilize_replay": case "steamwebhelper": case "shadercompile": return "Shaders being prepared for a game (Steam \"shader pre-caching\", or a game compiling shaders on first start).";
                case "csfalconservice": case "csfalconcontainer": return "CrowdStrike Falcon security scanning.";
                case "dwm": return "The Windows desktop drawing windows; high only with lots of animations or high-refresh screens.";
                case "system": return "Windows itself: drivers and disk/network work. Constantly high usually means a driver problem.";
                case "memory compression": return "Windows squeezing memory because RAM is getting full.";
                case "onedrive": return "OneDrive syncing files.";
                case "msedge": case "chrome": case "firefox": case "brave": case "opera": return "A browser: usually one busy tab or video. Shift+Esc in the browser shows which tab.";
                case "wmiprvse": return "Something asking Windows for system information over and over (often a monitoring or RGB tool).";
                case "svchost": return "A Windows service host; the Memory tab or Task Manager's Details shows which service.";
                default: return null;
            }
        }
    }
}

namespace AllScope
{
    /// <summary>
    /// Fan speeds and real CPU temperatures from LibreHardwareMonitor (free, open source), which has the hardware
    /// driver needed to read them. AllScope reads what it publishes (WMI, or its web server if that's switched on);
    /// it never loads a driver itself.
    /// </summary>
    internal static class SensorBridge
    {
        public sealed class Reading { public string Name, Type, Hardware; public double Value; }

        public static string Source;   // "WMI" / "web" / null
        /// <summary>Why the last read found nothing while LibreHardwareMonitor was running (shown on the Heat tab).</summary>
        public static string Problem;
        public const int Port = 8085;

        public static List<Reading> Poll()
        {
            var list = new List<Reading>();
            var why = new List<string>();
            foreach (var ns in new[] { @"root\LibreHardwareMonitor", @"root\OpenHardwareMonitor" })
            {
                try
                {
                    // No WHERE clause and no column list: its WMI provider refuses filtered queries on some
                    // versions ("Provider is not capable of the attempted operation"). Filter here instead.
                    using (var s = new System.Management.ManagementObjectSearcher(ns, "SELECT * FROM Sensor"))
                    {
                        s.Options.Timeout = TimeSpan.FromSeconds(2);
                        foreach (System.Management.ManagementObject o in s.Get())
                            using (o)
                            {
                                try
                                {
                                    string type = o["SensorType"] as string;
                                    if (type != "Fan" && type != "Temperature" && type != "Control") continue;
                                    list.Add(new Reading { Name = o["Name"] as string, Type = type, Hardware = (o["Parent"] ?? o["Identifier"]) as string, Value = Convert.ToDouble(o["Value"]) });
                                }
                                catch { }
                            }
                    }
                    if (list.Count > 0) { Source = "WMI"; Problem = null; return list; }
                    why.Add(ns + ": no sensors");
                }
                catch (Exception ex) { why.Add(ns + ": " + ex.Message.Trim()); }
            }
            // its web server (Options > Remote Web Server > Run). Newer builds publish only this, not WMI.
            foreach (var host in new[] { "127.0.0.1", "localhost" })
            {
                try
                {
                    var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create("http://" + host + ":" + Port + "/data.json");
                    req.Timeout = 1500; req.ReadWriteTimeout = 1500; req.Proxy = null;
                    using (var resp = req.GetResponse())
                    using (var rd = new StreamReader(resp.GetResponseStream()))
                    {
                        var root = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 1 << 24 }.DeserializeObject(rd.ReadToEnd()) as Dictionary<string, object>;
                        Walk(root, null, null, list);
                    }
                    if (list.Count > 0) { Source = "web"; Problem = null; return list; }
                    why.Add("web server: no sensors");
                    break;
                }
                catch (System.Net.WebException ex) when (ex.Response is System.Net.HttpWebResponse && ((System.Net.HttpWebResponse)ex.Response).StatusCode == System.Net.HttpStatusCode.Unauthorized)
                { why.Add("web server: asks for a password (turn off its authentication)"); break; }
                catch (Exception ex) { why.Add("web server: " + ex.Message.Trim()); }
            }
            Source = null;
            Problem = string.Join("\n", why.Distinct());
            return list;
        }

        /// <summary>The settings file LibreHardwareMonitor keeps next to its exe.</summary>
        public static string ConfigPath(string exe) { return exe == null ? null : Path.Combine(Path.GetDirectoryName(exe), "LibreHardwareMonitor.config"); }

        static void Walk(Dictionary<string, object> node, string hw, string group, List<Reading> list)
        {
            if (node == null) return;
            string text = node.ContainsKey("Text") ? node["Text"] as string : null;
            string val = node.ContainsKey("Value") ? node["Value"] as string : null;
            object kids; node.TryGetValue("Children", out kids);
            var arr = kids as object[];
            if ((arr == null || arr.Length == 0) && !string.IsNullOrEmpty(val))
            {
                var m = Regex.Match(val.Replace('\u00a0', ' '), @"(-?[0-9]+(?:[.,][0-9]+)?)\s*(RPM|°C|°F|%)");
                if (m.Success)
                {
                    string t = node.ContainsKey("Type") ? node["Type"] as string : null;
                    string type = t == "Fan" || t == "Temperature" || t == "Control" ? t
                        : m.Groups[2].Value == "RPM" ? "Fan" : m.Groups[2].Value.StartsWith("°") ? "Temperature" : group == "Controls" ? "Control" : null;
                    if (type != null) list.Add(new Reading { Name = text, Type = type, Hardware = hw, Value = ToC(double.Parse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture), m.Groups[2].Value) });
                }
                return;
            }
            if (arr == null) return;
            foreach (var k in arr)
            {
                var d = k as Dictionary<string, object>;
                if (d == null) continue;
                bool isGroup = text == "Fans" || text == "Temperatures" || text == "Controls";
                Walk(d, isGroup ? hw : (hw == null ? text : (text ?? hw)), isGroup ? text : group, list);
            }
        }

        static double ToC(double v, string unit) { return unit == "°F" ? (v - 32) * 5 / 9 : v; }

        /// <summary>Where winget put LibreHardwareMonitor (or a copy you unzipped yourself and ran), if anywhere.</summary>
        public static string FindExe()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("LibreHardwareMonitor")) using (p) try { return p.MainModule.FileName; } catch { }
            }
            catch { }
            foreach (var root in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Packages"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinGet\\Packages"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreHardwareMonitor"),
            })
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var d in Directory.GetDirectories(root, "*LibreHardwareMonitor*"))
                    {
                        var f = Directory.GetFiles(d, "LibreHardwareMonitor.exe", SearchOption.AllDirectories).FirstOrDefault();
                        if (f != null) return f;
                    }
                    var direct = Path.Combine(root, "LibreHardwareMonitor.exe");
                    if (File.Exists(direct)) return direct;
                }
                catch { }
            }
            return null;
        }

        public static bool Running() { try { var p = Process.GetProcessesByName("LibreHardwareMonitor"); foreach (var x in p) x.Dispose(); return p.Length > 0; } catch { return false; } }
    }
}
