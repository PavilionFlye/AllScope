using System;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;

namespace AllScope
{
    internal static class AppPaths
    {
        static bool _checked;
        public static string DataDir
        {
            get
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string d = Path.Combine(root, "AllScope");
                if (!_checked)
                {
                    _checked = true;
                    // Coming from LeakScope 1.x: bring its settings, blocks list and learned baselines along (copied, not moved).
                    string old = Path.Combine(root, "LeakScope");
                    try
                    {
                        if (!Directory.Exists(d) && Directory.Exists(old))
                        {
                            Directory.CreateDirectory(d);
                            foreach (var f in Directory.GetFiles(old))
                                if (!f.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) File.Copy(f, Path.Combine(d, Path.GetFileName(f)), false);
                        }
                    }
                    catch { }
                }
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }
    }

    internal static class Log
    {
        static readonly object Gate = new object();

        public static void Write(string msg)
        {
            try
            {
                lock (Gate)
                {
                    string file = Path.Combine(AppPaths.DataDir, "allscope.log");
                    var fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > 1024 * 1024) fi.Delete();
                    File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }
    }

    internal sealed class Settings
    {
        /// <summary>Puts the saved look (theme, accent, text size, font) into effect. Call before any window is created.</summary>
        public void ApplyAppearance(float dpi)
        {
            BundledFonts.Load();
            // screenshot hooks
            if (Program.Arg("--scene") != null) Scene = Program.Arg("--scene");
            if (Program.Arg("--display-font") != null) DisplayFont = Program.Arg("--display-font");
            if (Program.Arg("--opacity") != null) { int o; if (int.TryParse(Program.Arg("--opacity"), out o)) CardOpacity = o; }
            Theme.Family = string.IsNullOrEmpty(FontFamily) ? "Segoe UI" : FontFamily;
            Theme.DisplayFamily = DisplayFont == "Same as text" ? "" : DisplayFont ?? "";
            Scenes.Current = string.IsNullOrEmpty(Scene) ? "None" : Scene;
            Scenes.Opacity = Math.Max(40, Math.Min(100, CardOpacity));
            Theme.TextScale = Palette.TextScaleOf(TextSize);
            // screenshot hook: render everything N times bigger (crisp marketing shots); never saved
            { float rs; if (Program.Arg("--render-scale") != null && float.TryParse(Program.Arg("--render-scale"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out rs) && rs > 0.5f && rs <= 4) Theme.TextScale *= rs; }
            Theme.BoldText = BoldText;
            Theme.ReducedMotion = ReducedMotion;
            Theme.ApplyPalette(Palette.Find(ThemeName), Accent);
            Categories.Tint(Theme.IsLight);   // keep category colours readable on white
            Theme.Init(dpi);
        }

        /// <summary>Which apps the map and lists show: 0 = games, launchers and anti-cheat; 1 = other software; 2 = everything.</summary>
        public int AppKind;
        /// <summary>0 = running now; 1 = history (apps that have closed); 2 = both.</summary>
        public int AppState;
        /// <summary>Live Network Map list view: sort column and direction.</summary>
        public int LiveSort = 2; public bool LiveSortDesc = true;
        public bool GamesOnly { get { return AppKind == 0; } set { AppKind = value ? 0 : 2; } }
        /// <summary>Keep apps on the map and lists after they close (off: they drop off a minute after closing).</summary>
        public bool KeepClosedApps { get { return AppState != 0; } set { AppState = value ? 2 : 0; } }
        /// <summary>Disk space tab: list things at least this big (MB) and unused for at least this many days.</summary>
        public int DiskMinMB = 1024, DiskDays = 90;
        /// <summary>Disk space tab: the one drive to scan and show ("C:"), or "" for all of them.</summary>
        public string DiskDrive = "";
        /// <summary>Disk Space shows Explore Drive (every folder, the map) instead of the suggestions.</summary>
        public bool DiskExplore;
        /// <summary>What Explore Drive looks through: a drive ("C:") or a folder.</summary>
        public string DiskExploreRoot = "";
        public bool ShowIncoming = true;
        public bool OwnerLookups = true;
        public bool Notify = true;
        public bool CloseToTray = true;
        public bool TrayHintShown;
        /// <summary>First-time setup has been shown (finished or skipped).</summary>
        public bool SetupWizardDone;
        /// <summary>There was no settings file when this was loaded: AllScope's first start on this PC.</summary>
        public bool IsNew;
        /// <summary>Main tab order (tab ids, left to right); null = default.</summary>
        public int[] TabOrder;
        /// <summary>Live Network Map shown as a list instead of the radar.</summary>
        public bool LiveList;
        public bool ActiveOnly;
        /// <summary>Top bar numbers: the user's order and the hidden ones (labels, separated by |).</summary>
        public string HeaderOrder = "", HeaderHidden = "";
        /// <summary>"Active only": how far back counts as active, in seconds.</summary>
        public int ActiveSeconds = 5;
        public bool BasicMode;    // Basic: plain Home, fewer tabs and numbers; Advanced: everything   // map and globe: only servers that moved data in the last few seconds
        // appearance (applied at startup)
        public string ThemeName = "Midnight", Accent = "Theme default", TextSize = "Normal", FontFamily = "Segoe UI";
        /// <summary>Headings and numbers ("" = same as the text font), the background scene, and how solid cards are over it.</summary>
        public string DisplayFont = "", Scene = "None";
        public int CardOpacity = 82;
        public bool BoldText, ReducedMotion;
        /// <summary>Where the window was and whether it was maximized, so a big window stays big.</summary>
        public Rectangle WindowRect;
        public bool WindowMax;
        public readonly HashSet<string> MarkedGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Home tab sections you've switched off (network, connection, memory, blocks, heat, disk, drivers, audio, suggestions, apps).</summary>
        /// <summary>Audio tab (Equalizer APO).</summary>
        public double[] EqBands = new double[10];
        public double[] EqFreqs;   // null = standard bands
        public string EqPreset = "Flat", EqOutDevice, EqInDevice, EqCorrectionName;
        public bool EqOutOn, EqInOn, EqCorrectionOn, TalkbackWarned;
        public double FxClarity, FxBass, FxLoudness, FxWidth, FxBoost;
        /// <summary>0 = loud (no automatic level drop), 1 = balanced, 2 = never distort.</summary>
        public int EqLevelMode;
        public readonly List<string> UserPresets = new List<string>();
        public readonly HashSet<int> MicFilters = new HashSet<int> { 0 };
        public int MicStrength = 1;        // 0 subtle, 1 normal, 2 strong
        public bool UpdateChecks = true;
        public bool RestorePoints = true;
        public readonly List<string> AdapterUndo = new List<string>();   // "adapter|keyword|display|old value" to put back
        public long LastUpdateCheck;
        public string SkipVersion;
        public bool ResumeData = true;    // pick up where it left off after a restart or update
        public string GlobeHome;          // two-letter country the globe starts from (null = Windows region)
        public bool GeoIpOk;              // the user agreed to download DB-IP's country list
        // File watch (removed in 1.10): only kept to undo what it changed, once (see FileWatchCleanup.cs)
        public bool FileWatchOn;
        public string FileWatchPrev;    // Windows' audit setting before File watch changed it (put back when it's turned off)
        public readonly List<string> FileWatchArmed = new List<string>();   // "F|path" / "D|path" we added audit entries to
        public readonly HashSet<string> HomeHidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public string HomeLayout = "";   // where each Home card sits ("id:x,y,w,h;…"), empty = default
        public readonly HashSet<string> Dismissed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>What each hidden suggestion said, so the Blocks &amp; changes tab can list them.</summary>
        public readonly Dictionary<string, string> DismissedTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static string FilePath { get { return Path.Combine(AppPaths.DataDir, "settings.txt"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) { s.IsNew = true; return s; }
                foreach (var raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int eq = raw.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = raw.Substring(0, eq).Trim(), v = raw.Substring(eq + 1).Trim();
                    switch (k)
                    {
                        case "GamesOnly": s.GamesOnly = v == "1"; break;
                        case "KeepClosedApps": s.KeepClosedApps = v == "1"; break;
                        case "AppKind": { int n; if (int.TryParse(v, out n) && n >= 0 && n <= 2) s.AppKind = n; } break;
                        case "LiveSort": { int n; if (int.TryParse(v, out n) && n >= 0 && n <= 5) s.LiveSort = n; } break;
                        case "LiveSortDesc": s.LiveSortDesc = v == "1"; break;
                        case "AppState": { int n; if (int.TryParse(v, out n) && n >= 0 && n <= 2) s.AppState = n; } break;
                        case "DiskDrive": s.DiskDrive = (v ?? "").Trim().ToUpperInvariant(); break;
                        case "DiskExplore": s.DiskExplore = v == "1"; break;
                        case "DiskExploreRoot": s.DiskExploreRoot = (v ?? "").Trim(); break;
                        case "DiskMinMB": { int n; if (int.TryParse(v, out n) && n > 0) s.DiskMinMB = n; } break;
                        case "DiskDays": { int n; if (int.TryParse(v, out n) && n >= 0) s.DiskDays = n; } break;
                        case "ShowIncoming": s.ShowIncoming = v == "1"; break;
                        case "OwnerLookups": s.OwnerLookups = v == "1"; break;
                        case "Notify": s.Notify = v == "1"; break;
                        case "CloseToTray": s.CloseToTray = v == "1"; break;
                        case "TrayHintShown": s.TrayHintShown = v == "1"; break;
                        case "SetupWizardDone": s.SetupWizardDone = v == "1"; break;
                        case "TabOrder":
                            try { s.TabOrder = v.Split(',').Select(x => int.Parse(x.Trim())).ToArray(); } catch { s.TabOrder = null; }
                            break;
                        case "LiveList": s.LiveList = v == "1"; break;
                        case "ActiveOnly": s.ActiveOnly = v == "1"; break;
                        case "HeaderOrder": s.HeaderOrder = v ?? ""; break;
                        case "HeaderHidden": s.HeaderHidden = v ?? ""; break;
                        case "ActiveSeconds": { int n; if (int.TryParse(v, out n) && n >= 1 && n <= 3600) s.ActiveSeconds = n; } break;
                        case "BasicMode": s.BasicMode = v == "1"; break;
                        case "Theme": if (v.Length > 0) s.ThemeName = v; break;
                        case "Accent": if (v.Length > 0) s.Accent = v; break;
                        case "TextSize": if (v.Length > 0) s.TextSize = v; break;
                        case "Font": if (v.Length > 0) s.FontFamily = v; break;
                        case "DisplayFont": s.DisplayFont = v; break;
                        case "Scene": s.Scene = v.Length > 0 ? v : "None"; break;
                        case "CardOpacity": { int o; if (int.TryParse(v, out o)) s.CardOpacity = o; } break;
                        case "BoldText": s.BoldText = v == "1"; break;
                        case "ReducedMotion": s.ReducedMotion = v == "1"; break;
                        case "Window":
                            try { var p = v.Split(',').Select(x => int.Parse(x.Trim())).ToArray(); if (p.Length == 4 && p[2] > 200 && p[3] > 150) s.WindowRect = new Rectangle(p[0], p[1], p[2], p[3]); } catch { }
                            break;
                        case "WindowMax": s.WindowMax = v == "1"; break;
                        case "MarkedGame": if (v.Length > 0) s.MarkedGames.Add(v); break;
                        case "HomeHidden": if (v.Length > 0) s.HomeHidden.Add(v); break;
                        case "HomeLayout": s.HomeLayout = v; break;
                        case "FileWatchOn": s.FileWatchOn = v == "1"; break;
                        case "UpdateChecks": s.UpdateChecks = v != "0"; break;
                        case "RestorePoints": s.RestorePoints = v != "0"; break;
                        case "AdapterUndo": if (v.Length > 0) s.AdapterUndo.Add(v); break;
                        case "LastUpdateCheck": long.TryParse(v, out s.LastUpdateCheck); break;
                        case "SkipVersion": s.SkipVersion = v.Length > 0 ? v : null; break;
                        case "GlobeHome": s.GlobeHome = v.Length == 2 ? v.ToUpperInvariant() : null; break;
                        case "GeoIpOk": s.GeoIpOk = v == "1"; break;
                        case "ResumeData": s.ResumeData = v != "0"; break;
                        case "FileWatchPrev": s.FileWatchPrev = v.Length > 0 ? v : null; break;
                        case "FileWatchArmed": if (v.Length > 2) s.FileWatchArmed.Add(v); break;
                        case "EqFreqs":
                            {
                                var p = v.Split(';'); var d = new double[10]; bool ok = p.Length == 10;
                                for (int i = 0; i < 10 && ok; i++) ok = double.TryParse(p[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d[i]);
                                if (ok) s.EqFreqs = d;
                            }
                            break;
                        case "EqBands":
                            { var p = v.Split(';'); for (int i = 0; i < Math.Min(10, p.Length); i++) { double d; if (double.TryParse(p[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) s.EqBands[i] = Math.Max(-12, Math.Min(12, d)); } }
                            break;
                        case "EqPreset": s.EqPreset = v; break;
                        case "EqOutDevice": s.EqOutDevice = v; break;
                        case "EqInDevice": s.EqInDevice = v; break;
                        case "EqCorrectionName": s.EqCorrectionName = v; break;
                        case "EqOutOn": s.EqOutOn = v == "1"; break;
                        case "EqInOn": s.EqInOn = v == "1"; break;
                        case "EqCorrectionOn": s.EqCorrectionOn = v == "1"; break;
                        case "TalkbackWarned": s.TalkbackWarned = v == "1"; break;
                        case "EqLevelMode": { int n; if (int.TryParse(v, out n) && n >= 0 && n <= 2) s.EqLevelMode = n; } break;
                        case "Fx":
                            {
                                var p = v.Split(';'); var d = new double[5];
                                for (int i = 0; i < Math.Min(5, p.Length); i++) double.TryParse(p[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d[i]);
                                s.FxClarity = d[0]; s.FxBass = d[1]; s.FxLoudness = d[2]; s.FxWidth = d[3]; s.FxBoost = d[4];
                            }
                            break;
                        case "UserPreset": if (v.Length > 0) s.UserPresets.Add(v); break;
                        case "MicStrength": int.TryParse(v, out s.MicStrength); break;
                        case "MicFilters":
                            s.MicFilters.Clear();
                            foreach (var x in v.Split(',')) { int n; if (int.TryParse(x, out n)) s.MicFilters.Add(n); }
                            break;
                        case "Dismissed": if (v.Length > 0) s.Dismissed.Add(v); break;
                        case "DismissedTitle":
                            { int tab = v.IndexOf('\t'); if (tab > 0) s.DismissedTitles[v.Substring(0, tab)] = v.Substring(tab + 1); }
                            break;
                    }
                }
            }
            catch (Exception ex) { Log.Write("Settings load: " + ex.Message); }
            return s;
        }

        public void Save()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("AppKind=" + AppKind);
                sb.AppendLine("AppState=" + AppState);
                sb.AppendLine("LiveSort=" + LiveSort);
                sb.AppendLine("LiveSortDesc=" + (LiveSortDesc ? "1" : "0"));
                sb.AppendLine("DiskMinMB=" + DiskMinMB);
                sb.AppendLine("DiskDrive=" + DiskDrive);
                sb.AppendLine("DiskExplore=" + (DiskExplore ? "1" : "0"));
                sb.AppendLine("DiskExploreRoot=" + DiskExploreRoot);
                sb.AppendLine("DiskDays=" + DiskDays);
                sb.AppendLine("ShowIncoming=" + (ShowIncoming ? "1" : "0"));
                sb.AppendLine("OwnerLookups=" + (OwnerLookups ? "1" : "0"));
                sb.AppendLine("Notify=" + (Notify ? "1" : "0"));
                sb.AppendLine("CloseToTray=" + (CloseToTray ? "1" : "0"));
                sb.AppendLine("TrayHintShown=" + (TrayHintShown ? "1" : "0"));
                sb.AppendLine("SetupWizardDone=" + (SetupWizardDone ? "1" : "0"));
                if (TabOrder != null) sb.AppendLine("TabOrder=" + string.Join(",", TabOrder));
                sb.AppendLine("LiveList=" + (LiveList ? "1" : "0"));
                sb.AppendLine("ActiveOnly=" + (ActiveOnly ? "1" : "0"));
                sb.AppendLine("HeaderOrder=" + HeaderOrder);
                sb.AppendLine("HeaderHidden=" + HeaderHidden);
                sb.AppendLine("ActiveSeconds=" + ActiveSeconds);
                sb.AppendLine("BasicMode=" + (BasicMode ? "1" : "0"));
                sb.AppendLine("Theme=" + ThemeName);
                sb.AppendLine("Accent=" + Accent);
                sb.AppendLine("TextSize=" + TextSize);
                sb.AppendLine("Font=" + FontFamily);
                sb.AppendLine("DisplayFont=" + DisplayFont);
                sb.AppendLine("Scene=" + Scene);
                sb.AppendLine("CardOpacity=" + CardOpacity);
                sb.AppendLine("BoldText=" + (BoldText ? "1" : "0"));
                sb.AppendLine("ReducedMotion=" + (ReducedMotion ? "1" : "0"));
                if (!WindowRect.IsEmpty) sb.AppendLine("Window=" + WindowRect.X + "," + WindowRect.Y + "," + WindowRect.Width + "," + WindowRect.Height);
                sb.AppendLine("WindowMax=" + (WindowMax ? "1" : "0"));
                foreach (var g in MarkedGames) sb.AppendLine("MarkedGame=" + g);
                foreach (var g in HomeHidden) sb.AppendLine("HomeHidden=" + g);
                if (!string.IsNullOrEmpty(HomeLayout)) sb.AppendLine("HomeLayout=" + HomeLayout);
                if (FileWatchOn) sb.AppendLine("FileWatchOn=1");
                sb.AppendLine("UpdateChecks=" + (UpdateChecks ? "1" : "0"));
                sb.AppendLine("RestorePoints=" + (RestorePoints ? "1" : "0"));
                foreach (var a in AdapterUndo) sb.AppendLine("AdapterUndo=" + a);
                sb.AppendLine("LastUpdateCheck=" + LastUpdateCheck);
                if (SkipVersion != null) sb.AppendLine("SkipVersion=" + SkipVersion);
                if (GlobeHome != null) sb.AppendLine("GlobeHome=" + GlobeHome);
                sb.AppendLine("GeoIpOk=" + (GeoIpOk ? "1" : "0"));
                sb.AppendLine("ResumeData=" + (ResumeData ? "1" : "0"));
                if (FileWatchPrev != null) sb.AppendLine("FileWatchPrev=" + FileWatchPrev);
                foreach (var a in FileWatchArmed) sb.AppendLine("FileWatchArmed=" + a);
                if (EqFreqs != null) sb.AppendLine("EqFreqs=" + string.Join(";", EqFreqs.Select(b => b.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture))));
                sb.AppendLine("EqBands=" + string.Join(";", EqBands.Select(b => b.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))));
                sb.AppendLine("EqPreset=" + (EqPreset ?? ""));
                if (!string.IsNullOrEmpty(EqOutDevice)) sb.AppendLine("EqOutDevice=" + EqOutDevice);
                if (!string.IsNullOrEmpty(EqInDevice)) sb.AppendLine("EqInDevice=" + EqInDevice);
                if (!string.IsNullOrEmpty(EqCorrectionName)) sb.AppendLine("EqCorrectionName=" + EqCorrectionName);
                sb.AppendLine("EqOutOn=" + (EqOutOn ? "1" : "0"));
                sb.AppendLine("EqInOn=" + (EqInOn ? "1" : "0"));
                sb.AppendLine("EqCorrectionOn=" + (EqCorrectionOn ? "1" : "0"));
                sb.AppendLine("TalkbackWarned=" + (TalkbackWarned ? "1" : "0"));
                sb.AppendLine("EqLevelMode=" + EqLevelMode);
                sb.AppendLine("Fx=" + string.Join(";", new[] { FxClarity, FxBass, FxLoudness, FxWidth, FxBoost }.Select(x => x.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture))));
                foreach (var up in UserPresets) sb.AppendLine("UserPreset=" + up);
                sb.AppendLine("MicFilters=" + string.Join(",", MicFilters));
                sb.AppendLine("MicStrength=" + MicStrength);
                foreach (var d in Dismissed) sb.AppendLine("Dismissed=" + d);
                foreach (var kv in DismissedTitles) if (Dismissed.Contains(kv.Key)) sb.AppendLine("DismissedTitle=" + kv.Key + "\t" + (kv.Value ?? "").Replace("\r", " ").Replace("\n", " "));
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception ex) { Log.Write("Settings save: " + ex.Message); }
        }
    }
}
