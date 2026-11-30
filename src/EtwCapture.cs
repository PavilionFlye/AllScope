using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AllScope
{
    /// <summary>
    /// Reads Windows' built-in network and DNS event streams (ETW) in real time:
    ///   Microsoft-Windows-Kernel-Network : bytes sent/received per process and remote address
    ///   Microsoft-Windows-DNS-Client     : which hostnames each process looked up, and the IPs returned
    /// Read-only and passive: nothing is injected into, or hooked in, any game.
    /// </summary>
    internal sealed unsafe class EtwCapture : IDisposable
    {
        public const string SessionName = "AllScope-Network";
        static readonly Guid KernelNetwork = new Guid("7DD42A49-5329-4832-8DFD-43D979153A88");
        static readonly Guid DnsClient = new Guid("1C95126E-7EEA-49A9-A3FE-A378B03DDB4D");
        const int PropsBufferSize = Native.PROPS_STRUCT_SIZE + 1024 * 2;

        readonly TrafficMonitor _monitor;
        ulong _session;
        ulong _trace = Native.INVALID_PROCESSTRACE_HANDLE;
        IntPtr _props = IntPtr.Zero;
        IntPtr _loggerName = IntPtr.Zero;
        Thread _thread;
        Native.EventRecordCallback _callback;   // kept alive for the lifetime of the trace
        readonly byte[] _layoutState = new byte[64];   // per event id: 0..2 = checks passed, 10 = trusted, 20 = use TDH
        readonly Dictionary<string, IntPtr> _propNames = new Dictionary<string, IntPtr>();
        readonly byte[] _tdhBuf = new byte[512];

        public string Error;
        public bool DnsEnabled;
        public long DnsAnswers;
        volatile bool _running;

        public EtwCapture(TrafficMonitor monitor) { _monitor = monitor; }

        public bool Running { get { return _running; } }

        static IntPtr BuildProperties()
        {
            IntPtr p = Marshal.AllocHGlobal(PropsBufferSize);
            Marshal.Copy(new byte[PropsBufferSize], 0, p, PropsBufferSize);
            Marshal.WriteInt32(p, Native.OFF_WNODE_BUFFERSIZE, PropsBufferSize);
            Marshal.Copy(Guid.NewGuid().ToByteArray(), 0, p + Native.OFF_WNODE_GUID, 16);
            Marshal.WriteInt32(p, Native.OFF_WNODE_CLIENTCONTEXT, 1);                          // QPC timestamps
            Marshal.WriteInt32(p, Native.OFF_WNODE_FLAGS, (int)Native.WNODE_FLAG_TRACED_GUID);
            Marshal.WriteInt32(p, Native.OFF_BUFFERSIZE, 64);                                  // KB per buffer
            Marshal.WriteInt32(p, Native.OFF_MINBUFFERS, 8);
            Marshal.WriteInt32(p, Native.OFF_MAXBUFFERS, 64);
            Marshal.WriteInt32(p, Native.OFF_LOGFILEMODE, (int)Native.EVENT_TRACE_REAL_TIME_MODE);
            Marshal.WriteInt32(p, Native.OFF_FLUSHTIMER, 1);                                   // deliver at least every second
            Marshal.WriteInt32(p, Native.OFF_LOGFILENAMEOFFSET, 0);
            Marshal.WriteInt32(p, Native.OFF_LOGGERNAMEOFFSET, Native.PROPS_STRUCT_SIZE);
            return p;
        }

        static void StopSession(string name)
        {
            IntPtr p = BuildProperties();
            try { Native.ControlTrace(0, name, p, Native.EVENT_TRACE_CONTROL_STOP); }
            finally { Marshal.FreeHGlobal(p); }
        }

        public bool Start()
        {
            try
            {
                int lfSize = Marshal.SizeOf(typeof(EVENT_TRACE_LOGFILEW));
                int recSize = Marshal.SizeOf(typeof(EVENT_RECORD));
                if (IntPtr.Size != 8 || lfSize != 448 || recSize != 112)
                    Log.Write("Unexpected interop sizes: ptr=" + IntPtr.Size + " logfile=" + lfSize + " record=" + recSize);

                _props = BuildProperties();
                uint rc = Native.StartTrace(out _session, SessionName, _props);
                if (rc == Native.ERROR_ALREADY_EXISTS)
                {
                    // left over from a previous run that didn't shut down cleanly
                    StopSession(SessionName);
                    Marshal.FreeHGlobal(_props);
                    _props = BuildProperties();
                    rc = Native.StartTrace(out _session, SessionName, _props);
                }
                if (rc != 0)
                {
                    Error = rc == 5 ? "Access denied - AllScope must run as administrator." : "Couldn't start the Windows event session (error " + rc + ").";
                    Log.Write("StartTrace failed: " + rc);
                    return false;
                }

                Guid g = KernelNetwork;
                rc = Native.EnableTraceEx2(_session, ref g, Native.EVENT_CONTROL_CODE_ENABLE_PROVIDER, 5, 0x30, 0, 0, IntPtr.Zero);
                if (rc != 0)
                {
                    Error = "Couldn't enable network events (error " + rc + ").";
                    Log.Write("Enable Kernel-Network failed: " + rc);
                    Stop();
                    return false;
                }
                g = DnsClient;
                rc = Native.EnableTraceEx2(_session, ref g, Native.EVENT_CONTROL_CODE_ENABLE_PROVIDER, 5, ulong.MaxValue, 0, 0, IntPtr.Zero);
                DnsEnabled = rc == 0;
                if (!DnsEnabled) Log.Write("Enable DNS-Client failed: " + rc);

                _callback = OnEvent;
                _loggerName = Marshal.StringToHGlobalUni(SessionName);
                var lf = new EVENT_TRACE_LOGFILEW();
                lf.LoggerName = _loggerName;
                lf.ProcessTraceMode = Native.PROCESS_TRACE_MODE_REAL_TIME | Native.PROCESS_TRACE_MODE_EVENT_RECORD;
                lf.EventRecordCallback = Marshal.GetFunctionPointerForDelegate(_callback);
                _trace = Native.OpenTrace(ref lf);
                if (_trace == Native.INVALID_PROCESSTRACE_HANDLE)
                {
                    int err = Marshal.GetLastWin32Error();
                    Error = "Couldn't open the event session (error " + err + ").";
                    Log.Write("OpenTrace failed: " + err);
                    Stop();
                    return false;
                }

                _running = true;
                _thread = new Thread(() =>
                {
                    try
                    {
                        uint prc = Native.ProcessTrace(new[] { _trace }, 1, IntPtr.Zero, IntPtr.Zero);
                        if (prc != 0) Log.Write("ProcessTrace ended: " + prc);
                    }
                    catch (Exception ex) { Log.Write("ProcessTrace threw: " + ex); }
                    _running = false;
                }) { IsBackground = true, Name = "ETW consumer" };
                _thread.Start();
                Log.Write("ETW session started (DNS events: " + DnsEnabled + ")");
                return true;
            }
            catch (Exception ex)
            {
                Error = "Event session error: " + ex.Message;
                Log.Write("ETW start: " + ex);
                Stop();
                return false;
            }
        }

        void OnEvent(IntPtr p)
        {
            try
            {
                var r = (EVENT_RECORD*)p;
                if (r->ProviderId == KernelNetwork) HandleNet(p, r);
                else if (r->ProviderId == DnsClient && r->Id == 3008) HandleDns(p, r);
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
        }

        static ushort Swap(ushort v) { return (ushort)((v >> 8) | (v << 8)); }

        void HandleNet(IntPtr p, EVENT_RECORD* r)
        {
            int id = r->Id;
            bool v6, udp, send;
            switch (id)
            {
                case 10: v6 = false; udp = false; send = true; break;   // TCP send IPv4
                case 11: v6 = false; udp = false; send = false; break;  // TCP recv IPv4
                case 26: v6 = true; udp = false; send = true; break;    // TCP send IPv6
                case 27: v6 = true; udp = false; send = false; break;   // TCP recv IPv6
                case 42: v6 = false; udp = true; send = true; break;    // UDP send IPv4
                case 43: v6 = false; udp = true; send = false; break;   // UDP recv IPv4
                case 58: v6 = true; udp = true; send = true; break;     // UDP send IPv6
                case 59: v6 = true; udp = true; send = false; break;    // UDP recv IPv6
                default: return;
            }

            byte* d = (byte*)r->UserData;
            int len = r->UserDataLength;
            int pid, size, dport, sport;
            NetAddr daddr, saddr;

            byte state = _layoutState[id];
            if (state == 20)
            {
                if (!ReadNetViaTdh(p, out pid, out size, out daddr, out saddr, out dport, out sport)) return;
            }
            else
            {
                if (len < (v6 ? 44 : 20)) return;
                // Template: PID, size, daddr, saddr, dport, sport, ... (ports in network byte order)
                pid = *(int*)d;
                size = *(int*)(d + 4);
                if (!v6)
                {
                    daddr = NetAddr.FromV4(d + 8);
                    saddr = NetAddr.FromV4(d + 12);
                    dport = Swap(*(ushort*)(d + 16));
                    sport = Swap(*(ushort*)(d + 18));
                }
                else
                {
                    daddr = NetAddr.FromV6(d + 8);
                    saddr = NetAddr.FromV6(d + 24);
                    dport = Swap(*(ushort*)(d + 40));
                    sport = Swap(*(ushort*)(d + 42));
                }

                if (state < 10)
                {
                    // Double-check our fixed layout against Windows' own schema for the first few events.
                    uint tpid, tsize;
                    bool okPid = TdhU32(p, "PID", out tpid), okSize = TdhU32(p, "size", out tsize);
                    if (!okPid || !okSize) _layoutState[id] = 10;
                    else if (tpid == (uint)pid && tsize == (uint)size) _layoutState[id] = (byte)(state + 1 >= 3 ? 10 : state + 1);
                    else
                    {
                        _layoutState[id] = 20;
                        Log.Write("Kernel-Network event " + id + " layout differs; switching to schema-based parsing");
                        if (!ReadNetViaTdh(p, out pid, out size, out daddr, out saddr, out dport, out sport)) return;
                    }
                }
            }

            _monitor.OnTraffic(pid, daddr, dport, saddr, sport, udp, send, size);
        }

        void HandleDns(IntPtr p, EVENT_RECORD* r)
        {
            string name = TdhString(p, "QueryName");
            string results = TdhString(p, "QueryResults");
            uint status;
            if (!TdhU32(p, "QueryStatus", out status)) status = 0;
            if (name == null || results == null)
            {
                if (!ManualDns(r, out name, out status, out results)) return;
            }
            if (status != 0 || string.IsNullOrEmpty(results)) return;
            var addrs = new List<NetAddr>();
            var aliases = new List<string>();
            bool sinkholed;
            DnsResults.Parse(results, addrs, aliases, out sinkholed);
            if (addrs.Count == 0)
            {
                if (sinkholed) _monitor.OnSinkholed((int)r->ProcessId, name);
                return;
            }
            DnsAnswers++;
            _monitor.Names.OnDnsAnswer((int)r->ProcessId, name, addrs, aliases);
        }

        static bool ManualDns(EVENT_RECORD* r, out string name, out uint status, out string results)
        {
            name = results = null;
            status = uint.MaxValue;
            byte* p = (byte*)r->UserData;
            int len = r->UserDataLength;
            int off = 0;
            name = ReadWStr(p, len, ref off);
            if (name == null || off + 16 > len) return false;
            off += 4 + 8;                 // QueryType, QueryOptions
            status = *(uint*)(p + off);
            off += 4;
            results = ReadWStr(p, len, ref off);
            return results != null;
        }

        static string ReadWStr(byte* p, int len, ref int off)
        {
            int start = off;
            while (off + 1 < len)
            {
                if (p[off] == 0 && p[off + 1] == 0)
                {
                    string s = new string((char*)(p + start), 0, (off - start) / 2);
                    off += 2;
                    return s;
                }
                off += 2;
            }
            return null;
        }

        // ---------- TDH (Windows' event schema) helpers ----------

        PROPERTY_DATA_DESCRIPTOR Desc(string prop)
        {
            IntPtr namePtr;
            if (!_propNames.TryGetValue(prop, out namePtr))
            {
                namePtr = Marshal.StringToHGlobalUni(prop);
                _propNames[prop] = namePtr;
            }
            return new PROPERTY_DATA_DESCRIPTOR { PropertyName = (ulong)namePtr.ToInt64(), ArrayIndex = uint.MaxValue, Reserved = 0 };
        }

        int TdhRead(IntPtr ev, string prop, byte[] buf)
        {
            var d = Desc(prop);
            uint size;
            if (Native.TdhGetPropertySize(ev, 0, IntPtr.Zero, 1, ref d, out size) != 0 || size == 0) return -1;
            byte[] target = size <= buf.Length ? buf : new byte[size];
            if (Native.TdhGetProperty(ev, 0, IntPtr.Zero, 1, ref d, size, target) != 0) return -1;
            if (target != buf) Array.Copy(target, buf, Math.Min(buf.Length, target.Length));
            return (int)Math.Min(size, (uint)buf.Length);
        }

        bool TdhU32(IntPtr ev, string prop, out uint value)
        {
            value = 0;
            int n = TdhRead(ev, prop, _tdhBuf);
            if (n < 4) return false;
            value = BitConverter.ToUInt32(_tdhBuf, 0);
            return true;
        }

        string TdhString(IntPtr ev, string prop)
        {
            var d = Desc(prop);
            uint size;
            if (Native.TdhGetPropertySize(ev, 0, IntPtr.Zero, 1, ref d, out size) != 0 || size == 0 || size > 65536) return null;
            var buf = new byte[size];
            if (Native.TdhGetProperty(ev, 0, IntPtr.Zero, 1, ref d, size, buf) != 0) return null;
            string s = Encoding.Unicode.GetString(buf);
            int z = s.IndexOf('\0');
            return z >= 0 ? s.Substring(0, z) : s;
        }

        bool ReadNetViaTdh(IntPtr ev, out int pid, out int size, out NetAddr daddr, out NetAddr saddr, out int dport, out int sport)
        {
            pid = size = dport = sport = 0;
            daddr = saddr = default(NetAddr);
            uint v;
            if (!TdhU32(ev, "PID", out v)) return false;
            pid = (int)v;
            if (!TdhU32(ev, "size", out v)) return false;
            size = (int)v;
            var tmp = new byte[16];
            int n = TdhRead(ev, "daddr", tmp);
            if (n != 4 && n != 16) return false;
            var db = new byte[n]; Array.Copy(tmp, db, n);
            daddr = NetAddr.FromBytes(db);
            n = TdhRead(ev, "saddr", tmp);
            if (n == 4 || n == 16) { var sb = new byte[n]; Array.Copy(tmp, sb, n); saddr = NetAddr.FromBytes(sb); }
            if (TdhRead(ev, "dport", tmp) >= 2) dport = Swap(BitConverter.ToUInt16(tmp, 0));
            if (TdhRead(ev, "sport", tmp) >= 2) sport = Swap(BitConverter.ToUInt16(tmp, 0));
            return true;
        }

        void Stop()
        {
            _running = false;
            if (_props != IntPtr.Zero)
            {
                try { Native.ControlTrace(_session, null, _props, Native.EVENT_TRACE_CONTROL_STOP); } catch { }
            }
            if (_trace != Native.INVALID_PROCESSTRACE_HANDLE)
            {
                try { Native.CloseTrace(_trace); } catch { }
                _trace = Native.INVALID_PROCESSTRACE_HANDLE;
            }
            if (_thread != null) { try { _thread.Join(1500); } catch { } _thread = null; }
            if (_props != IntPtr.Zero) { Marshal.FreeHGlobal(_props); _props = IntPtr.Zero; }
            if (_loggerName != IntPtr.Zero) { Marshal.FreeHGlobal(_loggerName); _loggerName = IntPtr.Zero; }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
