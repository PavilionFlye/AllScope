using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllScope
{
    // Opens first-time setup and hands it what it needs from the rest of the window.
    internal sealed partial class MainForm
    {
        bool _wizardOpen;

        void ShowSetupWizard(int start = 0)
        {
            if (_wizardOpen) return;
            _wizardOpen = true;
            if (!Visible) ShowFromTray();
            var host = new SetupWizard.Host
            {
                Settings = _settings,
                Demo = _demo,
                ConnConfig = () => _connView.Config,
                ApplyConn = (cfg, now) => _connView.ApplyQuickSetup(cfg, now),
                OpenConnAdvanced = () => _connView.OpenSetup(),
                FanStatus = FanHelperStatus,
                FanSetUp = SetUpFanSensors,
                FanWebServer = TurnOnLhmWebServer,
                SetBasic = v => { if (v != _settings.BasicMode) SetBasicMode(v); },
            };
            bool look = false;
            try
            {
                using (var w = new SetupWizard(host, start))
                {
                    w.ShowDialog(this);
                    look = w.WantsAppearance;
                }
            }
            catch (Exception ex) { Log.Write("First-time setup: " + ex); }
            finally { _wizardOpen = false; }
            _settings.SetupWizardDone = true;
            ApplySettingsToUi();
            _settings.Save();
            if (look) ShowAppearance();
        }

        /// <summary>Where LibreHardwareMonitor stands, and how many fans it's showing. Called off the UI thread.</summary>
        Tuple<FanHelper, int> FanHelperStatus()
        {
            if (_demo) return Tuple.Create(FanHelper.NotInstalled, 0);
            if (_heat != null && _heat.HasFans)
            {
                int n = 0;
                lock (_heat.Sync) { var last = _heat.History.LastOrDefault(); if (last != null) n = last.Fans.Count; }
                return Tuple.Create(FanHelper.Showing, n);
            }
            if (SensorBridge.Running()) return Tuple.Create(FanHelper.RunningNoServer, 0);
            return Tuple.Create(SensorBridge.FindExe() != null ? FanHelper.InstalledNotRunning : FanHelper.NotInstalled, 0);
        }

        /// <summary>At start: checks the sign-in task (and follows AllScope if it was moved), then offers first-time setup on a fresh install.</summary>
        void StartupChecks()
        {
            if (!_demo) Task.Run(() => { try { StartupTask.Refresh(); } catch (Exception ex) { Log.Write("Startup task: " + ex.Message); } });
            string demoStep = _demo ? Program.Arg("--wizard") : null;
            if (demoStep != null)
            {
                int n; int.TryParse(demoStep, out n);
                var t = new Timer { Interval = 600 };
                t.Tick += (o, e) => { t.Stop(); t.Dispose(); ShowSetupWizard(n); };
                t.Start();
                return;
            }
            if (!_demo && _settings.IsNew && !_settings.SetupWizardDone && !StartedInTray)
            {
                var t = new Timer { Interval = 400 };
                t.Tick += (o, e) => { t.Stop(); t.Dispose(); ShowSetupWizard(); };
                t.Start();
            }
        }

        /// <summary>Started by the sign-in task: stays in the tray instead of opening the window.</summary>
        static bool StartedInTray { get { return Program.Arg(StartupTask.TrayArg) != null; } }
    }
}
