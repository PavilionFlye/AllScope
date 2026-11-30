using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace AllScope
{
    /// <summary>Shareable summaries: plain text for Discord/chat, and a self-contained HTML report.</summary>
    internal static class Report
    {
        const string Caveat = "AllScope shows who a game talks to and how much it sends. The contents are encrypted, so it can't show exactly what's inside.";

        static string Names(IEnumerable<KeyValuePair<string, Category>> items, bool withCategory)
        {
            return string.Join(", ", items.Select(i => withCategory ? i.Key + " [" + Categories.Get(i.Value).Label + "]" : i.Key));
        }

        public static string TextSummary(AppView av, TimeSpan watched)
        {
            var sb = new StringBuilder();
            sb.AppendLine("AllScope report: " + av.App.Name + "  (" + DateTime.Now.ToString("yyyy-MM-dd") + ", watched " + Duration(watched) + ")");
            sb.AppendLine("Privacy grade: " + av.Grade + "   |   sent " + Theme.Bytes(av.Sent) + "   |   received " + Theme.Bytes(av.Recv) + "   |   " + av.Dests.Count + " destinations");
            var trackers = av.Collectors.Where(c => Categories.Get(c.Value).IsTracker).ToList();
            var collect = av.Collectors.Where(c => !Categories.Get(c.Value).IsTracker).ToList();
            if (trackers.Count > 0) sb.AppendLine("Ad / marketing / analytics companies (" + trackers.Count + "): " + Names(trackers, true));
            else sb.AppendLine("No ad, marketing or analytics companies seen.");
            if (collect.Count > 0) sb.AppendLine("Telemetry & crash reporting: " + Names(collect, false));
            var ac = av.Dests.Values.Where(d => d.Class.Cat == Category.AntiCheat).Select(d => d.Class.Company).Distinct().ToList();
            if (ac.Count > 0) sb.AppendLine("Anti-cheat: " + string.Join(", ", ac));
            var other = av.Dests.Values.Where(d => d.Class.Cat == Category.Services || d.Class.Cat == Category.Cloud || d.Class.Cat == Category.Gameplay)
                .GroupBy(d => d.Class.Company).OrderByDescending(gr => gr.Sum(d => d.Sent + d.Recv)).Select(gr => gr.Key).ToList();
            if (other.Count > 0) sb.AppendLine("Also talks to: " + string.Join(", ", other.Take(6)) + (other.Count > 6 ? " (+" + (other.Count - 6) + " more)" : ""));
            sb.AppendLine("(" + Caveat + ")");
            return sb.ToString();
        }

        public static string TextSummaryAll(Snapshot snap, TimeSpan watched)
        {
            var sb = new StringBuilder();
            sb.AppendLine("AllScope report  (" + DateTime.Now.ToString("yyyy-MM-dd") + ", watched " + Duration(watched) + ")");
            foreach (var av in snap.Apps)
            {
                var trackers = av.Collectors.Where(c => Categories.Get(c.Value).IsTracker).Select(c => c.Key).ToList();
                sb.AppendLine("- " + av.App.Name + ": grade " + av.Grade + ", sent " + Theme.Bytes(av.Sent) +
                              (trackers.Count > 0 ? ", trackers: " + string.Join(", ", trackers) : ", no trackers seen"));
            }
            if (snap.Apps.Count == 0) sb.AppendLine("No traffic recorded yet.");
            sb.AppendLine("(" + Caveat + ")");
            return sb.ToString();
        }

        static string Duration(TimeSpan t)
        {
            if (t.TotalMinutes < 1) return (int)t.TotalSeconds + "s";
            if (t.TotalHours < 1) return (int)t.TotalMinutes + " min";
            return (int)t.TotalHours + "h " + t.Minutes + "m";
        }

        static string H(string s) { return WebUtility.HtmlEncode(s ?? ""); }
        static string Css(System.Drawing.Color c) { return "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2"); }

        public static string Html(Snapshot snap, TimeSpan watched, bool gamesOnly)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
            sb.Append("<title>AllScope report " + DateTime.Now.ToString("yyyy-MM-dd") + "</title><style>");
            sb.Append("body{margin:0;background:#080b11;color:#e5ecf4;font:14px/1.45 'Segoe UI',system-ui,sans-serif}main{max-width:1100px;margin:0 auto;padding:32px 24px 60px}");
            sb.Append("h1{font-size:26px;margin:0 0 4px}h1 span{color:#22d3ee}.sub{color:#8c99ac;margin:0 0 28px}");
            sb.Append(".app{background:#0d121b;border:1px solid #1f2939;border-radius:12px;padding:18px 20px;margin:0 0 18px}");
            sb.Append(".head{display:flex;align-items:center;gap:14px;margin-bottom:8px}.grade{width:40px;height:40px;border-radius:50%;display:flex;align-items:center;justify-content:center;font-weight:700;font-size:20px;border:2px solid}");
            sb.Append(".name{font-size:18px;font-weight:600}.meta{color:#8c99ac;font-size:13px}.trk{color:#ff3b5c;font-weight:600}");
            sb.Append("table{width:100%;border-collapse:collapse;margin-top:10px;font-size:13px}th{text-align:left;color:#56627a;font-size:11px;letter-spacing:.05em;padding:6px 8px;border-bottom:1px solid #1f2939}");
            sb.Append("td{padding:6px 8px;border-bottom:1px solid #141b27}td.n{text-align:right;font-family:Consolas,monospace}td.h{font-family:Consolas,monospace}");
            sb.Append(".dot{display:inline-block;width:8px;height:8px;border-radius:50%;margin-right:6px}.legend{margin-top:30px;color:#8c99ac;font-size:13px}.legend b{color:#e5ecf4}");
            sb.Append(".note{margin-top:24px;padding:14px 16px;border:1px solid #1f2939;border-radius:10px;color:#8c99ac;font-size:13px}</style></head><body><main>");
            sb.Append("<h1>Leak<span>Scope</span> report</h1>");
            sb.Append("<p class=\"sub\">" + H(DateTime.Now.ToString("dddd d MMMM yyyy, HH:mm")) + " &middot; watched for " + H(Duration(watched)) + " &middot; " + (gamesOnly ? "games, launchers and anti-cheat" : "all apps") + " &middot; " + snap.Apps.Count + " apps &middot; sent " + H(Theme.Bytes(snap.Sent)) + "</p>");
            if (snap.Apps.Count == 0) sb.Append("<p>No traffic was recorded.</p>");
            foreach (var av in snap.Apps)
            {
                var gc = Css(Theme.GradeColor(av.Grade));
                sb.Append("<section class=\"app\"><div class=\"head\"><div class=\"grade\" style=\"color:" + gc + ";border-color:" + gc + "\">" + H(av.Grade) + "</div><div><div class=\"name\">" + H(av.App.Name) + "</div>");
                sb.Append("<div class=\"meta\">sent " + H(Theme.Bytes(av.Sent)) + " &middot; received " + H(Theme.Bytes(av.Recv)) + " &middot; " + av.Dests.Count + " destinations");
                if (av.TrackerCount > 0) sb.Append(" &middot; <span class=\"trk\">" + av.TrackerCount + (av.TrackerCount == 1 ? " tracker" : " trackers") + "</span>");
                sb.Append("</div></div></div>");
                if (av.Collectors.Count > 0)
                {
                    sb.Append("<div class=\"meta\">Collects data: ");
                    sb.Append(string.Join(", ", av.Collectors.Select(c => "<span style=\"color:" + Css(Categories.Get(c.Value).Color) + "\">" + H(c.Key) + "</span>")));
                    sb.Append("</div>");
                }
                sb.Append("<table><tr><th>SERVER</th><th>WHO RUNS IT</th><th>WHAT IT IS</th><th style=\"text-align:right\">SENT</th><th style=\"text-align:right\">RECEIVED</th></tr>");
                foreach (var d in av.Dests.Values.OrderByDescending(x => x.Sent).ThenByDescending(x => x.Recv))
                {
                    var info = d.Class.Info;
                    sb.Append("<tr><td class=\"h\">" + H(d.Display) + "</td><td>" + H(d.Class.Company) + "</td><td><span class=\"dot\" style=\"background:" + Css(info.Color) + "\"></span>" + H(d.Class.Self ? "AllScope's own connection: " + d.Class.Note : info.Label + (d.Class.IsGuess ? " (guess)" : "")) + "</td>");
                    sb.Append("<td class=\"n\">" + H(Theme.Bytes(d.Sent)) + "</td><td class=\"n\">" + H(Theme.Bytes(d.Recv)) + "</td></tr>");
                }
                sb.Append("</table></section>");
            }
            sb.Append("<div class=\"legend\">");
            foreach (var info in Categories.All)
            {
                if (info.Id == Category.Local) continue;
                sb.Append("<p><span class=\"dot\" style=\"background:" + Css(info.Color) + "\"></span><b>" + H(info.Label) + ":</b> " + H(info.Description) + "</p>");
            }
            sb.Append("</div><div class=\"note\"><b>Privacy grade</b> is based on how many advertising, marketing, analytics, telemetry and crash-reporting companies an app sent data to (A = none, F = lots). ");
            sb.Append(H(Caveat) + " It also can't see what a company does with data after it arrives; the categories describe what kind of business each company is in.</div>");
            sb.Append("</main></body></html>");
            return sb.ToString();
        }
    }
}
