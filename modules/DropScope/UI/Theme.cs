using System.Drawing;
using DropScope.Core;

namespace DropScope.UI
{
    /// <summary>DropScope's colors, remapped to AllScope's dark palette for the Connection tab.</summary>
    internal static class Theme
    {
        public static readonly Color Bg = AllScope.Theme.Panel;
        public static readonly Color LaneAlt = AllScope.Theme.RowAlt;
        public static readonly Color Grid = AllScope.Theme.Border;
        public static readonly Color Text = AllScope.Theme.Text;
        public static readonly Color Muted = AllScope.Theme.TextDim;
        public static readonly Color Accent = AllScope.Theme.Accent;
        public static readonly Color Line = AllScope.Theme.Accent;
        public static readonly Color Range = AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Accent, 0.32f);
        public static readonly Color Loss = AllScope.Theme.Bad;
        public static readonly Color Spike = AllScope.Theme.Warn;
        public static readonly Color Ignored = AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.TextFaint, 0.5f);
        public static readonly Color IgnoredLoss = AllScope.Theme.Mix(AllScope.Theme.Panel, AllScope.Theme.Bad, 0.38f);
        public static readonly Color Good = AllScope.Theme.Good;
        public static readonly Color Warn = AllScope.Theme.Warn;
        public static readonly Color Bad = AllScope.Theme.Bad;
        public static readonly Color LinkUp = AllScope.Theme.Good;
        public static readonly Color LinkSlow = Color.FromArgb(178, 120, 255);
        public static readonly Color Missing = Color.FromArgb(96, 106, 122);
        public static readonly Color Rx = Color.FromArgb(45, 212, 191);
        public static readonly Color Tx = Color.FromArgb(251, 146, 60);
        public static readonly Color Cpu = Color.FromArgb(167, 139, 250);
        public static readonly Color Marker = Color.FromArgb(96, 165, 250);
        public static readonly Color Header = AllScope.Theme.Text;
        public static readonly Color HoverBg = AllScope.Theme.A(AllScope.Theme.PanelAlt, 245);

        public static Color Layer(FaultLayer l)
        {
            switch (l)
            {
                case FaultLayer.LocalStall: return Color.FromArgb(167, 139, 250);
                case FaultLayer.LinkDown: return Color.FromArgb(255, 59, 92);
                case FaultLayer.PcSegment: return Color.FromArgb(248, 113, 113);
                case FaultLayer.GatewaySegment: return Color.FromArgb(251, 146, 60);
                case FaultLayer.IspSegment: return Color.FromArgb(250, 204, 21);
                case FaultLayer.Upstream: return Color.FromArgb(244, 114, 182);
                case FaultLayer.DnsOnly: return Color.FromArgb(34, 211, 238);
                default: return Color.FromArgb(140, 153, 172);
            }
        }

        public static Color Role(TargetRole r)
        {
            switch (r)
            {
                case TargetRole.Loopback: return Color.FromArgb(75, 85, 99);
                case TargetRole.MeshNode: return Color.FromArgb(13, 148, 136);
                case TargetRole.Gateway: return Color.FromArgb(234, 88, 12);
                case TargetRole.LanDevice: return Color.FromArgb(71, 85, 105);
                case TargetRole.IspHop: return Color.FromArgb(202, 138, 4);
                case TargetRole.Service: return Color.FromArgb(168, 85, 247);
                default: return Color.FromArgb(99, 102, 241);
            }
        }

        public static string RoleName(TargetRole r)
        {
            switch (r)
            {
                case TargetRole.Loopback: return "THIS PC";
                case TargetRole.MeshNode: return "FIRST HOP";
                case TargetRole.Gateway: return "ROUTER";
                case TargetRole.LanDevice: return "LAN DEVICE";
                case TargetRole.IspHop: return "ISP";
                case TargetRole.Service: return "SERVICE";
                default: return "INTERNET";
            }
        }
    }
}
