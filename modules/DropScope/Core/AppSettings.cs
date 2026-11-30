using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DropScope.Core
{
    public sealed class AppSettings
    {
        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        public Topology Topology = new Topology();
        public List<TargetInfo> Targets = new List<TargetInfo>();
        public int IntervalMs = 1000;
        public int TimeoutMs = 2000;
        public double Sensitivity = 1.0;
        public string AdapterId = "";
        public string DataFolder = "";
        public bool SetupDone;
        public bool MinimizeToTray = true;
        public bool ResumeMonitoringOnLaunch;
        public string LastSessionFolder = "";

        public static string DefaultPath()
        {
            string app = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(app)) app = Path.GetTempPath();
            return Path.Combine(app, "DropScope", "settings.ini");
        }

        public string EffectiveDataFolder { get { return string.IsNullOrWhiteSpace(DataFolder) ? SessionIO.DefaultRoot() : DataFolder; } }

        public static AppSettings Load(string path)
        {
            var a = new AppSettings();
            if (!File.Exists(path)) return a;
            var targets = new SortedDictionary<int, TargetInfo>();
            foreach (var raw in File.ReadAllLines(path))
            {
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string k = raw.Substring(0, eq).Trim(), v = raw.Substring(eq + 1);
                int i; double d;
                switch (k)
                {
                    case "connection": ConnectionType ct; if (Enum.TryParse(v, out ct)) a.Topology.Connection = ct; break;
                    case "backhaul": BackhaulType bt; if (Enum.TryParse(v, out bt)) a.Topology.Backhaul = bt; break;
                    case "isp": IspType it; if (Enum.TryParse(v, out it)) a.Topology.Isp = it; break;
                    case "interval_ms": if (int.TryParse(v, NumberStyles.Integer, IC, out i)) a.IntervalMs = Math.Max(250, Math.Min(10000, i)); break;
                    case "timeout_ms": if (int.TryParse(v, NumberStyles.Integer, IC, out i)) a.TimeoutMs = Math.Max(250, Math.Min(5000, i)); break;
                    case "sensitivity": if (double.TryParse(v, NumberStyles.Float, IC, out d)) a.Sensitivity = Math.Max(0.25, Math.Min(4, d)); break;
                    case "adapter_id": a.AdapterId = v; break;
                    case "data_folder": a.DataFolder = v; break;
                    case "setup_done": a.SetupDone = v == "1"; break;
                    case "minimize_to_tray": a.MinimizeToTray = v != "0"; break;
                    case "resume_monitoring": a.ResumeMonitoringOnLaunch = v == "1"; break;
                    case "last_session": a.LastSessionFolder = v; break;
                    default:
                        if (k.StartsWith("target.", StringComparison.Ordinal) && int.TryParse(k.Substring(7), NumberStyles.Integer, IC, out i))
                        {
                            var p = v.Split('|');
                            if (p.Length >= 4)
                            {
                                TargetRole role; Enum.TryParse(p[1], out role);
                                targets[i] = new TargetInfo(p[0], role, p[2], p[3]) { Enabled = p.Length < 5 || p[4] != "0", Mac = p.Length > 5 ? p[5] : "" };
                            }
                        }
                        break;
                }
            }
            a.Targets = targets.Values.ToList();
            return a;
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var sb = new StringBuilder();
            Action<string, string> kv = (k, v) => sb.Append(k).Append('=').Append((v ?? "").Replace("\r", " ").Replace("\n", " ")).Append("\r\n");
            kv("connection", Topology.Connection.ToString());
            kv("backhaul", Topology.Backhaul.ToString());
            kv("isp", Topology.Isp.ToString());
            kv("interval_ms", IntervalMs.ToString(IC));
            kv("timeout_ms", TimeoutMs.ToString(IC));
            kv("sensitivity", Sensitivity.ToString("0.##", IC));
            kv("adapter_id", AdapterId);
            kv("data_folder", DataFolder);
            kv("setup_done", SetupDone ? "1" : "0");
            kv("minimize_to_tray", MinimizeToTray ? "1" : "0");
            kv("resume_monitoring", ResumeMonitoringOnLaunch ? "1" : "0");
            kv("last_session", LastSessionFolder);
            for (int i = 0; i < Targets.Count; i++)
            {
                var t = Targets[i];
                kv("target." + i, string.Join("|", t.Id, t.Role.ToString(), t.Label.Replace("|", "/"), t.Address, t.Enabled ? "1" : "0", t.Mac ?? ""));
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
    }
}
