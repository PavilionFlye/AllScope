using System;
using System.Collections.Generic;
using System.Text;

namespace AllScope
{
    /// <summary>Apps known to run their own servers on a cloud provider, so that traffic isn't a mystery.</summary>
    internal static class KnownHosting
    {
        sealed class Entry { public string Token; public string[] Providers; public string Note; }

        static readonly Entry[] Entries =
        {
            new Entry { Token = "discord", Providers = new[] { "Google Cloud", "Cloudflare" },
                Note = "Discord runs most of its servers on Google Cloud, and since 2025 its voice chat runs on Cloudflare's network." },
            new Entry { Token = "spotify", Providers = new[] { "Google Cloud" }, Note = "Spotify runs its service on Google Cloud." },
        };

        static string Norm(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        static Entry Find(string appName)
        {
            string n = Norm(appName);
            if (n.Length == 0) return null;
            foreach (var e in Entries) if (n.Contains(e.Token)) return e;
            return null;
        }

        public static bool Expected(string appName, string provider, out string note)
        {
            note = null;
            var e = Find(appName);
            if (e == null || provider == null) return false;
            foreach (var p in e.Providers)
                if (provider.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0) { note = e.Note; return true; }
            return false;
        }

        public static string NoteFor(string appName) { var e = Find(appName); return e != null ? e.Note : null; }
    }

    /// <summary>Works out who runs a server and what kind of business it is.</summary>
    internal static class Classifier
    {
        static readonly HashSet<string> VoiceApps = new HashSet<string> { "discord", "zoom", "teams", "skype", "slack", "whatsapp", "telegram", "signal", "teamspeak", "mumble", "guilded" };

        static bool IsVoiceApp(string appName)
        {
            string n = Normalize(appName ?? "");
            foreach (var v in VoiceApps) if (n.Contains(v)) return true;
            return false;
        }

        /// <summary>True when the app's own name appears in the subdomain, e.g. "discord-uploads.storage.googleapis.com".</summary>
        static bool HostMentionsApp(string host, string appName)
        {
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(appName)) return false;
            string app = Normalize(appName);
            if (app.Length < 4) return false;
            string bd = BaseDomain(host);
            string sub = host.Length > bd.Length ? host.Substring(0, host.Length - bd.Length) : "";
            return Normalize(sub).Contains(app);
        }

        static Classification OwnCloud(string appName, string provider, string note)
        {
            return Make(Category.Services, appName + " (on " + provider + ")", Confidence.FirstParty, note);
        }
        sealed class Rule
        {
            public string Company;
            public Category Cat;
        }

        static readonly Dictionary<string, Rule> Domains = new Dictionary<string, Rule>(StringComparer.OrdinalIgnoreCase);
        static readonly List<KeyValuePair<string, Rule>> Owners = new List<KeyValuePair<string, Rule>>();

        static readonly HashSet<string> AdWords = new HashSet<string> { "ads", "ad", "adserver", "adsrv", "adserve", "advert", "adverts", "advertising", "adx", "banner", "banners", "adtrack" };
        static readonly HashSet<string> AnalyticsWords = new HashSet<string> { "analytics", "analytic", "tracking", "track", "tracker", "stats", "stat", "statistics", "collect", "collector", "beacon", "pixel", "insights", "measurement", "attribution" };
        static readonly HashSet<string> TelemetryWords = new HashSet<string> { "telemetry", "metrics", "metric", "datarouter", "events", "event", "log", "logs", "logging", "logger", "logcollector", "diag", "diagnostics", "perf", "monitoring", "rum", "uspider", "ingest" };
        static readonly HashSet<string> CrashWords = new HashSet<string> { "crash", "crashes", "crashreport", "crashreports", "crashreporter", "crashdump", "minidump", "dumps", "sentry", "bugreport", "bugsplat" };
        static readonly HashSet<int> NonGameUdpPorts = new HashSet<int> { 53, 67, 68, 123, 137, 138, 443, 1900, 3702, 5353, 5355 };

        static void D(Category cat, string company, params string[] domains)
        {
            var r = new Rule { Company = company, Cat = cat };
            foreach (var d in domains) Domains[d] = r;
        }

        static void O(Category cat, string company, params string[] ownerFragments)
        {
            var r = new Rule { Company = company, Cat = cat };
            foreach (var f in ownerFragments) Owners.Add(new KeyValuePair<string, Rule>(f.ToLowerInvariant(), r));
        }

        static Classifier()
        {
            // ---------- Advertising / ad tech / data brokers ----------
            D(Category.Advertising, "Google Ads", "doubleclick.net", "googlesyndication.com", "googleadservices.com", "googletagservices.com", "adservice.google.com", "admob.com", "pagead2.googlesyndication.com");
            D(Category.Advertising, "Meta Audience Network", "an.facebook.com");
            D(Category.Advertising, "Unity Ads", "unityads.unity3d.com", "ads.unity3d.com");
            D(Category.Advertising, "AppLovin", "applovin.com", "applvn.com", "applovin.io");
            D(Category.Advertising, "ironSource / LevelPlay", "ironsrc.com", "ironsrc.mobi", "supersonicads.com", "ironsource.mobi", "ironsrc.net");
            D(Category.Advertising, "Vungle / Liftoff", "vungle.com", "liftoff.io");
            D(Category.Advertising, "Chartboost", "chartboost.com");
            D(Category.Advertising, "AdColony", "adcolony.com");
            D(Category.Advertising, "Digital Turbine", "digitalturbine.com", "fyber.com", "inner-active.mobi");
            D(Category.Advertising, "InMobi", "inmobi.com");
            D(Category.Advertising, "MoPub", "mopub.com");
            D(Category.Advertising, "Tapjoy", "tapjoy.com");
            D(Category.Advertising, "Mintegral", "mintegral.com", "mintegral.net", "rayjump.com");
            D(Category.Advertising, "Pangle (ByteDance)", "pangle.io", "pangleglobal.com", "pangolin-sdk-toutiao.com");
            D(Category.Advertising, "Smaato", "smaato.net", "smaato.com");
            D(Category.Advertising, "Criteo", "criteo.com", "criteo.net");
            D(Category.Advertising, "Xandr (Microsoft Ads)", "adnxs.com");
            D(Category.Advertising, "Magnite", "rubiconproject.com");
            D(Category.Advertising, "PubMatic", "pubmatic.com");
            D(Category.Advertising, "OpenX", "openx.net");
            D(Category.Advertising, "Amazon Ads", "amazon-adsystem.com");
            D(Category.Advertising, "The Trade Desk", "adsrvr.org");
            D(Category.Advertising, "Moat (Oracle)", "moatads.com");
            D(Category.Advertising, "Taboola", "taboola.com");
            D(Category.Advertising, "Outbrain", "outbrain.com");
            D(Category.Advertising, "Adform", "adform.net");
            D(Category.Advertising, "Appodeal", "appodeal.com");
            D(Category.Advertising, "Start.io", "startappservice.com", "startapp.com");
            D(Category.Advertising, "adjoe", "adjoe.io");
            D(Category.Advertising, "Anzu (in-game ads)", "anzu.io");
            D(Category.Advertising, "Bidstack (in-game ads)", "bidstack.com");
            D(Category.Advertising, "AdinPlay", "adinplay.com");
            D(Category.Advertising, "comScore", "scorecardresearch.com");
            D(Category.Advertising, "Quantcast", "quantserve.com", "quantcount.com");
            D(Category.Advertising, "LiveRamp (data broker)", "liveramp.com", "rlcdn.com");
            D(Category.Advertising, "Oracle BlueKai (data broker)", "bluekai.com");
            D(Category.Advertising, "Salesforce DMP (data broker)", "krxd.net");
            D(Category.Advertising, "Tencent Ads", "gdt.qq.com");
            D(Category.Advertising, "Yandex Ads", "an.yandex.ru");

            // ---------- Marketing attribution (MMPs) ----------
            D(Category.Attribution, "AppsFlyer", "appsflyer.com", "appsflyersdk.com");
            D(Category.Attribution, "Adjust", "adjust.com", "adjust.io", "adjust.net.in", "adjust.world");
            D(Category.Attribution, "Kochava", "kochava.com");
            D(Category.Attribution, "Branch", "branch.io", "app.link");
            D(Category.Attribution, "Singular", "singular.net");
            D(Category.Attribution, "Tenjin", "tenjin.com", "tenjin.io");
            D(Category.Attribution, "Airbridge", "airbridge.io");

            // ---------- Third-party analytics ----------
            D(Category.Analytics, "Google Analytics", "google-analytics.com", "analytics.google.com", "googletagmanager.com", "ssl.google-analytics.com");
            D(Category.Analytics, "Firebase Analytics (Google)", "app-measurement.com", "firebaselogging-pa.googleapis.com", "firebaselogging.googleapis.com", "firebaseinstallations.googleapis.com", "firebaseremoteconfig.googleapis.com");
            D(Category.Analytics, "Meta (Facebook SDK)", "graph.facebook.com", "connect.facebook.net", "graph.instagram.com");
            D(Category.Analytics, "GameAnalytics", "gameanalytics.com");
            D(Category.Analytics, "Unity Analytics", "cloud.unity3d.com", "analytics.unity3d.com", "deltadna.net");
            D(Category.Analytics, "Amplitude", "amplitude.com");
            D(Category.Analytics, "Mixpanel", "mixpanel.com");
            D(Category.Analytics, "Segment", "segment.io", "segment.com");
            D(Category.Analytics, "Braze", "braze.com", "braze.eu", "appboy.com");
            D(Category.Analytics, "OneSignal", "onesignal.com");
            D(Category.Analytics, "CleverTap", "clevertap.com", "clevertap-prod.com", "wzrkt.com");
            D(Category.Analytics, "Leanplum", "leanplum.com");
            D(Category.Analytics, "Swrve", "swrve.com");
            D(Category.Analytics, "Microsoft App Center", "appcenter.ms");
            D(Category.Analytics, "Heap", "heapanalytics.com");
            D(Category.Analytics, "PostHog", "posthog.com");
            D(Category.Analytics, "mParticle", "mparticle.com");
            D(Category.Analytics, "Microsoft Clarity", "clarity.ms");
            D(Category.Analytics, "Hotjar", "hotjar.com", "hotjar.io");
            D(Category.Analytics, "Adobe Analytics", "omtrdc.net", "2o7.net", "demdex.net");
            D(Category.Analytics, "Statsig", "statsig.com", "featuregates.org", "statsigapi.net");
            D(Category.Analytics, "Umeng (Alibaba)", "umeng.com", "umengcloud.com");
            D(Category.Analytics, "Tencent Beacon", "beacon.qq.com");
            D(Category.Analytics, "TalkingData", "talkingdata.com", "talkingdata.net");
            D(Category.Analytics, "ThinkingData", "thinkingdata.cn", "thinkingdata.io");
            D(Category.Analytics, "Sensors Data", "sensorsdata.cn");
            D(Category.Analytics, "Yandex AppMetrica", "appmetrica.yandex.net", "appmetrica.yandex.com", "mc.yandex.ru");
            D(Category.Analytics, "ByteDance SDK", "byteoversea.com", "ibytedtos.com", "tiktokv.com");
            D(Category.Analytics, "Cloudflare Web Analytics", "cloudflareinsights.com");

            // ---------- First-party / engine / OS telemetry ----------
            D(Category.Telemetry, "Epic Games telemetry", "datarouter.ol.epicgames.com", "datarouter.ol.epicgames.net");
            D(Category.Telemetry, "EA telemetry", "data.ea.com", "river.data.ea.com");
            D(Category.Telemetry, "Microsoft telemetry", "data.microsoft.com", "events.data.microsoft.com", "telemetry.microsoft.com", "aria.microsoft.com", "data.msn.com");
            D(Category.Telemetry, "Unity performance telemetry", "perf-events.cloud.unity3d.com");
            D(Category.Telemetry, "HoYoverse telemetry", "log-upload-os.hoyoverse.com", "log-upload-os.mihoyo.com", "log-upload.mihoyo.com", "overseauspider.yuanshen.com");
            D(Category.Telemetry, "Roblox telemetry", "ecsv2.roblox.com", "ephemeralcounters.api.roblox.com", "metrics.roblox.com");
            D(Category.Telemetry, "NVIDIA telemetry", "gfe.nvidia.com", "events.gfe.nvidia.com", "telemetry.nvidia.com");
            D(Category.Telemetry, "New Relic", "newrelic.com", "nr-data.net");
            D(Category.Telemetry, "Datadog", "datadoghq.com", "datadoghq.eu", "browser-intake-datadoghq.com");
            D(Category.Telemetry, "LaunchDarkly", "launchdarkly.com");

            // ---------- Crash reporting ----------
            D(Category.Crash, "Sentry", "sentry.io", "sentry-cdn.com");
            D(Category.Crash, "Firebase Crashlytics", "crashlytics.com", "firebasecrashlytics.googleapis.com", "crashlyticsreports-pa.googleapis.com");
            D(Category.Crash, "Bugsnag", "bugsnag.com");
            D(Category.Crash, "Backtrace", "backtrace.io");
            D(Category.Crash, "BugSplat", "bugsplat.com", "bugsplatsoftware.com");
            D(Category.Crash, "Raygun", "raygun.io", "raygun.com");
            D(Category.Crash, "Instabug", "instabug.com");
            D(Category.Crash, "Tencent Bugly", "bugly.qq.com");
            D(Category.Crash, "Windows Error Reporting", "watson.microsoft.com", "watson.telemetry.microsoft.com");

            // ---------- Anti-cheat / DRM ----------
            D(Category.AntiCheat, "Easy Anti-Cheat", "easyanticheat.net");
            D(Category.AntiCheat, "BattlEye", "battleye.com");
            D(Category.AntiCheat, "XIGNCODE3", "wellbia.com");
            D(Category.AntiCheat, "nProtect GameGuard", "nprotect.com", "nprotect.net");
            D(Category.AntiCheat, "FACEIT", "faceit.com", "faceit-cdn.net");
            D(Category.AntiCheat, "ESEA", "esea.net");
            D(Category.AntiCheat, "Tencent ACE", "anticheatexpert.com");
            D(Category.AntiCheat, "Denuvo", "denuvo.com");

            // ---------- Platforms, publishers, game backends ----------
            D(Category.Services, "Valve / Steam", "steampowered.com", "steamcommunity.com", "steamcontent.com", "steamserver.net", "steamstatic.com", "valvesoftware.com", "steamusercontent.com", "steam-chat.com", "steamgames.com");
            D(Category.Services, "Epic Games", "epicgames.com", "epicgames.dev", "epicgames.net", "unrealengine.com", "fortnite.com");
            D(Category.Services, "Electronic Arts", "ea.com", "origin.com", "tnt-ea.com");
            D(Category.Services, "Ubisoft", "ubi.com", "ubisoft.com", "ubisoftconnect.com");
            D(Category.Services, "Blizzard / Battle.net", "battle.net", "blizzard.com", "blizzard.cn");
            D(Category.Services, "Riot Games", "riotgames.com", "riotcdn.net", "pvp.net", "leagueoflegends.com", "playvalorant.com");
            D(Category.Services, "Xbox / Microsoft", "xboxlive.com", "xbox.com", "xboxservices.com", "gamepass.com", "playfabapi.com", "playfab.com");
            D(Category.Services, "PlayStation Network", "playstation.net", "playstation.com", "sonyentertainmentnetwork.com");
            D(Category.Services, "Rockstar Games", "rockstargames.com");
            D(Category.Services, "Activision", "activision.com", "callofduty.com", "demonware.net");
            D(Category.Services, "Bethesda", "bethesda.net");
            D(Category.Services, "2K", "2k.com", "take2games.com");
            D(Category.Services, "GOG", "gog.com", "gogalaxy.com");
            D(Category.Services, "Wargaming", "wargaming.net", "wargaming.com", "worldoftanks.com");
            D(Category.Services, "Gaijin", "gaijin.net");
            D(Category.Services, "Nexon", "nexon.com", "nexon.net", "nexon.io");
            D(Category.Services, "Krafton", "krafton.com", "pubg.com");
            D(Category.Services, "Bungie", "bungie.net");
            D(Category.Services, "HoYoverse", "hoyoverse.com", "mihoyo.com", "yuanshen.com", "hoyolab.com");
            D(Category.Services, "Garena", "garena.com");
            D(Category.Services, "NetEase", "netease.com", "163.com", "easebar.com");
            D(Category.Services, "Tencent", "tencent.com", "qq.com", "gtimg.com", "tencentgames.com", "levelinfinite.com", "tencentcloudapi.com");
            D(Category.Services, "Roblox", "roblox.com", "rbxcdn.com", "roblox.cn");
            D(Category.Services, "Minecraft / Mojang", "minecraft.net", "mojang.com", "minecraftservices.com");
            D(Category.Services, "Supercell", "supercell.com", "supercell.net");
            D(Category.Services, "Zynga", "zynga.com");
            D(Category.Services, "Unity", "unity3d.com", "unity.com");
            D(Category.Services, "Discord", "discord.com", "discordapp.com", "discord.gg", "discordapp.net", "discord.media");
            D(Category.Services, "Twitch", "twitch.tv", "ttvnw.net", "jtvnw.net");
            D(Category.Services, "Vivox voice chat", "vivox.com");
            D(Category.Services, "Agora voice", "agora.io", "agoraio.cn", "sd-rtn.com");
            D(Category.Services, "Photon multiplayer", "photonengine.com", "photonengine.io", "exitgames.com");
            D(Category.Services, "Game backend (Heroic Labs)", "heroiclabs.com");
            D(Category.Services, "Game backend (AccelByte)", "accelbyte.io");
            D(Category.Services, "Game backend (LootLocker)", "lootlocker.io");
            D(Category.Services, "Game backend (Beamable)", "beamable.com");
            D(Category.Services, "Game backend (brainCloud)", "braincloudservers.com");
            D(Category.Services, "mod.io", "mod.io", "modapi.io");
            D(Category.Services, "Overwolf", "overwolf.com");
            D(Category.Services, "i3D.net (game hosting)", "i3d.net");
            D(Category.Services, "Windows Update", "windowsupdate.com", "update.microsoft.com", "delivery.mp.microsoft.com");
            D(Category.Services, "Windows connectivity check", "msftconnecttest.com", "msftncsi.com");
            D(Category.Services, "Microsoft", "microsoft.com", "live.com", "office.com", "office.net", "microsoftonline.com", "bing.com", "msn.com", "skype.com", "windows.com");
            D(Category.Services, "Google", "google.com", "youtube.com", "ytimg.com", "googlevideo.com", "ggpht.com", "gmail.com");
            D(Category.Services, "Apple", "apple.com", "icloud.com", "mzstatic.com");
            D(Category.Services, "GitHub", "github.com", "githubusercontent.com");

            // ---------- Cloud / CDN (owner hidden) ----------
            D(Category.Cloud, "Amazon Web Services", "amazonaws.com", "awsglobalaccelerator.com", "aws.dev");
            D(Category.Cloud, "Amazon CloudFront", "cloudfront.net");
            D(Category.Cloud, "Akamai", "akamai.net", "akamaiedge.net", "akamaized.net", "akamaitechnologies.com", "edgekey.net", "edgesuite.net", "akamaihd.net", "akadns.net");
            D(Category.Cloud, "Fastly", "fastly.net", "fastlylb.net", "fastly.com");
            D(Category.Cloud, "Cloudflare", "cloudflare.com", "cloudflare.net", "cloudflare-dns.com");
            D(Category.Cloud, "Microsoft Azure", "azureedge.net", "azurefd.net", "azure.com", "windows.net", "cloudapp.net", "trafficmanager.net", "msedge.net", "azure-dns.com");
            D(Category.Cloud, "Google Cloud", "googleapis.com", "gstatic.com", "googleusercontent.com", "1e100.net", "appspot.com", "run.app", "firebaseio.com", "web.app");
            D(Category.Cloud, "DigitalOcean", "digitalocean.com", "digitaloceanspaces.com");
            D(Category.Cloud, "Linode (Akamai)", "linode.com", "linodeobjects.com", "linodeusercontent.com");
            D(Category.Cloud, "OVHcloud", "ovh.net", "ovh.com");
            D(Category.Cloud, "Hetzner", "your-server.de", "hetzner.com");
            D(Category.Cloud, "Vultr", "vultr.com", "vultrusercontent.com");
            D(Category.Cloud, "G-Core Labs", "gcorelabs.com", "gcore.com", "gcdn.co");
            D(Category.Cloud, "BunnyCDN", "b-cdn.net", "bunnycdn.com");
            D(Category.Cloud, "CDN77", "cdn77.org", "cdn77.com");
            D(Category.Cloud, "Edgio", "edgecastcdn.net", "llnwd.net", "llnw.net");
            D(Category.Cloud, "Alibaba Cloud", "aliyuncs.com", "alicdn.com", "alibabacloud.com");
            D(Category.Cloud, "Tencent Cloud", "myqcloud.com", "tencent-cloud.net");
            D(Category.Cloud, "Oracle Cloud", "oraclecloud.com");

            // ---------- IP owner (RDAP) fragments, checked in order ----------
            O(Category.Analytics, "Meta (by IP owner)", "facebook", "meta platforms");
            O(Category.Advertising, "AppLovin (by IP owner)", "applovin");
            O(Category.Services, "Valve / Steam", "valve corp", "valve-corp");
            O(Category.Services, "Epic Games", "epic games", "epicgames");
            O(Category.Services, "Riot Games", "riot games", "riotgames");
            O(Category.Services, "Blizzard / Battle.net", "blizzard");
            O(Category.Services, "Electronic Arts", "electronic arts");
            O(Category.Services, "Ubisoft", "ubisoft");
            O(Category.Services, "Activision", "activision");
            O(Category.Services, "i3D.net (game hosting)", "i3d");
            O(Category.Services, "Unity", "unity technologies", "multiplay");
            O(Category.Services, "Roblox", "roblox");
            O(Category.Services, "Discord", "discord");
            O(Category.Services, "Nexon", "nexon");
            O(Category.Services, "NetEase", "netease");
            O(Category.Services, "Krafton", "krafton");
            O(Category.Services, "Bungie", "bungie");
            O(Category.Services, "Wargaming", "wargaming");
            O(Category.Services, "HoYoverse", "mihoyo", "cognosphere", "hoyoverse");
            O(Category.Cloud, "Amazon Web Services", "amazon", "aws");
            O(Category.Cloud, "Google Cloud", "google");
            O(Category.Cloud, "Microsoft Azure", "microsoft");
            O(Category.Cloud, "Cloudflare", "cloudflare");
            O(Category.Cloud, "Akamai", "akamai", "linode");
            O(Category.Cloud, "Fastly", "fastly");
            O(Category.Cloud, "DigitalOcean", "digitalocean");
            O(Category.Cloud, "OVHcloud", "ovh");
            O(Category.Cloud, "Hetzner", "hetzner");
            O(Category.Cloud, "Oracle Cloud", "oracle");
            O(Category.Cloud, "Alibaba Cloud", "alibaba", "aliyun");
            O(Category.Cloud, "Tencent Cloud", "tencent");
            O(Category.Cloud, "Vultr", "vultr", "choopa", "constant company");
            O(Category.Cloud, "G-Core Labs", "g-core", "gcore");
            O(Category.Cloud, "Zenlayer", "zenlayer");
            O(Category.Cloud, "Leaseweb", "leaseweb");
            O(Category.Cloud, "Edgio", "edgecast", "edgio", "limelight");
        }

        /// <summary>Finds the most specific rule for a hostname (longest matching suffix).</summary>
        static Rule MatchDomain(string host, out string matched)
        {
            matched = null;
            if (string.IsNullOrEmpty(host)) return null;
            string h = host.TrimEnd('.');
            int start = 0;
            while (true)
            {
                string candidate = start == 0 ? h : h.Substring(start);
                Rule r;
                if (Domains.TryGetValue(candidate, out r)) { matched = candidate; return r; }
                int dot = h.IndexOf('.', start);
                if (dot < 0) return null;
                start = dot + 1;
            }
        }

        static Rule MatchOwner(string owner)
        {
            if (string.IsNullOrEmpty(owner)) return null;
            string o = owner.ToLowerInvariant();
            foreach (var kv in Owners)
            {
                if (kv.Key.Length <= 3)
                {
                    // short fragments like "aws"/"ovh" must be whole words
                    foreach (var w in SplitWords(o, true)) if (w == kv.Key) return kv.Value;
                }
                else if (o.Contains(kv.Key)) return kv.Value;
            }
            return null;
        }

        public static string BaseDomain(string host)
        {
            if (string.IsNullOrEmpty(host)) return host;
            var parts = host.TrimEnd('.').Split('.');
            if (parts.Length <= 2) return host.TrimEnd('.');
            string tld = parts[parts.Length - 1], sld = parts[parts.Length - 2];
            if (tld.Length == 2 && (sld == "co" || sld == "com" || sld == "net" || sld == "org" || sld == "gov" || sld == "ac" || sld == "edu" || sld == "ne" || sld == "or" || sld == "go" || sld == "gob"))
                return string.Join(".", parts, parts.Length - 3, 3);
            return sld + "." + tld;
        }

        static List<string> SplitWords(string s, bool keepDigits = false)
        {
            var list = new List<string>();
            var sb = new StringBuilder();
            foreach (char c in s)
            {
                if ((c >= 'a' && c <= 'z') || (keepDigits && c >= '0' && c <= '9')) sb.Append(c);
                else { if (sb.Length > 0) { list.Add(sb.ToString()); sb.Clear(); } }
            }
            if (sb.Length > 0) list.Add(sb.ToString());
            return list;
        }

        static string Normalize(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s.ToLowerInvariant()) if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
            return sb.ToString();
        }

        /// <summary>Category guessed from words in the subdomain part of a hostname ("telemetry.foo.com").</summary>
        static Category? GuessFromWords(string host, out string word)
        {
            word = null;
            string bd = BaseDomain(host);
            if (bd == null || host.Length <= bd.Length) return null;
            string sub = host.Substring(0, host.Length - bd.Length).ToLowerInvariant();
            var words = SplitWords(sub);
            foreach (var w in words) if (CrashWords.Contains(w)) { word = w; return Category.Crash; }
            foreach (var w in words) if (AdWords.Contains(w)) { word = w; return Category.Advertising; }
            foreach (var w in words) if (AnalyticsWords.Contains(w)) { word = w; return Category.Analytics; }
            foreach (var w in words) if (TelemetryWords.Contains(w)) { word = w; return Category.Telemetry; }
            return null;
        }

        static bool IsFirstParty(string host, string appName)
        {
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(appName)) return false;
            string bd = BaseDomain(host);
            int dot = bd.IndexOf('.');
            string label = Normalize(dot > 0 ? bd.Substring(0, dot) : bd);
            string app = Normalize(appName);
            if (label.Length < 4 || app.Length < 4) return false;
            return app.Contains(label) || label.Contains(app);
        }

        static Classification Make(Category c, string company, Confidence conf, string note)
        {
            return new Classification { Cat = c, Company = company, Conf = conf, Note = note };
        }

        /// <summary>AllScope.exe's own path, so its own connections can be explained instead of guessed at.</summary>
        public static string SelfExe;

        static bool IsSelf(Endpoint ep)
        {
            var app = ep.App;
            if (app == null || string.IsNullOrEmpty(SelfExe)) return false;
            if (string.Equals(app.ExePath, SelfExe, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var p in app.ExePaths()) if (string.Equals(p, SelfExe, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static bool EndsWith(string host, params string[] domains)
        {
            if (host == null) return false;
            foreach (var d in domains) if (host == d || host.EndsWith("." + d, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// Everything AllScope itself connects to, in plain words: what it's for, when it happens and how to turn
        /// it off. Anything else gets flagged as unexpected, so a surprise never hides behind AllScope's name.
        /// </summary>
        public static Classification ExplainSelf(string host, string ip, List<int> ports)
        {
            host = (host ?? "").ToLowerInvariant().TrimEnd('.');
            bool dns = ports != null && ports.Contains(0x10000 | 53);
            string why, note;
            if (host.Contains("rdap") || EndsWith(host, "arin.net", "ripe.net", "apnic.net", "lacnic.net", "afrinic.net", "rdap.org", "iana.org"))
            {
                why = "owner lookup";
                note = "AllScope asking a public internet registry (RDAP) who owns a server that has no name, so it can show you the company behind it. Only that server's address is sent, nothing about you. Turn it off in Options > Settings > Live Network Map.";
            }
            else if (EndsWith(host, "ieee.org"))
            {
                why = "device-maker list";
                note = "AllScope downloading the IEEE's public list of network-card makers, to name the devices on your network (Center: This PC > Find the devices on my network). It's downloaded once and kept.";
            }
            else if (EndsWith(host, "speed.cloudflare.com"))
            {
                why = "speed test";
                note = "AllScope's download speed test (Connection tab > Download speed): it measures your connection's top speed by downloading test data from Cloudflare. It only runs when you start a check.";
            }
            else if (dns || ip == "1.1.1.1" || ip == "1.0.0.1" || ip == "2606:4700:4700::1111" || EndsWith(host, "one.one.one.one", "cloudflare-dns.com"))
            {
                why = "DNS timing";
                note = "AllScope's connection monitoring asking Cloudflare's public DNS (1.1.1.1) for an address now and then, to tell whether slow loading comes from DNS or from your connection. It only runs while connection monitoring is on (Connection tab).";
            }
            else if (EndsWith(host, "github.com", "githubusercontent.com"))
            {
                why = "update check";
                note = "AllScope checking GitHub for a newer version, about once a day (or when you choose Check for updates now), and, only when you click Update now, downloading the new version's zip from GitHub's release files (githubusercontent.com). Nothing about you is sent. Turn the daily check off in Options > Settings > Updates & help.";
            }
            else if (EndsWith(host, "db-ip.com"))
            {
                why = "globe country list";
                note = "AllScope downloading DB-IP's free list of which country each internet address is in, for the Globe view. It only happens after you said yes on the globe, then about once a month.";
            }
            else if (EndsWith(host, "windowsupdate.com", "update.microsoft.com", "delivery.mp.microsoft.com", "download.microsoft.com"))
            {
                why = "driver updates";
                note = "AllScope asking Windows Update for newer drivers (Drivers tab > Find newer or Install all). Only happens when you press one of those.";
            }
            else
            {
                why = "unexpected";
                note = "AllScope itself connected here, and it isn't one of the things AllScope is meant to fetch (owner lookups, the update check, the speed test, DNS timing, the device-maker list, the globe's country list or driver updates). If it keeps showing up, please tell us with Options > Report a problem.";
            }
            return new Classification { Cat = Category.Services, Company = "AllScope · " + why, Conf = Confidence.Self, Note = note, Why = why };
        }

        public static Classification Classify(Endpoint ep, string appName)
        {
            var ip = ep.Ip;
            if (ip.IsLocal) return Make(Category.Local, "Your network", Confidence.Known, null);
            if (IsSelf(ep))
            {
                var h = ep.Host;
                return ExplainSelf(h != null ? h.Name : ip.Reverse, ip.Text, ep.Ports());
            }

            var host = ep.Host;
            string hostName = host != null ? host.Name : null;
            string matched;

            // 1. Hostname matches a known company (non-CDN)
            Rule hostRule = MatchDomain(hostName, out matched);
            if (hostRule != null && hostRule.Cat != Category.Cloud)
                return Make(hostRule.Cat, hostRule.Company, Confidence.Known, "Matched " + matched);

            // 2. CNAME aliases (catches trackers hidden behind the game's own domain)
            if (host != null)
            {
                foreach (var alias in host.Aliases)
                {
                    string am;
                    var r = MatchDomain(alias, out am);
                    if (r != null && r.Cat != Category.Cloud)
                        return Make(r.Cat, r.Company, Confidence.Cname, "CNAME alias " + alias);
                }
            }

            // 3. Words in the hostname ("telemetry.", "analytics.", "crash.")
            if (hostName != null)
            {
                string word;
                var guess = GuessFromWords(hostName, out word);
                if (guess.HasValue)
                    return Make(guess.Value, BaseDomain(hostName), Confidence.Guess, "Hostname contains \"" + word + "\"");
            }

            // 4. The game's own domain
            if (hostName != null && IsFirstParty(hostName, appName))
                return Make(Category.Services, appName + " (own servers)", Confidence.FirstParty, "Domain matches the app name");

            // 5. Hostname is a CDN / cloud name (unless it's clearly the app's own servers there)
            if (hostRule != null)
            {
                string hostingNote;
                if (HostMentionsApp(hostName, appName)) return OwnCloud(appName, hostRule.Company, "Hostname contains the app's name");
                if (KnownHosting.Expected(appName, hostRule.Company, out hostingNote)) return OwnCloud(appName, hostRule.Company, hostingNote);
                return Make(hostRule.Cat, hostRule.Company, Confidence.Known, "Matched " + matched);
            }
            if (host != null)
            {
                foreach (var alias in host.Aliases)
                {
                    string am;
                    var r = MatchDomain(alias, out am);
                    if (r != null) return Make(Category.Unknown, BaseDomain(hostName), Confidence.Cname, "Hosted on " + r.Company + " (" + alias + ")");
                }
            }

            string owner = ip.Owner;
            Rule ownerRule = MatchOwner(owner);

            // 6. Unnamed UDP to an unusual port: almost certainly gameplay
            if (hostName == null && ep.HasUdp && !ep.HasTcp && !NonGameUdpPorts.Contains(ep.FirstPort) && IsVoiceApp(appName))
                return Make(Category.Services, appName + " voice/video", Confidence.Pattern, "Real-time UDP traffic" + (ownerRule != null ? ", hosted on " + ownerRule.Company : owner != null ? ", IP owner " + owner : ""));
            if (hostName == null && ep.HasUdp && !ep.HasTcp && !NonGameUdpPorts.Contains(ep.FirstPort))
            {
                string who = ownerRule != null ? ownerRule.Company : (owner ?? "Game server / peer");
                return Make(Category.Gameplay, who, Confidence.Pattern, "UDP port " + ep.FirstPort + " with no hostname");
            }

            // 7. Known host name we have no rule for
            if (hostName != null)
            {
                string note = ownerRule != null ? "Hosted on " + ownerRule.Company : (owner != null ? "IP owner: " + owner : null);
                return Make(Category.Unknown, BaseDomain(hostName), Confidence.None, note);
            }

            // 8. No DNS name: reverse DNS, then the IP owner
            string rev = ip.Reverse;
            if (rev != null)
            {
                string rm;
                var rr = MatchDomain(rev, out rm);
                string hn;
                if (rr != null && rr.Cat == Category.Cloud && KnownHosting.Expected(appName, rr.Company, out hn)) return OwnCloud(appName, rr.Company, hn);
                if (rr != null) return Make(rr.Cat, rr.Company, Confidence.Reverse, "Reverse DNS " + rev);
            }
            string ownerNote;
            if (ownerRule != null && ownerRule.Cat == Category.Cloud && KnownHosting.Expected(appName, ownerRule.Company, out ownerNote)) return OwnCloud(appName, ownerRule.Company, ownerNote);
            if (ownerRule != null) return Make(ownerRule.Cat, ownerRule.Company, Confidence.Owner, "IP owner: " + owner);
            if (owner != null) return Make(Category.Unknown, owner, Confidence.Owner, "IP owner: " + owner);
            if (rev != null) return Make(Category.Unknown, BaseDomain(rev), Confidence.Reverse, "Reverse DNS " + rev);
            return Make(Category.Unknown, ip.Text, Confidence.None, "No name found yet");
        }
    }
}
