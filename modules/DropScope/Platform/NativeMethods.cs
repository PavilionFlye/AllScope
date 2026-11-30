using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace DropScope.Platform
{
    internal static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

        [DllImport("iphlpapi.dll")]
        private static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);

        [DllImport("iphlpapi.dll")]
        private static extern int GetIpNetTable(IntPtr pIpNetTable, ref int pdwSize, bool bOrder);

        private static ulong U(FILETIME f) { return ((ulong)(uint)f.dwHighDateTime << 32) | (uint)f.dwLowDateTime; }

        private static ulong _lastIdle, _lastTotal;

        /// <summary>System-wide CPU % since the previous call (NaN on first call / failure).</summary>
        public static float CpuPercent()
        {
            try
            {
                FILETIME idle, kernel, user;
                if (!GetSystemTimes(out idle, out kernel, out user)) return float.NaN;
                ulong i = U(idle), total = U(kernel) + U(user); // kernel time includes idle
                if (_lastTotal == 0) { _lastIdle = i; _lastTotal = total; return float.NaN; }
                ulong dTotal = total - _lastTotal, dIdle = i - _lastIdle;
                _lastIdle = i; _lastTotal = total;
                if (dTotal == 0) return float.NaN;
                return (float)Math.Max(0, Math.Min(100, 100.0 * (dTotal - dIdle) / dTotal));
            }
            catch { return float.NaN; }
        }

        /// <summary>Interface index Windows would use to reach the given IPv4 address (i.e. the default route's adapter).</summary>
        public static int BestInterfaceIndex(IPAddress dest)
        {
            try
            {
                uint idx;
                uint addr = BitConverter.ToUInt32(dest.GetAddressBytes(), 0);
                return GetBestInterface(addr, out idx) == 0 ? (int)idx : -1;
            }
            catch { return -1; }
        }

        public sealed class ArpEntry
        {
            public IPAddress Address;
            public string Mac = "";
            public int IfIndex;
            public int Type; // 3 = dynamic, 4 = static
        }

        public static List<ArpEntry> ArpTable()
        {
            var list = new List<ArpEntry>();
            int size = 0;
            GetIpNetTable(IntPtr.Zero, ref size, true);
            if (size <= 0) return list;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetIpNetTable(buf, ref size, true) != 0) return list;
                int count = Marshal.ReadInt32(buf);
                IntPtr row = buf + 4;
                const int rowSize = 24; // DWORD index, DWORD physLen, BYTE[8] phys, DWORD addr, DWORD type
                for (int i = 0; i < count; i++, row += rowSize)
                {
                    int ifIndex = Marshal.ReadInt32(row, 0);
                    int len = Marshal.ReadInt32(row, 4);
                    var mac = new byte[Math.Max(0, Math.Min(8, len))];
                    for (int b = 0; b < mac.Length; b++) mac[b] = Marshal.ReadByte(row, 8 + b);
                    uint addr = (uint)Marshal.ReadInt32(row, 16);
                    int type = Marshal.ReadInt32(row, 20);
                    if (mac.Length < 6 || type == 2) continue; // invalid
                    list.Add(new ArpEntry
                    {
                        Address = new IPAddress(BitConverter.GetBytes(addr)),
                        Mac = BitConverter.ToString(mac, 0, 6),
                        IfIndex = ifIndex,
                        Type = type
                    });
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return list;
        }
    }
}
