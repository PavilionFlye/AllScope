using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>
    /// Colours the window's own title bar (where minimise and close are) to match the theme. Windows 11 lets an app set
    /// the caption, caption text and border colours exactly; Windows 10 (2004 and later) only offers dark or light. A
    /// window-event hook catches every top-level window AllScope opens (dialogs and message boxes too), so no form needs
    /// to remember to do it.
    /// </summary>
    internal static class TitleBar
    {
        const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19, DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_BORDER_COLOR = 34, DWMWA_CAPTION_COLOR = 35, DWMWA_TEXT_COLOR = 36;
        const uint EVENT_OBJECT_SHOW = 0x8002, WINEVENT_OUTOFCONTEXT = 0;
        const int OBJID_WINDOW = 0, GA_ROOT = 2;
        const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, int flags);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        static WinEventProc _proc;   // kept alive for as long as the hook
        static IntPtr _hook;
        static readonly bool Supported = Environment.OSVersion.Platform == PlatformID.Win32NT && Environment.OSVersion.Version.Major >= 10;
        static int Build { get { try { return Environment.OSVersion.Version.Build; } catch { return 0; } } }

        /// <summary>Starts colouring every window this process shows. Call once, on the UI thread.</summary>
        public static void Install()
        {
            if (!Supported || _hook != IntPtr.Zero) return;
            try
            {
                _proc = (h, ev, hwnd, obj, child, thread, time) =>
                {
                    if (obj == OBJID_WINDOW && hwnd != IntPtr.Zero && GetAncestor(hwnd, GA_ROOT) == hwnd) Apply(hwnd);
                };
                _hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, (uint)Process.GetCurrentProcess().Id, 0, WINEVENT_OUTOFCONTEXT);
            }
            catch (Exception ex) { Log.Write("Title bar hook: " + ex.Message); }
        }

        /// <summary>Recolours every open window (after the theme changes).</summary>
        public static void ApplyAll()
        {
            if (!Supported) return;
            foreach (Form f in Application.OpenForms) { try { if (f.IsHandleCreated) Apply(f.Handle); } catch { } }
        }

        static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        public static void Apply(IntPtr hwnd)
        {
            if (!Supported || hwnd == IntPtr.Zero) return;
            try
            {
                int dark = Theme.IsLight ? 0 : 1;
                // the dark/light switch (Windows 10 2004+ uses 20; 1809-1909 used 19)
                if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4) != 0)
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref dark, 4);
                if (Build >= 22000)
                {
                    // Windows 11: the exact theme colours
                    int cap = ColorRef(Theme.Bg), text = ColorRef(Theme.Text), border = ColorRef(Theme.CardBorder);
                    DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref cap, 4);
                    DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, 4);
                    DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, 4);
                }
                else SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);   // Windows 10 repaints the frame
            }
            catch { }
        }
    }
}
