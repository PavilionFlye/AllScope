using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace MemScope.Platform
{
    internal static class MemNative
    {
        // ---------------- system memory
        [StructLayout(LayoutKind.Sequential)]
        public struct PERFORMANCE_INFORMATION
        {
            public uint cb;
            public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
            public uint HandleCount, ProcessCount, ThreadCount;
        }

        [DllImport("psapi.dll", SetLastError = true)]
        public static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pi, int cb);

        // ---------------- PDH (English counter names work on any Windows language)
        [StructLayout(LayoutKind.Explicit)]
        public struct PDH_FMT_COUNTERVALUE { [FieldOffset(0)] public uint CStatus; [FieldOffset(8)] public double doubleValue; }
        public const uint PDH_FMT_DOUBLE = 0x00000200;
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern uint PdhOpenQuery(string dataSource, IntPtr userData, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);
        [DllImport("pdh.dll")] public static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] public static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PDH_FMT_COUNTERVALUE value);
        [DllImport("pdh.dll")] public static extern uint PdhCloseQuery(IntPtr query);

        // ---------------- processes
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, PROCESS_SET_QUOTA = 0x0100;
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] public static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr h, uint flags);
        [DllImport("psapi.dll")] public static extern bool EmptyWorkingSet(IntPtr h);

        // ---------------- windows / user activity
        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO lii);

        // ---------------- kernel pool tags
        [DllImport("ntdll.dll")] public static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);
        public const int SystemPoolTagInformation = 22;

        public static HashSet<int> VisibleWindowPids()
        {
            var set = new HashSet<int>();
            EnumWindows((h, l) =>
            {
                if (IsWindowVisible(h) && GetWindow(h, 4 /*GW_OWNER*/) == IntPtr.Zero && GetWindowTextLength(h) > 0)
                {
                    int pid; GetWindowThreadProcessId(h, out pid);
                    set.Add(pid);
                }
                return true;
            }, IntPtr.Zero);
            return set;
        }

        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        public const uint WM_CLOSE = 0x0010;

        /// <summary>Clicks X on every visible top-level window of these processes (same as the taskbar's "Close window"). Returns how many.</summary>
        public static int CloseWindowsOf(HashSet<int> pids)
        {
            var list = new List<IntPtr>();
            EnumWindows((h, l) =>
            {
                if (IsWindowVisible(h) && GetWindow(h, 4) == IntPtr.Zero && GetWindowTextLength(h) > 0)
                {
                    int pid; GetWindowThreadProcessId(h, out pid);
                    if (pids.Contains(pid)) list.Add(h);
                }
                return true;
            }, IntPtr.Zero);
            foreach (var h in list) PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            return list.Count;
        }

        public static int ForegroundPid()
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return 0;
            int pid; GetWindowThreadProcessId(h, out pid);
            return pid;
        }

        public static int UserIdleSeconds()
        {
            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            if (!GetLastInputInfo(ref lii)) return 0;
            return (int)(((uint)Environment.TickCount - lii.dwTime) / 1000);
        }

        /// <summary>Pool usage per 4-char tag. Returns null if not permitted (usually needs administrator).</summary>
        public static List<Tuple<string, long, long>> PoolTags()
        {
            int size = 1 << 20;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    int ret;
                    int st = NtQuerySystemInformation(SystemPoolTagInformation, buf, size, out ret);
                    if (st == unchecked((int)0xC0000004)) { size = Math.Max(size * 2, ret + 65536); continue; } // STATUS_INFO_LENGTH_MISMATCH
                    if (st != 0) return null;
                    int count = Marshal.ReadInt32(buf);
                    var res = new List<Tuple<string, long, long>>(count);
                    // SYSTEM_POOLTAG (x64): Tag[4], PagedAllocs, PagedFrees, (pad), SIZE_T PagedUsed, NonPagedAllocs, NonPagedFrees, SIZE_T NonPagedUsed = 40 bytes
                    bool x64 = IntPtr.Size == 8;
                    int rowSize = x64 ? 40 : 28, offPaged = x64 ? 16 : 12, offNonPaged = x64 ? 32 : 24;
                    IntPtr row = buf + (x64 ? 8 : 4);
                    for (int i = 0; i < count; i++, row += rowSize)
                    {
                        var tb = new byte[4];
                        Marshal.Copy(row, tb, 0, 4);
                        string tag = Encoding.ASCII.GetString(tb).Replace('\0', ' ');
                        long paged = x64 ? Marshal.ReadInt64(row, offPaged) : Marshal.ReadInt32(row, offPaged);
                        long nonpaged = x64 ? Marshal.ReadInt64(row, offNonPaged) : Marshal.ReadInt32(row, offNonPaged);
                        res.Add(Tuple.Create(tag, paged, nonpaged));
                    }
                    return res;
                }
                catch { return null; }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return null;
        }

        // ---------------- services (which pid hosts which service)
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr OpenSCManager(string machine, string db, uint access);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool EnumServicesStatusEx(IntPtr scm, int infoLevel, uint serviceType, uint serviceState, IntPtr buffer, int bufSize, out int bytesNeeded, out int servicesReturned, ref int resumeHandle, string group);
        [DllImport("advapi32.dll")] public static extern bool CloseServiceHandle(IntPtr h);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr lParam);

        /// <summary>pid -> list of running service short names (Win32 services only).</summary>
        public static Dictionary<int, List<string>> ServicesByPid()
        {
            var map = new Dictionary<int, List<string>>();
            IntPtr scm = OpenSCManager(null, null, 0x0004 /*SC_MANAGER_ENUMERATE_SERVICE*/);
            if (scm == IntPtr.Zero) return map;
            IntPtr buf = IntPtr.Zero;
            try
            {
                int needed, count, resume = 0;
                EnumServicesStatusEx(scm, 0, 0x30 /*SERVICE_WIN32*/, 1 /*ACTIVE*/, IntPtr.Zero, 0, out needed, out count, ref resume, null);
                if (needed <= 0) return map;
                int size = needed + 4096;
                buf = Marshal.AllocHGlobal(size);
                resume = 0;
                if (!EnumServicesStatusEx(scm, 0, 0x30, 1, buf, size, out needed, out count, ref resume, null)) return map;
                // ENUM_SERVICE_STATUS_PROCESS: LPWSTR name, LPWSTR display, SERVICE_STATUS_PROCESS (9 DWORDs)
                int ptr = IntPtr.Size, rowSize = ptr * 2 + 36;
                if (rowSize % ptr != 0) rowSize += ptr - rowSize % ptr;
                for (int i = 0; i < count; i++)
                {
                    IntPtr row = buf + i * rowSize;
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(row));
                    int pid = Marshal.ReadInt32(row, ptr * 2 + 28);
                    if (pid == 0 || string.IsNullOrEmpty(name)) continue;
                    List<string> l;
                    if (!map.TryGetValue(pid, out l)) map[pid] = l = new List<string>();
                    l.Add(name);
                }
            }
            catch { }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); CloseServiceHandle(scm); }
            return map;
        }

        /// <summary>Foreground pid; for UWP apps hosted in ApplicationFrameHost, the real app's pid.</summary>
        public static int ForegroundAppPid(Func<int, string> nameOf)
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return 0;
            int pid; GetWindowThreadProcessId(h, out pid);
            string n = nameOf(pid);
            if (!string.Equals(n, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return pid;
            int child = 0;
            EnumChildWindows(h, (c, l) =>
            {
                int cp; GetWindowThreadProcessId(c, out cp);
                if (cp != pid && cp != 0) { child = cp; return false; }
                return true;
            }, IntPtr.Zero);
            return child != 0 ? child : pid;
        }
    }
}
