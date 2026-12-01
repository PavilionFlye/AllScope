using System;
using System.Collections.Generic;
using System.Linq;
using DS = DropScope.Core;
using MSC = MemScope.Core;

namespace AllScope
{
    // Basic and Advanced. Advanced is the whole app. Basic keeps what most people want to know (is my internet OK, who's
    // tracking me, is the PC healthy) in plain words, and leaves the technical tabs and numbers out.
    internal sealed partial class MainForm
    {
        /// <summary>Tabs Basic mode leaves out (they're one click away by switching to Advanced).</summary>
        static readonly int[] BasicHiddenTabs = { TabStrip.Drivers, TabStrip.Audio };
        /// <summary>Header numbers Basic mode leaves out.</summary>
        static readonly string[] BasicHiddenStats = { "RECEIVED ↓", "SENT ↑", "ATTEMPTS", "INCIDENTS", "LEAKS", "FANS", "DRIVERS" };

        void SetBasicMode(bool basic)
        {
            if (_settings.BasicMode == basic) return;
            _settings.BasicMode = basic;
            _settings.Save();
            ApplyMode();
            Log.Write("Switched to " + (basic ? "Basic" : "Advanced") + " mode");
        }

        void ApplyMode()
        {
            bool basic = _settings.BasicMode;
            _tabs.SetHidden(basic ? BasicHiddenTabs : new int[0]);
            if (_tabs.Hidden.Contains(_tabs.Selected)) _tabs.Selected = TabStrip.Home;
            _homeView.BasicMode = basic;
            _header.BasicMode = basic;
            _header.ResetWidths();
            _detailTabs.Clear();
            SwitchTab();
            RefreshHome();
            RefreshViews();
            _homeView.Invalidate();
        }

        /// <summary>The plain status cards Basic mode's Home shows.</summary>
        void BuildBasicCards(HomeData d)
        {
            var list = d.Basic;
            var snap = _fullSnap;

            // internet
            var net = new HomeData.Status { Id = "internet", Title = "Internet", Tab = TabStrip.Connection };
            var r = _connView.Result;
            bool example = _connView.Session != null && _connView.Session.IsExample;
            bool lost;
            float ms = _connView.LatestInternetMs(out lost);
            if (!_connView.Monitoring && !(example && _demo))
            {
                net.Level = -1; net.Headline = "Not being checked";
                net.Detail = "Turn on connection checking and AllScope will catch drops and lag spikes, and work out what causes them.";
                net.Action = _connView.SetupDone ? "Start checking" : "Set it up";
            }
            else if (lost) { net.Level = 2; net.Headline = "Connection lost"; net.Detail = "Your internet isn't answering right now."; net.Action = "See where it stops"; }
            else if (r != null && !r.Healthy && r.Top != null)
            {
                net.Level = 1;
                net.Headline = "Drops out now and then";
                net.Detail = DS.Texts.Count(r.Incidents.Count, "short problem", "short problems") + " in " + DS.TimeUtil.Duration(r.MonitoredSeconds) + ". Most likely cause: " + DS.Texts.ShortCulpritName(r.Top.Culprit, r.Session.Topology).ToLowerInvariant() + ".";
                net.Action = "What to do about it";
            }
            else
            {
                net.Level = 0; net.Headline = "Working well";
                net.Detail = (float.IsNaN(ms) ? "" : "Responding in " + Math.Round(ms) + " ms. ") + (r != null ? "No real problems in the last " + DS.TimeUtil.Duration(r.MonitoredSeconds) + "." : "Still taking its first look.");
                net.Action = "Details";
            }
            list.Add(net);

            // privacy
            var pv = new HomeData.Status { Id = "privacy", Title = "Privacy", Tab = TabStrip.LiveMap };
            var tracked = snap.Apps.Where(a => a.TrackerCount > 0).OrderByDescending(a => a.TrackerCount).ToList();
            if (snap.Apps.Count == 0) { pv.Level = -1; pv.Headline = "Watching"; pv.Detail = "Apps show up here as soon as they use the internet."; pv.Action = "Open the map"; }
            else if (tracked.Count == 0) { pv.Level = 0; pv.Headline = "No trackers spotted"; pv.Detail = "None of your " + snap.Apps.Count + " apps has talked to a tracking company so far."; pv.Action = "See who your apps talk to"; }
            else
            {
                pv.Level = 1;
                pv.Headline = tracked.Count == 1 ? "1 app talks to trackers" : tracked.Count + " apps talk to trackers";
                pv.Detail = tracked[0].App.Name + " contacts " + tracked[0].TrackerCount + (tracked[0].TrackerCount == 1 ? " tracking company" : " tracking companies") + ". You can block them with one click.";
                pv.Action = "See which and block them";
                pv.Tab = TrackersStat;
            }
            list.Add(pv);

            // memory
            var mm = new HomeData.Status { Id = "memory", Title = "Memory", Tab = TabStrip.Memory };
            var x = _memView.Latest;
            if (x.TotalPhys > 0)
            {
                double pct = 100.0 * x.InUse / x.TotalPhys;
                long free = Math.Max(0, x.TotalPhys - x.InUse);
                var an = _memView.Analysis;
                var leak = an != null ? an.Findings.Where(f => f.Sev == MSC.Severity.High).OrderBy(f => f.Sev).FirstOrDefault() : null;
                if (pct >= 90) { mm.Level = 2; mm.Headline = "Almost out of memory"; mm.Detail = "Only " + MSC.TimeUtil.Bytes(free) + " free. Closing a big app or two will speed things up."; mm.Action = "See what's using it"; }
                else if (pct >= 80) { mm.Level = 1; mm.Headline = "Memory is tight"; mm.Detail = MSC.TimeUtil.Bytes(free) + " free of " + MSC.TimeUtil.Bytes(x.TotalPhys) + "."; mm.Action = "See what's using it"; }
                else if (leak != null) { mm.Level = 1; mm.Headline = "An app keeps growing"; mm.Detail = leak.Title + "."; mm.Action = "See which"; }
                else { mm.Level = 0; mm.Headline = "Plenty free"; mm.Detail = MSC.TimeUtil.Bytes(free) + " free of " + MSC.TimeUtil.Bytes(x.TotalPhys) + "."; mm.Action = "Details"; }
            }
            else { mm.Level = -1; mm.Headline = "Measuring"; mm.Detail = "The first reading takes a few seconds."; mm.Action = "Details"; }
            list.Add(mm);

            // temperature
            var tp = new HomeData.Status { Id = "temperature", Title = "Temperature", Tab = TabStrip.Heat };
            var hs = HeatNow();
            if (hs != null)
            {
                double t = HeatTemp(hs);
                if (double.IsNaN(t)) { tp.Level = -1; tp.Headline = "Can't read the sensors"; tp.Detail = "The processor is " + Math.Round(hs.Cpu) + "% busy. Temperatures need a sensor reader (the Heat tab can set one up)."; tp.Action = "Set it up"; }
                else if (t >= 90) { tp.Level = 2; tp.Headline = "Running hot"; tp.Detail = "The processor is at " + t.ToString("0") + "°C. Check the fans and airflow."; tp.Action = "See what's heating it"; }
                else if (t >= 80) { tp.Level = 1; tp.Headline = "Warm"; tp.Detail = "The processor is at " + t.ToString("0") + "°C, fine under load but worth watching."; tp.Action = "See what's busy"; }
                else { tp.Level = 0; tp.Headline = "Normal"; tp.Detail = "The processor is at " + t.ToString("0") + "°C" + (!double.IsNaN(hs.GpuTemp) ? ", the graphics card " + hs.GpuTemp.ToString("0") + "°C" : "") + "."; tp.Action = "Details"; }
            }
            else { tp.Level = -1; tp.Headline = "Measuring"; tp.Detail = "The first reading takes a few seconds."; tp.Action = "Details"; }
            list.Add(tp);

            // storage
            var st = new HomeData.Status { Id = "storage", Title = "Storage", Tab = TabStrip.Disk };
            var sd = SystemDrive();
            if (sd != null && sd.Total > 0)
            {
                double fp = 100.0 * sd.Free / sd.Total;
                string where = " free on " + sd.Root.TrimEnd('\\') + " (" + fp.ToString("0") + "%).";
                if (fp < 10) { st.Level = 2; st.Headline = "Almost full"; st.Detail = Theme.Bytes(sd.Free) + where + " Windows slows down and can't update when it's this full."; st.Action = "Find space to free"; }
                else if (fp < 20) { st.Level = 1; st.Headline = "Getting full"; st.Detail = Theme.Bytes(sd.Free) + where; st.Action = "Find space to free"; }
                else { st.Level = 0; st.Headline = "Plenty of space"; st.Detail = Theme.Bytes(sd.Free) + where; st.Action = "Details"; }
            }
            else { st.Level = -1; st.Headline = "Checking"; st.Detail = ""; st.Action = "Details"; }
            list.Add(st);

            // blocks
            var bl = new HomeData.Status { Id = "blocks", Title = "Blocks", Tab = TabStrip.Blocks };
            int blocks = ActiveBlocks;
            if (blocks == 0) { bl.Level = -1; bl.Headline = "Nothing blocked"; bl.Detail = "Block a tracker or an app's internet from the map; everything can be undone here."; bl.Action = "Blocks & changes"; }
            else { bl.Level = 0; bl.Headline = blocks == 1 ? "1 thing blocked" : blocks + " things blocked"; bl.Detail = _blockedTotal > 0 ? "Stopped " + _blockedTotal.ToString("N0") + (_blockedTotal == 1 ? " attempt" : " attempts") + " so far. Undo any of them in one click." : "Undo any of them in one click."; bl.Action = "See them"; }
            list.Add(bl);
        }
    }
}
