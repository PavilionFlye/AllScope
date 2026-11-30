using System;
using System.Collections.Generic;

namespace MemScope.Core
{
    public enum AppCategory { Unknown, System, Security, Browser, Launcher, Chat, Peripheral, CloudSync, Media, GpuTool, VirtualMachine, Dev, WebView, Game }

    public static class KnownApps
    {
        // Windows/core processes: never suggested for closing (restarting explorer is offered only when it leaks).
        private static readonly HashSet<string> SystemNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "system", "idle", "registry", "smss", "csrss", "wininit", "services", "lsass", "lsaiso", "svchost", "winlogon", "fontdrvhost",
            "dwm", "memory compression", "secure system", "explorer", "sihost", "taskhostw", "ctfmon", "runtimebroker", "searchhost",
            "searchindexer", "searchprotocolhost", "searchfilterhost", "startmenuexperiencehost", "shellexperiencehost", "textinputhost",
            "audiodg", "spoolsv", "wudfhost", "conhost", "dllhost", "sgrmbroker", "wmiprvse", "applicationframehost", "lockapp",
            "systemsettings", "smartscreen", "dashost", "wlanext", "unsecapp", "msdtc", "searchapp", "widgets", "widgetservice",
            "phoneexperiencehost", "useroobebroker", "crossdeviceresume", "backgroundtaskhost", "compattelrunner", "musnotification",
            "trustedinstaller", "tiworker", "mousocoreworker", "usocoreworker", "wuauclt", "sppsvc", "dataexchangehost", "aggregatorhost",
            "csrss.exe", "ngciso", "vmcompute", "vmms", "hvhost", "lsm", "dwm.exe", "mpdefendercoreservice"
        };

        private static readonly Dictionary<string, AppCategory> Names = new Dictionary<string, AppCategory>(StringComparer.OrdinalIgnoreCase)
        {
            // security
            { "msmpeng", AppCategory.Security }, { "nissrv", AppCategory.Security }, { "securityhealthservice", AppCategory.Security },
            { "securityhealthsystray", AppCategory.Security }, { "csfalconservice", AppCategory.Security }, { "mbamservice", AppCategory.Security },
            { "mbam", AppCategory.Security }, { "mbamtray", AppCategory.Security },
            // browsers
            { "chrome", AppCategory.Browser }, { "msedge", AppCategory.Browser }, { "firefox", AppCategory.Browser }, { "brave", AppCategory.Browser },
            { "opera", AppCategory.Browser }, { "opera_gx", AppCategory.Browser }, { "vivaldi", AppCategory.Browser }, { "arc", AppCategory.Browser },
            // game launchers / stores
            { "steam", AppCategory.Launcher }, { "steamwebhelper", AppCategory.Launcher }, { "steamservice", AppCategory.Launcher },
            { "epicgameslauncher", AppCategory.Launcher }, { "epicwebhelper", AppCategory.Launcher }, { "eadesktop", AppCategory.Launcher },
            { "eabackgroundservice", AppCategory.Launcher }, { "origin", AppCategory.Launcher }, { "upc", AppCategory.Launcher },
            { "uplaywebcore", AppCategory.Launcher }, { "ubisoftconnect", AppCategory.Launcher }, { "battle.net", AppCategory.Launcher },
            { "galaxyclient", AppCategory.Launcher }, { "galaxyclienthelper", AppCategory.Launcher },
            { "riotclientservices", AppCategory.Launcher }, { "riotclientux", AppCategory.Launcher }, { "riotclientuxrender", AppCategory.Launcher },
            { "rockstarservice", AppCategory.Launcher }, { "xboxpcapp", AppCategory.Launcher },
            { "gamingservices", AppCategory.Launcher }, { "playnite.desktopapp", AppCategory.Launcher },
            // chat / meetings
            { "discord", AppCategory.Chat }, { "slack", AppCategory.Chat }, { "ms-teams", AppCategory.Chat }, { "teams", AppCategory.Chat },
            { "whatsapp", AppCategory.Chat }, { "telegram", AppCategory.Chat }, { "zoom", AppCategory.Chat }, { "skype", AppCategory.Chat },
            { "signal", AppCategory.Chat },
            // peripheral / RGB utilities
            { "icue", AppCategory.Peripheral }, { "corsair.service", AppCategory.Peripheral }, { "lghub", AppCategory.Peripheral },
            { "lghub_agent", AppCategory.Peripheral }, { "lghub_updater", AppCategory.Peripheral }, { "lghub_system_tray", AppCategory.Peripheral },
            { "razer synapse 3", AppCategory.Peripheral }, { "razer synapse service", AppCategory.Peripheral }, { "rzsdkservice", AppCategory.Peripheral },
            { "razercentralservice", AppCategory.Peripheral }, { "armourycrate.service", AppCategory.Peripheral }, { "armourycrate.usersessionhelper", AppCategory.Peripheral },
            { "armourycrate", AppCategory.Peripheral }, { "lightingservice", AppCategory.Peripheral }, { "msi.centralserver", AppCategory.Peripheral },
            { "msi center", AppCategory.Peripheral }, { "nzxt cam", AppCategory.Peripheral },
            { "signalrgb", AppCategory.Peripheral }, { "openrgb", AppCategory.Peripheral }, { "wallpaper32", AppCategory.Peripheral },
            { "wallpaper64", AppCategory.Peripheral }, { "steelseriesgg", AppCategory.Peripheral }, { "steelseriesengine", AppCategory.Peripheral },
            { "vkbdevcfg", AppCategory.Peripheral }, { "joystickgremlin", AppCategory.Peripheral },
            // cloud sync
            { "onedrive", AppCategory.CloudSync }, { "dropbox", AppCategory.CloudSync }, { "googledrivefs", AppCategory.CloudSync },
            { "iclouddrive", AppCategory.CloudSync }, { "icloudservices", AppCategory.CloudSync }, { "megasync", AppCategory.CloudSync },
            // media
            { "spotify", AppCategory.Media }, { "itunes", AppCategory.Media }, { "vlc", AppCategory.Media }, { "obs64", AppCategory.Media },
            // GPU tools
            { "nvcontainer", AppCategory.GpuTool }, { "nvidia overlay", AppCategory.GpuTool }, { "nvidia share", AppCategory.GpuTool },
            { "nvidia app", AppCategory.GpuTool }, { "nvdisplay.container", AppCategory.GpuTool }, { "radeonsoftware", AppCategory.GpuTool },
            { "amdrsserv", AppCategory.GpuTool }, { "msiafterburner", AppCategory.GpuTool }, { "rtss", AppCategory.GpuTool },
            // VMs / dev
            { "vmmem", AppCategory.VirtualMachine }, { "vmmemwsl", AppCategory.VirtualMachine }, { "vmwp", AppCategory.VirtualMachine },
            { "com.docker.backend", AppCategory.VirtualMachine }, { "docker desktop", AppCategory.VirtualMachine },
            { "code", AppCategory.Dev }, { "devenv", AppCategory.Dev }, { "idea64", AppCategory.Dev }, { "godot", AppCategory.Dev },
            // embedded browsers used by other apps
            { "msedgewebview2", AppCategory.WebView }, { "cefsharp.browsersubprocess", AppCategory.WebView },
        };

        // helper processes that belong to a main app (grouped together in the Apps list)
        private static readonly Dictionary<string, string> Families = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "steamwebhelper", "steam" }, { "steamservice", "steam" }, { "epicwebhelper", "epicgameslauncher" }, { "eabackgroundservice", "eadesktop" },
            { "riotclientux", "riotclientservices" }, { "riotclientuxrender", "riotclientservices" }, { "galaxyclienthelper", "galaxyclient" },
            { "lghub_agent", "lghub" }, { "lghub_updater", "lghub" }, { "lghub_system_tray", "lghub" }, { "uplaywebcore", "upc" },
            { "corsair.service", "icue" }, { "razer synapse service", "razer synapse 3" }, { "rzsdkservice", "razer synapse 3" },
            { "armourycrate.usersessionhelper", "armourycrate.service" }, { "nvidia share", "nvidia overlay" }, { "slack helper", "slack" },
            { "discordptb", "discord" }, { "spotifywebhelper", "spotify" },
        };

        public static string Family(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            string f;
            return Families.TryGetValue(n, out f) ? f : n;
        }

        public static bool IsSystem(string name) { return SystemNames.Contains(name ?? ""); }

        public static AppCategory Category(string name, string path)
        {
            if (IsSystem(name)) return AppCategory.System;
            AppCategory c;
            if (Names.TryGetValue(name ?? "", out c)) return c;
            string p = (path ?? "").ToLowerInvariant();
            if (p.Contains("\\steamapps\\common\\") || p.Contains("\\epic games\\") || p.Contains("\\xboxgames\\") || p.Contains("\\gog galaxy\\games\\")) return AppCategory.Game;
            if (p.StartsWith("c:\\windows\\")) return AppCategory.System;
            return AppCategory.Unknown;
        }

        /// <summary>Roughly what a well-behaved app in this category uses (private bytes, whole app). Above 2-3x is "more than it should".</summary>
        public static long TypicalBytes(AppCategory c)
        {
            const long MB = 1L << 20;
            switch (c)
            {
                case AppCategory.Launcher: return 450 * MB;
                case AppCategory.Chat: return 600 * MB;
                case AppCategory.Peripheral: return 250 * MB;
                case AppCategory.CloudSync: return 300 * MB;
                case AppCategory.Media: return 400 * MB;
                case AppCategory.GpuTool: return 250 * MB;
                case AppCategory.Security: return 600 * MB;
                default: return 0; // no expectation (browsers, games, VMs depend on what you do)
            }
        }

        /// <summary>Apps that are fine to close while you're not using them (they only run in the background).</summary>
        public static bool BackgroundCandidate(AppCategory c)
        {
            return c == AppCategory.Launcher || c == AppCategory.Chat || c == AppCategory.Peripheral || c == AppCategory.CloudSync ||
                   c == AppCategory.Media || c == AppCategory.GpuTool || c == AppCategory.Unknown || c == AppCategory.Dev || c == AppCategory.VirtualMachine;
        }

        public static string Advice(AppCategory c, string name)
        {
            switch (c)
            {
                case AppCategory.Launcher: return "Game launchers keep a built-in web browser running in the background. Close it when you're not gaming and turn off 'run at startup' in its settings (or here); games still start it when needed.";
                case AppCategory.Chat: return "Chat apps are web browsers in disguise. If you don't need notifications all the time, close it or stop it from starting with Windows.";
                case AppCategory.Peripheral: return "RGB/peripheral utilities are a classic source of memory leaks. Once your lighting/profiles are saved to the device, many can be closed or removed from startup; update it if it keeps growing.";
                case AppCategory.CloudSync: return "Sync clients hold file indexes in memory. Pause or close it if you don't need live syncing.";
                case AppCategory.VirtualMachine: return name.IndexOf("wsl", StringComparison.OrdinalIgnoreCase) >= 0 || name.Equals("vmmem", StringComparison.OrdinalIgnoreCase)
                    ? "This is a WSL/Hyper-V virtual machine. 'wsl --shutdown' releases its memory; you can cap it with a .wslconfig memory limit."
                    : "Virtual machines reserve memory up front. Stop it when you're not using it.";
                case AppCategory.Browser: return "Browser memory follows your tabs and extensions. If one keeps growing while idle, find the tab/extension in the browser's own Task Manager (Shift+Esc).";
                case AppCategory.WebView: return "Edge WebView2 processes belong to other apps (Widgets, Teams, launchers...). Closing the host app frees them.";
                default: return null;
            }
        }
    }
}
