using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace AllScope
{
    /// <summary>
    /// The fonts that ship inside AllScope.exe (SIL Open Font License; see res/fonts/LICENSES.txt), for headings and
    /// numbers. They're written to AllScope's data folder once and loaded privately: only AllScope sees them, nothing is
    /// installed into Windows.
    /// </summary>
    internal static class BundledFonts
    {
        public static readonly string[] Names = { "Inter", "Outfit", "Space Grotesk", "Exo 2", "Rajdhani" };
        static readonly Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Inter", "inter" }, { "Outfit", "outfit" }, { "Space Grotesk", "space-grotesk" }, { "Exo 2", "exo-2" }, { "Rajdhani", "rajdhani" },
        };

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int AddFontResourceEx(string file, uint flags, IntPtr reserved);
        const uint FR_PRIVATE = 0x10;

        static PrivateFontCollection _pfc;
        static readonly Dictionary<string, FontFamily> _families = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);
        static bool _loaded;

        /// <summary>Loads them (once). Safe to call early; any failure just leaves the Windows fonts in use.</summary>
        public static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                string dir = Path.Combine(AppPaths.DataDir, "fonts");
                try { Directory.CreateDirectory(dir); } catch { dir = Path.Combine(Path.GetTempPath(), "AllScope-fonts"); Directory.CreateDirectory(dir); }
                _pfc = new PrivateFontCollection();
                var asm = Assembly.GetExecutingAssembly();
                bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
                foreach (var kv in Files)
                    foreach (var w in new[] { 400, 600, 700 })
                    {
                        string res = "AllScope.fonts." + kv.Value + "-" + w + ".ttf";
                        string path = Path.Combine(dir, kv.Value + "-" + w + ".ttf");
                        using (var s = asm.GetManifestResourceStream(res))
                        {
                            if (s == null) continue;
                            if (!File.Exists(path) || new FileInfo(path).Length != s.Length)
                                using (var f = File.Create(path)) s.CopyTo(f);
                        }
                        _pfc.AddFontFile(path);                              // for the custom-drawn parts (GDI+)
                        if (windows) AddFontResourceEx(path, FR_PRIVATE, IntPtr.Zero);   // and for ordinary labels and buttons (GDI)
                    }
                // only keep a family that really draws (a font that throws, or draws empty boxes, falls back to Windows' own)
                using (var bmp = new Bitmap(16, 16))
                using (var g = Graphics.FromImage(bmp))
                    foreach (var f in _pfc.Families)
                    {
                        try
                        {
                            var style = f.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold;
                            using (var font = new Font(f, 12f, style, GraphicsUnit.Point))
                            {
                                if (font.GetHeight(g) <= 0) continue;
                                float wide = g.MeasureString("WWWWWWWW", font).Width, narrow = g.MeasureString("iiiiiiii", font).Width;
                                if (wide <= narrow * 1.3f) { Log.Write("Bundled font " + f.Name + " doesn't draw here; using the Windows font"); continue; }
                            }
                            _families[f.Name] = f;
                        }
                        catch (Exception ex) { Log.Write("Bundled font " + f.Name + ": " + ex.Message); }
                    }
            }
            catch (Exception ex) { Log.Write("Bundled fonts: " + ex.Message); }
        }

        /// <summary>A bundled family by name ("Inter", "Inter SemiBold"), or null.</summary>
        public static FontFamily Find(string name)
        {
            FontFamily f;
            return name != null && _families.TryGetValue(name, out f) ? f : null;
        }

        public static bool Has(string name) { return Find(name) != null; }
    }
}
