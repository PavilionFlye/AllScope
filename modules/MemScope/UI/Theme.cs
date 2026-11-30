using System.Drawing;
using MemScope.Core;

namespace MemScope.UI
{
    /// <summary>MemScope's colors, remapped to AllScope's dark palette for the Memory tab.</summary>
    internal static class Theme
    {
        public static Color Bg { get { return AllScope.Theme.Panel; } }
        public static Color Panel { get { return AllScope.Theme.Deep; } }
        public static Color Card { get { return AllScope.Theme.Field; } }
        public static Color Border { get { return AllScope.Theme.Border; } }
        public static Color Grid { get { return AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Border, 0.6f); } }
        public static Color Text { get { return AllScope.Theme.Text; } }
        public static Color Muted { get { return AllScope.Theme.TextDim; } }
        public static Color Accent { get { return AllScope.Theme.Accent; } }
        public static Color InUse { get { return AllScope.Theme.Accent; } }
        public static Color InUseFill { get { return AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Accent, 0.25f); } }
        public static Color Standby { get { return AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Border, 0.8f); } }
        public static Color Commit { get { return Color.FromArgb(178, 140, 255); } }
        public static Color Limit { get { return AllScope.Theme.TextFaint; } }
        public static Color Pressure { get { return AllScope.Theme.Bad; } }
        public static Color Paging { get { return AllScope.Theme.Warn; } }
        public static Color Good { get { return AllScope.Theme.Good; } }
        public static Color Warn { get { return AllScope.Theme.Warn; } }
        public static Color Bad { get { return AllScope.Theme.Bad; } }
        public static Color Marker { get { return Color.FromArgb(45, 212, 191); } }
        public static Color Header { get { return AllScope.Theme.Text; } }
        public static Color Series { get { return AllScope.Theme.Accent; } }
        public static Color SeriesFill { get { return AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Accent, 0.22f); } }
        public static Color Trend { get { return AllScope.Theme.Bad; } }
        public static Color CaveatBg { get { return AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Warn, 0.14f); } }
        public static Color CaveatText { get { return AllScope.Theme.Mix(AllScope.Theme.Warn, AllScope.Theme.Text, 0.3f); } }
        public static Color ErrorBg { get { return AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Bad, 0.15f); } }
        public static Color InfoBg { get { return AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Accent, 0.12f); } }
        public static Color HoverBg { get { return AllScope.Theme.A(AllScope.Theme.PanelAlt, 245); } }
        public static Color GoodBg { get { return AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Good, 0.15f); } }
        public static Color Sev(Severity s)
        {
            switch (s)
            {
                case Severity.High: return Bad;
                case Severity.Medium: return Warn;
                case Severity.Low: return Accent;
                default: return Muted;
            }
        }

        public static Color SevBg(Severity s)
        {
            switch (s)
            {
                case Severity.High: return AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Bad, 0.12f);
                case Severity.Medium: return AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Warn, 0.12f);
                case Severity.Low: return AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Accent, 0.1f);
                default: return Card;
            }
        }

        public static string SevName(Severity s)
        {
            switch (s)
            {
                case Severity.High: return "FIX THIS";
                case Severity.Medium: return "WORTH A LOOK";
                case Severity.Low: return "OPTIONAL";
                default: return "FYI";
            }
        }
    }
}
