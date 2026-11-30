using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DropScope.Core;

namespace DropScope.Platform
{
    /// <summary>Minimal DNS query over UDP, so DNS server health is measured directly (bypassing the Windows DNS cache).</summary>
    public static class DnsProbe
    {
        private static readonly string[] Names = { "www.google.com", "www.microsoft.com", "www.cloudflare.com", "www.amazon.com" };
        private static int _counter;
        private static readonly Random Rng = new Random();

        public static async Task<float> QueryAsync(IPAddress server, int timeoutMs)
        {
            if (server == null) return float.NaN;
            string name = Names[Interlocked.Increment(ref _counter) % Names.Length];
            ushort id;
            lock (Rng) id = (ushort)Rng.Next(1, 65535);
            var q = BuildQuery(id, name);
            using (var udp = new UdpClient(AddressFamily.InterNetwork))
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    await udp.SendAsync(q, q.Length, new IPEndPoint(server, 53)).ConfigureAwait(false);
                    while (true)
                    {
                        int left = timeoutMs - (int)sw.ElapsedMilliseconds;
                        if (left <= 0) return -1;
                        var recv = udp.ReceiveAsync();
                        var done = await Task.WhenAny(recv, Task.Delay(left)).ConfigureAwait(false);
                        if (done != recv) { ObserveLater(recv); return -1; }
                        var res = recv.Result;
                        var b = res.Buffer;
                        if (b.Length >= 12 && b[0] == (id >> 8) && b[1] == (id & 0xFF) && (b[2] & 0x80) != 0)
                            return (float)sw.Elapsed.TotalMilliseconds;
                    }
                }
                catch { return -1; }
            }
        }

        private static void ObserveLater(Task t) { t.ContinueWith(x => { var _ = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted); }

        private static byte[] BuildQuery(ushort id, string name)
        {
            var b = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in name.Split('.'))
            {
                b.Add((byte)label.Length);
                b.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
            }
            b.Add(0);
            b.AddRange(new byte[] { 0, 1, 0, 1 }); // A, IN
            return b.ToArray();
        }
    }

    /// <summary>Which processes were using CPU at a given moment (sampled over ~1 second).</summary>
    public static class ProcessSampler
    {
        public static ProcSnapshot Capture(string reason, int sampleMs = 1000)
        {
            var snap = new ProcSnapshot { TimeMs = TimeUtil.NowMs(), Reason = reason };
            try
            {
                var a = Times();
                var sw = Stopwatch.StartNew();
                Thread.Sleep(sampleMs);
                var b = Times();
                double elapsed = sw.Elapsed.TotalMilliseconds * Environment.ProcessorCount;
                var list = new List<KeyValuePair<string, float>>();
                foreach (var kv in b)
                {
                    KeyValuePair<string, TimeSpan> prev;
                    if (!a.TryGetValue(kv.Key, out prev)) continue;
                    double pct = (kv.Value.Value - prev.Value).TotalMilliseconds / elapsed * 100.0;
                    if (pct >= 1) list.Add(new KeyValuePair<string, float>(kv.Value.Key, (float)Math.Round(pct, 1)));
                }
                snap.Top = list.GroupBy(x => x.Key).Select(g => new KeyValuePair<string, float>(g.Key, g.Sum(x => x.Value)))
                               .OrderByDescending(x => x.Value).Take(6).ToList();
            }
            catch { }
            return snap;
        }

        private static Dictionary<int, KeyValuePair<string, TimeSpan>> Times()
        {
            var d = new Dictionary<int, KeyValuePair<string, TimeSpan>>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == 0) continue;
                    d[p.Id] = new KeyValuePair<string, TimeSpan>(p.ProcessName, p.TotalProcessorTime);
                }
                catch { }
                finally { p.Dispose(); }
            }
            return d;
        }
    }
}
