using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace AllScope
{
    /// <summary>A colour theme. Everything else (fields, rows, selection, glow) is worked out from these.</summary>
    internal sealed class Palette
    {
        public string Name, Description;
        public Color Bg, Panel, PanelAlt, PanelHover, Border, Text, TextDim, TextFaint, Accent, Good, Warn, Bad;
        public bool Light;

        static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }

        public static readonly List<Palette> All = new List<Palette>
        {
            new Palette
            {
                Name = "Midnight", Description = "The original deep blue-black, with brighter secondary text.",
                Bg = C(8, 11, 17), Panel = C(13, 18, 27), PanelAlt = C(22, 30, 43), PanelHover = C(18, 25, 36), Border = C(34, 45, 62),
                Text = C(233, 239, 246), TextDim = C(160, 172, 190), TextFaint = C(116, 128, 148),
                Accent = C(34, 211, 238), Good = C(61, 220, 151), Warn = C(255, 166, 43), Bad = C(255, 69, 100)
            },
            new Palette
            {
                Name = "Slate", Description = "Softer blue-grey with more contrast between panels and text.",
                Bg = C(23, 27, 34), Panel = C(31, 37, 46), PanelAlt = C(44, 51, 63), PanelHover = C(38, 45, 56), Border = C(58, 67, 82),
                Text = C(240, 243, 247), TextDim = C(184, 193, 206), TextFaint = C(140, 151, 167),
                Accent = C(96, 165, 250), Good = C(74, 222, 128), Warn = C(251, 176, 59), Bad = C(248, 92, 110)
            },
            new Palette
            {
                Name = "Graphite", Description = "Neutral dark grey, no blue tint.",
                Bg = C(17, 17, 19), Panel = C(26, 26, 29), PanelAlt = C(39, 39, 44), PanelHover = C(33, 33, 37), Border = C(56, 56, 63),
                Text = C(242, 242, 244), TextDim = C(184, 184, 192), TextFaint = C(138, 138, 148),
                Accent = C(52, 211, 153), Good = C(110, 231, 183), Warn = C(251, 191, 36), Bad = C(248, 100, 100)
            },
            new Palette
            {
                Name = "OLED Black", Description = "True black background. Easy on OLED screens at night.",
                Bg = C(0, 0, 0), Panel = C(7, 7, 9), PanelAlt = C(22, 22, 26), PanelHover = C(15, 15, 19), Border = C(42, 42, 48),
                Text = C(246, 246, 246), TextDim = C(176, 176, 184), TextFaint = C(128, 128, 136),
                Accent = C(34, 211, 238), Good = C(61, 220, 151), Warn = C(255, 166, 43), Bad = C(255, 69, 100)
            },
            new Palette
            {
                Name = "Synthwave", Description = "Deep purple with neon pink.",
                Bg = C(15, 9, 28), Panel = C(24, 15, 43), PanelAlt = C(40, 27, 69), PanelHover = C(32, 21, 56), Border = C(64, 46, 101),
                Text = C(248, 240, 255), TextDim = C(198, 178, 228), TextFaint = C(150, 128, 186),
                Accent = C(255, 94, 214), Good = C(80, 250, 180), Warn = C(255, 200, 70), Bad = C(255, 85, 110)
            },
            new Palette
            {
                Name = "High contrast", Description = "Pure black and white with strong borders. Easiest to read.",
                Bg = C(0, 0, 0), Panel = C(0, 0, 0), PanelAlt = C(36, 36, 36), PanelHover = C(24, 24, 24), Border = C(160, 160, 160),
                Text = C(255, 255, 255), TextDim = C(238, 238, 238), TextFaint = C(205, 205, 205),
                Accent = C(255, 230, 0), Good = C(0, 255, 140), Warn = C(255, 176, 0), Bad = C(255, 90, 90)
            },
            new Palette
            {
                Name = "Daylight", Description = "A light theme for bright rooms.", Light = true,
                Bg = C(232, 237, 243), Panel = C(255, 255, 255), PanelAlt = C(226, 233, 242), PanelHover = C(241, 245, 250), Border = C(204, 213, 226),
                Text = C(18, 26, 38), TextDim = C(66, 80, 100), TextFaint = C(108, 120, 138),
                Accent = C(0, 126, 196), Good = C(14, 146, 88), Warn = C(196, 106, 0), Bad = C(212, 28, 58)
            },
        };

        public static Palette Find(string name)
        {
            return All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? All[0];
        }

        /// <summary>Accent colours you can pick on top of any theme. "Theme default" keeps the theme's own.</summary>
        public static readonly string[] AccentNames = { "Theme default", "Cyan", "Blue", "Green", "Purple", "Pink", "Orange", "Yellow" };

        public static Color? AccentByName(string name, bool light)
        {
            switch (name)
            {
                case "Cyan": return light ? C(0, 140, 170) : C(34, 211, 238);
                case "Blue": return light ? C(37, 99, 235) : C(96, 165, 250);
                case "Green": return light ? C(5, 150, 105) : C(52, 211, 153);
                case "Purple": return light ? C(124, 58, 237) : C(167, 139, 250);
                case "Pink": return light ? C(219, 39, 119) : C(244, 114, 182);
                case "Orange": return light ? C(234, 88, 12) : C(251, 146, 60);
                case "Yellow": return light ? C(161, 98, 7) : C(250, 204, 21);
                default: return null;
            }
        }

        public static readonly string[] TextSizes = { "Normal", "Large", "Larger", "Largest" };
        public static float TextScaleOf(string size)
        {
            switch (size) { case "Large": return 1.15f; case "Larger": return 1.3f; case "Largest": return 1.5f; default: return 1f; }
        }

        public static readonly string[] Fonts = { "Segoe UI", "Segoe UI Variable", "Verdana", "Tahoma", "Calibri", "Bahnschrift" };
    }
}
