using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace AllScope
{
    /// <summary>
    /// Precise mic analysis: a 4096-point spectrum on 1/12-octave points (40 Hz..16 kHz) in dBFS, a slow
    /// "average voice" spectrum that only learns while you're talking, level in dBFS (RMS, peak, peak hold),
    /// and clip count. Equalizer APO works inside Windows' audio engine, so what this hears already has the
    /// mic chain applied: toggle a filter and the average moves.
    /// </summary>
    internal sealed class MicAnalyzer : IDisposable
    {
        public const int Points = 112;               // 1/12 octave from 40 Hz to ~16 kHz
        public static readonly double[] Freq = new double[Points];
        static MicAnalyzer() { for (int i = 0; i < Points; i++) Freq[i] = 40 * Math.Pow(2, i / 12.0); }

        readonly object _lock = new object();
        readonly double[] _live = new double[Points], _avgPow = new double[Points];
        double _avgWeight;
        Thread _thread; volatile bool _stop;
        readonly string _guid; readonly bool _demo;
        public string Error, DeviceName;
        public bool Running { get; private set; }
        public double RmsDb = -120, PeakDb = -120, HoldDb = -120;
        public int Clips;
        DateTime _holdAt = DateTime.MinValue;
        /// <summary>Demo only: the chain's response, so the made-up voice changes when you tick filters.</summary>
        public Func<double, double> DemoChain;

        public MicAnalyzer(string guid, bool demo) { _guid = guid; _demo = demo; for (int i = 0; i < Points; i++) _live[i] = -120; }

        public void Start()
        {
            if (_thread != null) return;
            _stop = false;
            _thread = new Thread(_demo ? (ThreadStart)DemoLoop : Loop) { IsBackground = true, Name = "AllScope mic analyzer" };
            if (!_demo) _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }
        public void Stop() { _stop = true; var t = _thread; _thread = null; if (t != null && t != Thread.CurrentThread) t.Join(600); Running = false; }
        public void Dispose() { Stop(); }
        public void ResetAverage() { lock (_lock) { Array.Clear(_avgPow, 0, Points); _avgWeight = 0; Clips = 0; HoldDb = -120; } }

        /// <summary>Copies the live and average spectra (dBFS). Average is NaN until you've talked a little.</summary>
        public bool Read(double[] live, double[] avg)
        {
            lock (_lock)
            {
                Array.Copy(_live, live, Points);
                bool have = _avgWeight > 0.5;
                for (int i = 0; i < Points; i++) avg[i] = have ? 10 * Math.Log10(_avgPow[i] / _avgWeight + 1e-14) : double.NaN;
                return have;
            }
        }

        /// <summary>How much voice the average has heard (0..1), so the view can say "keep talking".</summary>
        public double Confidence { get { lock (_lock) return Math.Min(1, _avgWeight / 60); } }

        // ------------------------------------------------------------------ capture

        void Loop()
        {
            AudioCapture.IMMDeviceEnumerator en = null; AudioCapture.IMMDevice dev = null; AudioCapture.IAudioClient client = null; AudioCapture.IAudioCaptureClient cap = null;
            IntPtr fmtPtr = IntPtr.Zero;
            try
            {
                en = (AudioCapture.IMMDeviceEnumerator)new AudioCapture.MMDeviceEnumeratorCom();
                if (string.IsNullOrEmpty(_guid) || en.GetDevice("{0.0.1.00000000}." + _guid, out dev) != 0 || dev == null)
                    Check(en.GetDefaultAudioEndpoint(1, 1, out dev));
                var iid = typeof(AudioCapture.IAudioClient).GUID; object o;
                Check(dev.Activate(ref iid, 1, IntPtr.Zero, out o)); client = (AudioCapture.IAudioClient)o;
                Check(client.GetMixFormat(out fmtPtr));
                var fmt = (AudioCapture.WaveFormatEx)Marshal.PtrToStructure(fmtPtr, typeof(AudioCapture.WaveFormatEx));
                bool isFloat = fmt.wFormatTag == 3 || (fmt.wFormatTag == 0xFFFE && fmt.wBitsPerSample == 32);
                int ch = Math.Max(1, (int)fmt.nChannels), rate = (int)fmt.nSamplesPerSec, bits = fmt.wBitsPerSample;
                Check(client.Initialize(0, 0, 1000000 /* 100 ms */, 0, fmtPtr, IntPtr.Zero));
                var ic = typeof(AudioCapture.IAudioCaptureClient).GUID;
                Check(client.GetService(ref ic, out o)); cap = (AudioCapture.IAudioCaptureClient)o;
                Check(client.Start());
                Running = true; Error = null;
                const int N = 4096, Hop = 1024;
                var ring = new float[N]; int pos = 0, fresh = 0;
                while (!_stop)
                {
                    Thread.Sleep(10);
                    int packet; Check(cap.GetNextPacketSize(out packet));
                    while (packet > 0)
                    {
                        IntPtr data; int frames, flags; long p1, p2;
                        Check(cap.GetBuffer(out data, out frames, out flags, out p1, out p2));
                        bool silent = (flags & 2) != 0;
                        for (int f = 0; f < frames; f++)
                        {
                            float s = 0;
                            if (!silent)
                                for (int c = 0; c < Math.Min(2, ch); c++)   // a mic on input 1 is often only in one channel: take the louder side
                                {
                                    int off = (f * ch + c) * (bits / 8);
                                    float v = isFloat ? BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(data, off)), 0) : bits == 16 ? Marshal.ReadInt16(data, off) / 32768f : bits == 24 ? ((Marshal.ReadByte(data, off) | (Marshal.ReadByte(data, off + 1) << 8) | ((sbyte)Marshal.ReadByte(data, off + 2) << 16)) / 8388608f) : Marshal.ReadInt32(data, off) / 2147483648f;
                                    if (Math.Abs(v) > Math.Abs(s)) s = v;
                                }
                            ring[pos] = s; pos = (pos + 1) % N; fresh++;
                            if (fresh >= Hop)
                            {
                                fresh = 0;
                                var win = new float[N];
                                for (int i = 0; i < N; i++) win[i] = ring[(pos + i) % N];
                                Analyze(win, Hop, rate);
                            }
                        }
                        cap.ReleaseBuffer(frames);
                        Check(cap.GetNextPacketSize(out packet));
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

        /// <summary>
        /// One analysis step over the last N samples (the newest <paramref name="hop"/> are new). Public for tests.
        /// </summary>
        internal void Analyze(float[] win, int hop, int rate)
        {
            int n = win.Length;
            // level over the new samples only
            double sum = 0, pk = 0; int clips = 0;
            for (int i = n - hop; i < n; i++) { double a = Math.Abs(win[i]); sum += a * a; if (a > pk) pk = a; if (a >= 0.999) clips++; }
            double rms = Math.Sqrt(sum / hop);
            double rmsDb = 20 * Math.Log10(rms + 1e-9), pkDb = 20 * Math.Log10(pk + 1e-9);
            var pow = Spectrum(win, rate);
            lock (_lock)
            {
                RmsDb = rmsDb; PeakDb = pkDb; Clips += clips > 0 ? 1 : 0;
                if (pkDb >= HoldDb || (DateTime.UtcNow - _holdAt).TotalSeconds > 2) { HoldDb = pkDb; _holdAt = DateTime.UtcNow; }
                for (int i = 0; i < Points; i++)
                {
                    double db = 10 * Math.Log10(pow[i] + 1e-14);
                    _live[i] = db > _live[i] ? _live[i] + (db - _live[i]) * 0.7 : _live[i] + (db - _live[i]) * 0.25;
                }
                // the average only learns from voice (louder than −55 dBFS), so pauses don't drag it down;
                // older talk fades with a ~6 s memory, so a change shows up within a few sentences
                if (rmsDb > -55)
                {
                    const double keep = 0.985;
                    for (int i = 0; i < Points; i++) _avgPow[i] = _avgPow[i] * keep + pow[i];
                    _avgWeight = _avgWeight * keep + 1;
                }
            }
        }

        /// <summary>Power on the 1/12-octave points, scaled so a full-scale sine reads 0 dBFS.</summary>
        internal static double[] Spectrum(float[] win, int rate)
        {
            int n = win.Length;
            var re = new double[n]; var im = new double[n];
            for (int i = 0; i < n; i++) re[i] = win[i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)));
            AudioCapture.FftPublic(re, im);
            var p = new double[n / 2];
            double norm = n / 4.0;   // Hann window: sum = n/2, amplitude of a sine = |X| / (n/4)
            // Hann spreads a tone's power over ~1.5 bins (its noise bandwidth): divide so a band's summed power is right
            for (int k = 0; k < n / 2; k++) { double a = Math.Sqrt(re[k] * re[k] + im[k] * im[k]) / norm; p[k] = a * a / 1.5; }
            var outp = new double[Points];
            double binHz = (double)rate / n;
            for (int i = 0; i < Points; i++)
            {
                double f1 = Freq[i] / Math.Pow(2, 1 / 24.0), f2 = Freq[i] * Math.Pow(2, 1 / 24.0);
                int k1 = (int)Math.Ceiling(f1 / binHz), k2 = (int)Math.Floor(f2 / binHz);
                if (k2 >= k1)
                {
                    double s = 0; for (int k = k1; k <= k2 && k < p.Length; k++) s += p[k];
                    outp[i] = s;   // summed power in the band
                }
                else
                {
                    // band narrower than one FFT bin (low notes): interpolate the bin power, scaled to the band's share
                    double kf = Freq[i] / binHz; int k0 = Math.Max(1, Math.Min(p.Length - 2, (int)kf)); double t = kf - k0;
                    outp[i] = (p[k0] * (1 - t) + p[k0 + 1] * t) * Math.Min(1, (f2 - f1) / binHz);
                }
            }
            return outp;
        }

        // ------------------------------------------------------------------ demo

        void DemoLoop()
        {
            Running = true;
            var rnd = new Random(7);
            double t = 0;
            while (!_stop)
            {
                Thread.Sleep(21);
                t += 0.021;
                // syllables: ~4 a second with pauses between sentences
                double env = Math.Max(0, Math.Sin(t * 2 * Math.PI * 2.1)) * (Math.Sin(t * 0.7) > -0.6 ? 1 : 0);
                double lvl = -28 + 14 * env + rnd.NextDouble() * 2;
                var pow = new double[Points];
                for (int i = 0; i < Points; i++)
                {
                    double f = Freq[i];
                    // a male-ish voice: body around 120-250 Hz, formants ~500, 1.5k, 2.8k, falling above 4k, plus room rumble
                    double db = lvl - 4 - 6 * Math.Abs(Math.Log(f / 180, 2)) * (f < 180 ? 1.6 : 0.55)
                        + 5 * Math.Exp(-Math.Pow(Math.Log(f / 500, 2) * 2.2, 2)) + 4 * Math.Exp(-Math.Pow(Math.Log(f / 1500, 2) * 2.5, 2)) + 3 * Math.Exp(-Math.Pow(Math.Log(f / 2800, 2) * 3, 2))
                        - (f > 4000 ? 9 * Math.Log(f / 4000, 2) : 0);
                    if (f < 70) db = Math.Max(db, -52 + rnd.NextDouble() * 3);   // rumble
                    db += (rnd.NextDouble() - 0.5) * 5;
                    if (env < 0.05) db = -78 + rnd.NextDouble() * 6 - (f > 3000 ? 6 : 0);
                    else if (DemoChain != null) db += DemoChain(f);
                    pow[i] = Math.Pow(10, db / 10);
                }
                double pk = lvl + 9 + rnd.NextDouble() * 2;
                lock (_lock)
                {
                    RmsDb = env < 0.05 ? -70 : lvl; PeakDb = env < 0.05 ? -62 : pk;
                    if (PeakDb >= HoldDb || (DateTime.UtcNow - _holdAt).TotalSeconds > 2) { HoldDb = PeakDb; _holdAt = DateTime.UtcNow; }
                    for (int i = 0; i < Points; i++)
                    {
                        double db = 10 * Math.Log10(pow[i]);
                        _live[i] = db > _live[i] ? _live[i] + (db - _live[i]) * 0.7 : _live[i] + (db - _live[i]) * 0.25;
                    }
                    if (env >= 0.05) { for (int i = 0; i < Points; i++) _avgPow[i] = _avgPow[i] * 0.985 + pow[i]; _avgWeight = _avgWeight * 0.985 + 1; }
                }
            }
            Running = false;
        }
    }
}
