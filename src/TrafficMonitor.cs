using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Threading;

namespace AllScope
{
    /// <summary>Aggregates raw network events into per-app, per-server byte counts. Called from the ETW thread.</summary>
    internal sealed class TrafficMonitor : IDisposable
    {
        public readonly ProcessCatalog Processes = new ProcessCatalog();
        public readonly NameResolver Names = new NameResolver();
        readonly ConcurrentQueue<Endpoint> _dirty = new ConcurrentQueue<Endpoint>();
        readonly int _selfPid;
        volatile HashSet<NetAddr> _own;

        public volatile bool Paused;
        public long Events;
        public long LastEventTicks;

        public TrafficMonitor()
        {
            using (var p = Process.GetCurrentProcess()) _selfPid = p.Id;
            _own = NetAddr.LocalMachineAddresses();
            try { NetworkChange.NetworkAddressChanged += (s, e) => _own = NetAddr.LocalMachineAddresses(); } catch { }
            Names.HostLearned = OnHostLearned;
        }

        public void OnTraffic(int pid, NetAddr daddr, int dport, NetAddr saddr, int sport, bool udp, bool send, int size)
        {
            Events++;
            LastEventTicks = DateTime.UtcNow.Ticks;
            // AllScope's own traffic is shown too (the IEEE maker list, the download speed test and anything else it
            // fetches): it can't be blocked or ended from here, and it's never "suggested".
            if (Paused || size <= 0) return;

            // Normally daddr is the remote end; flip it if Windows reported it the other way round.
            NetAddr remote = daddr;
            int rport = dport;
            var own = _own;
            if (own.Contains(daddr) && !own.Contains(saddr)) { remote = saddr; rport = sport; }

            var app = Processes.GetApp(pid);
            if (app == null) return;
            var ep = app.GetOrAdd(remote, Names, pid);
            long now = DateTime.UtcNow.Ticks;
            if (send)
            {
                Interlocked.Add(ref ep.Sent, size);
                Interlocked.Add(ref ep.PendingSent, size);
                Interlocked.Add(ref app.Sent, size);
            }
            else
            {
                Interlocked.Add(ref ep.Recv, size);
                Interlocked.Add(ref ep.PendingRecv, size);
                Interlocked.Add(ref app.Recv, size);
            }
            ep.LastSeen = now;
            app.LastSeen = now;
            ep.NotePort(udp, rport);
            if (Interlocked.CompareExchange(ref ep.Queued, 1, 0) == 0) _dirty.Enqueue(ep);
        }

        /// <summary>A DNS lookup answered with 0.0.0.0 / :: - i.e. stopped by a hosts-file block.</summary>
        public readonly ConcurrentQueue<KeyValuePair<int, string>> Sinkholed = new ConcurrentQueue<KeyValuePair<int, string>>();

        public void OnSinkholed(int pid, string name)
        {
            if (string.IsNullOrEmpty(name) || Sinkholed.Count > 5000) return;
            Sinkholed.Enqueue(new KeyValuePair<int, string>(pid, name.Trim().TrimEnd('.').ToLowerInvariant()));
        }

        void OnHostLearned(int pid, NetAddr a, HostInfo hi)
        {
            var app = Processes.TryGetApp(pid);
            if (app == null) return;
            var ep = app.TryGet(a);
            if (ep != null && ep.PidHost == null) ep.PidHost = hi;
        }

        /// <summary>UI thread: collects the bytes moved since the last call.</summary>
        public void Drain(List<Delta> into)
        {
            Endpoint ep;
            int guard = 0;
            while (guard++ < 20000 && _dirty.TryDequeue(out ep))
            {
                Volatile.Write(ref ep.Queued, 0);
                long s = Interlocked.Exchange(ref ep.PendingSent, 0);
                long r = Interlocked.Exchange(ref ep.PendingRecv, 0);
                if (s != 0 || r != 0) into.Add(new Delta { Ep = ep, Sent = s, Recv = r });
            }
        }

        public void Reset()
        {
            Endpoint ep;
            while (_dirty.TryDequeue(out ep)) Volatile.Write(ref ep.Queued, 0);
            Processes.ResetAll();
        }

        public void Dispose()
        {
            Processes.Dispose();
            Names.Dispose();
        }
    }

    internal struct Delta
    {
        public Endpoint Ep;
        public long Sent, Recv;
    }
}
