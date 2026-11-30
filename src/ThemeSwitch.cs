using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace AllScope
{
    // Switching the colour theme (or accent) while AllScope runs. Almost everything is drawn by AllScope itself and
    // reads Theme's colours as it paints, so most of the work is just a repaint. What remembers a colour from when
    // it was built (a panel's background, a button's highlight colour, a tag colour) is found by walking every
    // control and swapping each old theme colour for the new one. Text size and font still restart AllScope,
    // because every row height and button size was worked out from them; it picks up where it left off.
    internal sealed partial class MainForm
    {
        static readonly FieldInfo[] ThemeColorFields = typeof(Theme).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(Color)).ToArray();

        static Dictionary<string, Color> ThemeColors()
        {
            return ThemeColorFields.ToDictionary(f => f.Name, f => (Color)f.GetValue(null));
        }

        void ApplyThemeLive(string themeName, string accent, bool reducedMotion)
        {
            var before = ThemeColors();
            var catBefore = Categories.All.Select(c => c.Color).ToArray();
            Theme.ReducedMotion = reducedMotion;
            Theme.ApplyPalette(Palette.Find(themeName), accent);
            Categories.Tint(Theme.IsLight);
            var after = ThemeColors();

            // old colour -> new colour (the first name wins when two theme colours happened to be the same)
            var map = new Dictionary<int, Color>();
            foreach (var kv in before)
            {
                int key = kv.Value.ToArgb();
                if (!map.ContainsKey(key)) map[key] = after[kv.Key];
            }
            for (int i = 0; i < catBefore.Length; i++)
            {
                int key = catBefore[i].ToArgb();
                if (!map.ContainsKey(key)) map[key] = Categories.All[i].Color;
            }

            SuspendLayout();
            try
            {
                Recolor(this, map, new HashSet<object>(ReferenceEqualityComparer.Instance));
                foreach (var menu in new[] { _optionsMenu, _appMenu, _trayMenu }) if (menu != null) RecolorMenu(menu, map);
                BackColor = Theme.Bg;
                _globe.ThemeChanged();
                DarkUi.RethemeScrollbars(this);
            }
            finally { ResumeLayout(true); }
            Invalidate(true);
            TitleBar.ApplyAll();
            RefreshViews();
            SwitchTab();   // rebuilds the open tab's lists with the new colours
            Log.Write("Theme switched to " + themeName + (accent != null ? " / " + accent : ""));
        }

        static Color Swap(Color c, Dictionary<int, Color> map)
        {
            if (c.IsEmpty) return c;
            Color n;
            if (map.TryGetValue(Color.FromArgb(255, c).ToArgb(), out n)) return c.A == 255 ? n : Color.FromArgb(c.A, n);
            return c;
        }

        /// <summary>Swaps theme colours in a control, every colour it keeps in its own fields, and its children.</summary>
        static void Recolor(Control c, Dictionary<int, Color> map, HashSet<object> seen)
        {
            if (c == null || !seen.Add(c)) return;
            try { var bc = Swap(c.BackColor, map); if (bc != c.BackColor) c.BackColor = bc; }
            catch { }   // some controls refuse transparent backgrounds
            try { var fc = Swap(c.ForeColor, map); if (fc != c.ForeColor) c.ForeColor = fc; } catch { }
            RecolorFields(c, map);
            var grid = c as DataGridView;
            if (grid != null)
            {
                // the grid's own styles, then any colours set on columns, rows or cells (coloured target names)
                DarkUi.StyleGrid(grid);
                foreach (DataGridViewColumn col in grid.Columns) if (col.HasDefaultCellStyle) RecolorStyle(col.DefaultCellStyle, map);
                foreach (DataGridViewRow row in grid.Rows)
                {
                    if (row.HasDefaultCellStyle) RecolorStyle(row.DefaultCellStyle, map);
                    foreach (DataGridViewCell cell in row.Cells) if (cell.HasStyle) RecolorStyle(cell.Style, map);
                }
            }
            if (c.ContextMenuStrip != null) RecolorMenu(c.ContextMenuStrip, map);
            foreach (Control child in c.Controls) Recolor(child, map, seen);
        }

        /// <summary>Colour fields declared by AllScope's own control classes (not WinForms' internals).</summary>
        static void RecolorFields(object o, Dictionary<int, Color> map)
        {
            for (var t = o.GetType(); t != null && t.Assembly == typeof(MainForm).Assembly; t = t.BaseType)
            {
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    try
                    {
                        if (f.FieldType == typeof(Color))
                        {
                            var v = (Color)f.GetValue(o);
                            var n = Swap(v, map);
                            if (n != v && !f.IsInitOnly) f.SetValue(o, n);
                        }
                        else if (f.FieldType == typeof(Color[]))
                        {
                            var arr = f.GetValue(o) as Color[];
                            if (arr != null) for (int i = 0; i < arr.Length; i++) arr[i] = Swap(arr[i], map);
                        }
                    }
                    catch { }
                }
            }
        }

        static void RecolorStyle(DataGridViewCellStyle st, Dictionary<int, Color> map)
        {
            st.BackColor = Swap(st.BackColor, map); st.ForeColor = Swap(st.ForeColor, map);
            st.SelectionBackColor = Swap(st.SelectionBackColor, map); st.SelectionForeColor = Swap(st.SelectionForeColor, map);
        }

        static void RecolorMenu(ToolStrip menu, Dictionary<int, Color> map)
        {
            try
            {
                menu.BackColor = Swap(menu.BackColor, map);
                menu.ForeColor = Swap(menu.ForeColor, map);
                foreach (ToolStripItem it in menu.Items)
                {
                    it.ForeColor = Swap(it.ForeColor, map);
                    var mi = it as ToolStripMenuItem;
                    if (mi != null && mi.HasDropDownItems) RecolorMenu(mi.DropDown, map);
                }
            }
            catch { }
        }

        sealed class ReferenceEqualityComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();
            public new bool Equals(object a, object b) { return ReferenceEquals(a, b); }
            public int GetHashCode(object o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }
        }
    }
}
