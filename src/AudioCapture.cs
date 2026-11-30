using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace AllScope
{
    /// <summary>
    /// Listens to whatever Windows is playing (WASAPI loopback on the default output) and turns it into spectrum
    /// bands for the visualizer. Read-only: it never changes the sound. Silent when nothing plays.
    /// </summary>
    internal sealed class AudioCapture : IDisposable
    {
        public const int Bars = 64;
        readonly float[] _bars = new float[Bars];
        readonly float[] _peaks = new float[Bars];
        readonly object _lock = new object();
        Thread _thread;
        volatile bool _stop;
        public string Error;
        public bool Running { get; private set; }
        public float Level;           // overall loudness 0..1
        readonly bool _demo;
        public string DefaultRenderId;   // "{0.0.0.00000000}.{guid}" of Windows' default output

        public AudioCapture(bool demo) { _demo = demo; }

        public void Start()
        {
            if (_thread != null) return;
            _stop = false;
            _thread = new Thread(_demo ? (ThreadStart)DemoLoop : Loop) { IsBackground = true, Name = "AllScope audio visualizer" };
            if (!_demo) _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        public void Stop()
        {
            _stop = true;
            var t = _thread; _thread = null;
            if (t != null && t != Thread.CurrentThread) t.Join(500);
            Running = false;
        }

        public void Dispose() { Stop(); }

        /// <summary>Copies the current bars (0..1) and peak caps.</summary>
        public void Read(float[] bars, float[] peaks)
        {
            lock (_lock) { Array.Copy(_bars, bars, Bars); Array.Copy(_peaks, peaks, Bars); }
        }

        /// <summary>Windows' default output device ID, for picking a sensible device the first time.</summary>
        public static string DefaultDeviceId(bool capture)
        {
            try
            {
                var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                IMMDevice dev;
                if (en.GetDefaultAudioEndpoint(capture ? 1 : 0, 1, out dev) != 0 || dev == null) return null;
                string id; dev.GetId(out id);
                Marshal.ReleaseComObject(dev); Marshal.ReleaseComObject(en);
                return id;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ capture

        void Loop()
        {
            IMMDeviceEnumerator en = null; IMMDevice dev = null; IAudioClient client = null; IAudioCaptureClient cap = null;
            IntPtr fmtPtr = IntPtr.Zero;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                Check(en.GetDefaultAudioEndpoint(0, 1, out dev));   // eRender, eMultimedia
                string id; dev.GetId(out id); DefaultRenderId = id;
                object o; var iid = typeof(IAudioClient).GUID;
                Check(dev.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out o));
                client = (IAudioClient)o;
                Check(client.GetMixFormat(out fmtPtr));
                var fmt = (WaveFormatEx)Marshal.PtrToStructure(fmtPtr, typeof(WaveFormatEx));
                bool isFloat = fmt.wFormatTag == 3 || (fmt.wFormatTag == 0xFFFE && fmt.wBitsPerSample == 32);
                int ch = Math.Max(1, (int)fmt.nChannels), rate = (int)fmt.nSamplesPerSec, bits = fmt.wBitsPerSample;
                Check(client.Initialize(0 /* shared */, 0x00020000 /* LOOPBACK */, 10000000 /* 1 s buffer */, 0, fmtPtr, IntPtr.Zero));
                var iidc = typeof(IAudioCaptureClient).GUID;
                object co; Check(client.GetService(ref iidc, out co));
                cap = (IAudioCaptureClient)co;
                Check(client.Start());
                Running = true; Error = null;
                const int N = 2048;
                var ring = new float[N]; int pos = 0, fresh = 0;
                var lastData = DateTime.UtcNow;
                while (!_stop)
                {
                    Thread.Sleep(15);
                    int packet;
                    Check(cap.GetNextPacketSize(out packet));
                    while (packet > 0)
                    {
                        IntPtr data; int frames; int flags; long p1, p2;
                        Check(cap.GetBuffer(out data, out frames, out flags, out p1, out p2));
                        bool silent = (flags & 2) != 0;
                        for (int f = 0; f < frames; f++)
                        {
                            float s = 0;
                            if (!silent)
                                for (int c = 0; c < Math.Min(2, ch); c++)
                                {
                                    int off = (f * ch + c) * (bits / 8);
                                    s += isFloat ? BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(data, off)), 0)
                                         : bits == 16 ? Marshal.ReadInt16(data, off) / 32768f
                                         : bits == 32 ? Marshal.ReadInt32(data, off) / 2147483648f : 0;
                                }
                            ring[pos] = s / Math.Min(2, ch); pos = (pos + 1) % N; fresh++;
                        }
                        cap.ReleaseBuffer(frames);
                        if (frames > 0) lastData = DateTime.UtcNow;
                        Check(cap.GetNextPacketSize(out packet));
                    }
                    // Windows sends nothing at all while nothing plays: let the bars fall
                    if ((DateTime.UtcNow - lastData).TotalMilliseconds > 120) { Analyze(null, rate); continue; }
                    if (fresh >= 512)
                    {
                        fresh = 0;
                        var win = new float[N];
                        for (int i = 0; i < N; i++) win[i] = ring[(pos + i) % N];
                        Analyze(win, rate);
                    }
                }
                client.Stop();
            }
            catch (Exception ex) { Error = ex.Message; }
            finally
            {
                Running = false;
                if (fmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fmtPtr);
                foreach (var c in new object[] { cap, client, dev, en }) if (c != null) try { Marshal.ReleaseComObject(c); } catch { }
            }
        }

        static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

        // ------------------------------------------------------------------ spectrum

        /// <summary>FFT → 64 log-spaced bands (40 Hz..16 kHz) in dB, smoothed: fast up, slow down, with falling peak caps.</summary>
        void Analyze(float[] win, int rate)
        {
            var target = new float[Bars];
            float level = 0;
            if (win != null)
            {
                int n = win.Length;
                var re = new double[n]; var im = new double[n];
                for (int i = 0; i < n; i++) { double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)); re[i] = win[i] * w; level = Math.Max(level, Math.Abs(win[i])); }
                Fft(re, im);
                double lo = Math.Log10(40), hi = Math.Log10(16000);
                for (int b = 0; b < Bars; b++)
                {
                    double f1 = Math.Pow(10, lo + (hi - lo) * b / Bars), f2 = Math.Pow(10, lo + (hi - lo) * (b + 1) / Bars);
                    int k1 = Math.Max(1, (int)(f1 * n / rate)), k2 = Math.Max(k1 + 1, (int)(f2 * n / rate));
                    double mag = 0;
                    for (int k = k1; k < k2 && k < n / 2; k++) mag = Math.Max(mag, Math.Sqrt(re[k] * re[k] + im[k] * im[k]));
                    double db = 20 * Math.Log10(mag / (n / 4.0) + 1e-9);   // ~0 dB for a full-scale sine
                    // treble naturally has less energy: tilt +3 dB/octave so the display looks even
                    db += 3 * Math.Log(((f1 + f2) / 2) / 1000, 2);
                    target[b] = (float)Math.Max(0, Math.Min(1, (db + 60) / 60));
                }
            }
            lock (_lock)
            {
                Level = Level * 0.8f + level * 0.2f;
                for (int b = 0; b < Bars; b++)
                {
                    float v = _bars[b];
                    v = target[b] > v ? v + (target[b] - v) * 0.6f : v - Math.Min(v, 0.035f);
                    _bars[b] = v;
                    _peaks[b] = v >= _peaks[b] ? v : Math.Max(0, _peaks[b] - 0.012f);
                }
            }
        }

        internal static void FftPublic(double[] re, double[] im) { Fft(re, im); }
        static void Fft(double[] re, double[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { double t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = -2 * Math.PI / len, wr = Math.Cos(ang), wi = Math.Sin(ang);
                for (int i = 0; i < n; i += len)
                {
                    double cr = 1, ci = 0;
                    for (int k = 0; k < len / 2; k++)
                    {
                        int a = i + k, b = i + k + len / 2;
                        double xr = re[b] * cr - im[b] * ci, xi = re[b] * ci + im[b] * cr;
                        re[b] = re[a] - xr; im[b] = im[a] - xi; re[a] += xr; im[a] += xi;
                        double t = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = t;
                    }
                }
            }
        }

        // demo: a made-up song so the visualizer has something to show
        void DemoLoop()
        {
            var rnd = new Random(3);
            Running = true;
            double t = 0;
            while (!_stop)
            {
                Thread.Sleep(30);
                t += 0.03;
                var target = new float[Bars];
                bool beat = (t % 0.5) < 0.08;
                for (int b = 0; b < Bars; b++)
                {
                    double x = (double)b / Bars;
                    double v = 0.75 - x * 0.45 + 0.12 * Math.Sin(t * 3 + b * 0.4) + rnd.NextDouble() * 0.12;
                    if (b < 8 && beat) v += 0.25;
                    if (b > 20 && b < 34) v += 0.1 * Math.Sin(t * 5);
                    target[b] = (float)Math.Max(0, Math.Min(1, v));
                }
                lock (_lock)
                {
                    for (int b = 0; b < Bars; b++)
                    {
                        float v = _bars[b];
                        v = target[b] > v ? v + (target[b] - v) * 0.6f : v - Math.Min(v, 0.035f);
                        _bars[b] = v; _peaks[b] = v >= _peaks[b] ? v : Math.Max(0, _peaks[b] - 0.012f);
                    }
                    Level = 0.6f;
                }
            }
            Running = false;
        }

        // ------------------------------------------------------------------ COM

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        internal struct WaveFormatEx { public ushort wFormatTag; public ushort nChannels; public uint nSamplesPerSec; public uint nAvgBytesPerSec; public ushort nBlockAlign; public ushort wBitsPerSample; public ushort cbSize; }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] internal class MMDeviceEnumeratorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        }

        [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioRenderClient
        {
            [PreserveSig] int GetBuffer(int frames, out IntPtr data);
            [PreserveSig] int ReleaseBuffer(int frames, int flags);
        }

        // ------------------------------------------------------------------ talkback

        /// <summary>
        /// Talkback: plays the microphone (after Equalizer APO's mic chain) to an output so you can hear your changes
        /// live. Use headphones: through speakers it feeds back.
        /// </summary>
        internal sealed class Talkback : IDisposable
        {
            Thread _t; volatile bool _stop;
            public string Error; public bool Running { get; private set; }
            public float Level;
            readonly string _inGuid, _outGuid;
            public float Gain = 1f;

            public Talkback(string inGuid, string outGuid) { _inGuid = inGuid; _outGuid = outGuid; }

            public void Start() { if (_t != null) return; _stop = false; _t = new Thread(Loop) { IsBackground = true, Name = "AllScope talkback" }; _t.SetApartmentState(ApartmentState.MTA); _t.Start(); }
            public void Stop() { _stop = true; var t = _t; _t = null; if (t != null && t != Thread.CurrentThread) t.Join(500); Running = false; }
            public void Dispose() { Stop(); }

            static IMMDevice Open(IMMDeviceEnumerator en, string guid, bool capture)
            {
                IMMDevice d = null;
                if (!string.IsNullOrEmpty(guid) && en.GetDevice((capture ? "{0.0.1.00000000}." : "{0.0.0.00000000}.") + guid, out d) == 0 && d != null) return d;
                Check(en.GetDefaultAudioEndpoint(capture ? 1 : 0, 1, out d));
                return d;
            }

            void Loop()
            {
                IMMDeviceEnumerator en = null; IMMDevice din = null, dout = null; IAudioClient cin = null, cout = null; IAudioCaptureClient cap = null; IAudioRenderClient ren = null;
                IntPtr fin = IntPtr.Zero, fout = IntPtr.Zero;
                try
                {
                    en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                    din = Open(en, _inGuid, true); dout = Open(en, _outGuid, false);
                    var iid = typeof(IAudioClient).GUID; object o;
                    Check(din.Activate(ref iid, 1, IntPtr.Zero, out o)); cin = (IAudioClient)o;
                    Check(dout.Activate(ref iid, 1, IntPtr.Zero, out o)); cout = (IAudioClient)o;
                    Check(cin.GetMixFormat(out fin)); Check(cout.GetMixFormat(out fout));
                    var a = (WaveFormatEx)Marshal.PtrToStructure(fin, typeof(WaveFormatEx));
                    var b = (WaveFormatEx)Marshal.PtrToStructure(fout, typeof(WaveFormatEx));
                    Check(cin.Initialize(0, 0, 400000 /* 40 ms */, 0, fin, IntPtr.Zero));
                    Check(cout.Initialize(0, 0, 600000 /* 60 ms */, 0, fout, IntPtr.Zero));
                    var ic = typeof(IAudioCaptureClient).GUID; var ir = typeof(IAudioRenderClient).GUID;
                    Check(cin.GetService(ref ic, out o)); cap = (IAudioCaptureClient)o;
                    Check(cout.GetService(ref ir, out o)); ren = (IAudioRenderClient)o;
                    int outFrames; Check(cout.GetBufferSize(out outFrames));
                    Check(cin.Start()); Check(cout.Start());
                    Running = true; Error = null;
                    bool inFloat = a.wFormatTag == 3 || (a.wFormatTag == 0xFFFE && a.wBitsPerSample == 32), outFloat = b.wFormatTag == 3 || (b.wFormatTag == 0xFFFE && b.wBitsPerSample == 32);
                    int ich = Math.Max(1, (int)a.nChannels), och = Math.Max(1, (int)b.nChannels);
                    double step = (double)a.nSamplesPerSec / b.nSamplesPerSec;   // simple rate conversion
                    var q = new System.Collections.Generic.List<float>(48000);
                    double frac = 0;
                    while (!_stop)
                    {
                        Thread.Sleep(4);
                        int packet; Check(cap.GetNextPacketSize(out packet));
                        while (packet > 0)
                        {
                            IntPtr data; int frames, flags; long p1, p2;
                            Check(cap.GetBuffer(out data, out frames, out flags, out p1, out p2));
                            bool silent = (flags & 2) != 0;
                            float peak = 0;
                            for (int f = 0; f < frames; f++)
                            {
                                float s = 0;
                                if (!silent)
                                {
                                    // a mic on input 1 is usually only in the left channel: take the louder side
                                    for (int c = 0; c < Math.Min(2, ich); c++)
                                    {
                                        int off = (f * ich + c) * (a.wBitsPerSample / 8);
                                        float v = inFloat ? BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(data, off)), 0) : a.wBitsPerSample == 16 ? Marshal.ReadInt16(data, off) / 32768f : Marshal.ReadInt32(data, off) / 2147483648f;
                                        if (Math.Abs(v) > Math.Abs(s)) s = v;
                                    }
                                }
                                q.Add(s * Gain); peak = Math.Max(peak, Math.Abs(s));
                            }
                            Level = Level * 0.7f + peak * 0.3f;
                            cap.ReleaseBuffer(frames);
                            Check(cap.GetNextPacketSize(out packet));
                        }
                        // keep the delay short: drop old audio if we fall behind
                        if (q.Count > a.nSamplesPerSec / 10) q.RemoveRange(0, q.Count - (int)(a.nSamplesPerSec / 25));
                        int pad; Check(cout.GetCurrentPadding(out pad));
                        int room = outFrames - pad;
                        int can = (int)((q.Count - 1 - frac) / step);
                        int n = Math.Min(room, can);
                        if (n <= 0) continue;
                        IntPtr buf; Check(ren.GetBuffer(n, out buf));
                        for (int f = 0; f < n; f++)
                        {
                            int i0 = (int)frac; double t = frac - i0;
                            float s = (float)(q[i0] * (1 - t) + q[Math.Min(q.Count - 1, i0 + 1)] * t);
                            s = Math.Max(-1f, Math.Min(1f, s));
                            for (int c = 0; c < och; c++)
                            {
                                int off = (f * och + c) * (b.wBitsPerSample / 8);
                                if (outFloat) Marshal.WriteInt32(buf, off, BitConverter.ToInt32(BitConverter.GetBytes(s), 0));
                                else if (b.wBitsPerSample == 16) Marshal.WriteInt16(buf, off, (short)(s * 32767));
                                else Marshal.WriteInt32(buf, off, (int)(s * 2147483647.0));
                            }
                            frac += step;
                        }
                        ren.ReleaseBuffer(n, 0);
                        int used = (int)frac; q.RemoveRange(0, Math.Min(used, q.Count)); frac -= used;
                    }
                    cin.Stop(); cout.Stop();
                }
                catch (Exception ex) { Error = ex.Message; }
                finally
                {
                    Running = false;
                    if (fin != IntPtr.Zero) Marshal.FreeCoTaskMem(fin);
                    if (fout != IntPtr.Zero) Marshal.FreeCoTaskMem(fout);
                    foreach (var c in new object[] { cap, ren, cin, cout, din, dout, en }) if (c != null) try { Marshal.ReleaseComObject(c); } catch { }
                }
            }
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr props);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
            [PreserveSig] int GetBufferSize(out int frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out int padding);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr handle);
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, out long devicePosition, out long qpcPosition);
            [PreserveSig] int ReleaseBuffer(int frames);
            [PreserveSig] int GetNextPacketSize(out int frames);
        }
    }
}
