using System.Drawing;
using MemScope.Core;

namespace MemScope.UI
{
    /// <summary>MemScope's colors, remapped to AllScope's dark palette for the Memory tab.</summary>
    internal static class Theme
    {
        public static readonly Color Bg = AllScope.Theme.Panel;
        public static readonly Color Panel = AllScope.Theme.Deep;
        public static readonly Color Card = AllScope.Theme.Field;
        public static readonly Color Border = AllScope.Theme.Border;
        public static readonly Color Grid = AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Border, 0.6f);
        public static readonly Color Text = AllScope.Theme.Text;
        public static readonly Color Muted = AllScope.Theme.TextDim;
        public static readonly Color Accent = AllScope.Theme.Accent;
        public static readonly Color InUse = AllScope.Theme.Accent;
        public static readonly Color InUseFill = AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Accent, 0.25f);
        public static readonly Color Standby = AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Border, 0.8f);
        public static readonly Color Commit = Color.FromArgb(178, 140, 255);
        public static readonly Color Limit = AllScope.Theme.TextFaint;
        public static readonly Color Pressure = AllScope.Theme.Bad;
        public static readonly Color Paging = AllScope.Theme.Warn;
        public static readonly Color Good = AllScope.Theme.Good;
        public static readonly Color Warn = AllScope.Theme.Warn;
        public static readonly Color Bad = AllScope.Theme.Bad;
        public static readonly Color Marker = Color.FromArgb(45, 212, 191);
        public static readonly Color Header = AllScope.Theme.Text;
        public static readonly Color Series = AllScope.Theme.Accent;
        public static readonly Color SeriesFill = AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Accent, 0.22f);
        public static readonly Color Trend = AllScope.Theme.Bad;
        public static readonly Color CaveatBg = AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Warn, 0.14f);
        public static readonly Color CaveatText = AllScope.Theme.Mix(AllScope.Theme.Warn, AllScope.Theme.Text, 0.3f);
        public static readonly Color ErrorBg = AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Bad, 0.15f);
        public static readonly Color InfoBg = AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Accent, 0.12f);
        public static readonly Color HoverBg = AllScope.Theme.A(AllScope.Theme.PanelAlt, 245);
        public static readonly Color GoodBg = AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Good, 0.15f);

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
