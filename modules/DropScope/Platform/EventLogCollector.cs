using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Text;
using DropScope.Core;

namespace DropScope.Platform
{
    /// <summary>Reads network-relevant entries from the Windows event logs (no admin rights needed for these logs).</summary>
    public static class EventLogCollector
    {
        private static readonly string[] Logs =
        {
            "System",
            "Microsoft-Windows-NetworkProfile/Operational",
            "Microsoft-Windows-WLAN-AutoConfig/Operational"
        };

        public static List<EventEntry> Read(DateTime fromUtc, DateTime toUtc, string nicService, bool historical, Func<bool> cancelled = null)
        {
            var result = new List<EventEntry>();
            string from = fromUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            string to = toUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            string time = "TimeCreated[@SystemTime>='" + from + "' and @SystemTime<='" + to + "']";
            foreach (var log in Logs)
            {
                string xpath;
                if (log == "System")
                {
                    // Provider filter keeps the 30-day scan fast. If the NIC's driver service is unknown, read everything and filter in code.
                    if (!string.IsNullOrEmpty(nicService))
                    {
                        var names = EventClassifier.InterestingProviders.Concat(new[] { nicService }).Distinct(StringComparer.OrdinalIgnoreCase)
                            .Select(n => "@Name='" + n.Replace("'", "") + "'");
                        xpath = "*[System[Provider[" + string.Join(" or ", names) + "] and " + time + "]]";
                    }
                    else xpath = "*[System[" + time + "]]";
                }
                else xpath = "*[System[" + time + "]]";
                try
                {
                    var q = new EventLogQuery(log, PathType.LogName, xpath);
                    using (var reader = new EventLogReader(q))
                    {
                        EventRecord rec;
                        int n = 0;
                        while ((rec = reader.ReadEvent()) != null)
                        {
                            using (rec)
                            {
                                if ((++n & 255) == 0 && cancelled != null && cancelled()) return result;
                                string prov = rec.ProviderName ?? "";
                                if (!EventClassifier.IsInteresting(prov, nicService)) continue;
                                string msg = null;
                                try { msg = rec.FormatDescription(); } catch { }
                                if (string.IsNullOrEmpty(msg))
                                {
                                    try { msg = string.Join(" | ", rec.Properties.Select(p => Convert.ToString(p.Value, CultureInfo.InvariantCulture))); } catch { msg = ""; }
                                }
                                double sp;
                                var kind = EventClassifier.Classify(prov, rec.Id, msg, nicService, out sp);
                                bool nic = EventClassifier.IsNicProvider(prov, nicService);
                                int level = rec.Level.HasValue ? rec.Level.Value : 4;
                                if (kind == EventKind.Unknown && !(nic && level <= 3)) continue; // keep unknown NIC warnings/errors for the log view
                                var tc = rec.TimeCreated;
                                if (!tc.HasValue) continue;
                                result.Add(new EventEntry
                                {
                                    TimeMs = TimeUtil.ToMs(tc.Value.ToUniversalTime()),
                                    Historical = historical,
                                    Log = log,
                                    Provider = prov,
                                    Id = rec.Id,
                                    Level = level == 0 ? 4 : level,
                                    Kind = kind,
                                    SpeedMbps = sp,
                                    Message = Trim(msg)
                                });
                            }
                        }
                    }
                }
                catch (EventLogNotFoundException) { }
                catch (UnauthorizedAccessException) { }
                catch (EventLogException) { }
            }
            result.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
            return result;
        }

        private static string Trim(string s)
        {
            if (s == null) return "";
            s = s.Replace("‎", "").Replace("‏", "").Trim();
            return s.Length > 600 ? s.Substring(0, 600) + "..." : s;
        }
    }
}
