using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AllScope
{
    /// <summary>Allocation-free IP address key. IPv4 is stored as the 4 raw network-order bytes in Lo.</summary>
    internal struct NetAddr : IEquatable<NetAddr>
    {
        public readonly ulong Hi;
        public readonly ulong Lo;
        public readonly bool V6;

        public NetAddr(ulong hi, ulong lo, bool v6) { Hi = hi; Lo = lo; V6 = v6; }

        public static unsafe NetAddr FromV4(byte* p) { return new NetAddr(0, *(uint*)p, false); }

        public static unsafe NetAddr FromV6(byte* p)
        {
            ulong hi = *(ulong*)p;
            ulong lo = *(ulong*)(p + 8);
            // ::ffff:a.b.c.d (IPv4-mapped) -> plain IPv4
            if (hi == 0 && (lo & 0xFFFFFFFFUL) == 0xFFFF0000UL) return new NetAddr(0, lo >> 32, false);
            return new NetAddr(hi, lo, true);
        }

        public static unsafe NetAddr FromBytes(byte[] b)
        {
            if (b == null) return default(NetAddr);
            fixed (byte* p = b)
            {
                if (b.Length == 4) return FromV4(p);
                if (b.Length == 16) return FromV6(p);
            }
            return default(NetAddr);
        }

        public static NetAddr FromIP(IPAddress ip)
        {
            if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            return FromBytes(ip.GetAddressBytes());
        }

        public IPAddress ToIP()
        {
            if (!V6) return new IPAddress(BitConverter.GetBytes((uint)Lo));
            var b = new byte[16];
            Array.Copy(BitConverter.GetBytes(Hi), 0, b, 0, 8);
            Array.Copy(BitConverter.GetBytes(Lo), 0, b, 8, 8);
            return new IPAddress(b);
        }

        public byte[] GetBytes()
        {
            if (!V6) return BitConverter.GetBytes((uint)Lo);
            var b = new byte[16];
            Array.Copy(BitConverter.GetBytes(Hi), 0, b, 0, 8);
            Array.Copy(BitConverter.GetBytes(Lo), 0, b, 8, 8);
            return b;
        }

        /// <summary>Private, loopback, link-local, CGNAT/VPN (100.64/10), multicast and similar non-internet addresses.</summary>
        public bool IsLocal
        {
            get
            {
                if (!V6)
                {
                    byte b0 = (byte)Lo, b1 = (byte)(Lo >> 8);
                    if (Lo == 0) return true;
                    if (b0 == 10 || b0 == 127 || b0 == 0) return true;
                    if (b0 == 169 && b1 == 254) return true;
                    if (b0 == 172 && (b1 & 0xF0) == 16) return true;
                    if (b0 == 192 && b1 == 168) return true;
                    if (b0 == 100 && (b1 & 0xC0) == 64) return true;
                    if (b0 >= 224) return true;
                    return false;
                }
                byte h0 = (byte)Hi, h1 = (byte)(Hi >> 8);
                if (Hi == 0 && (Lo == 0 || Lo == 0x0100000000000000UL)) return true; // :: and ::1
                if (h0 == 0xFE && (h1 & 0xC0) == 0x80) return true;   // fe80::/10
                if ((h0 & 0xFE) == 0xFC) return true;                // fc00::/7
                if (h0 == 0xFF) return true;                         // multicast
                return false;
            }
        }

        public bool IsEmpty { get { return Hi == 0 && Lo == 0 && !V6; } }

        public bool Equals(NetAddr o) { return Hi == o.Hi && Lo == o.Lo && V6 == o.V6; }
        public override bool Equals(object obj) { return obj is NetAddr && Equals((NetAddr)obj); }
        public override int GetHashCode()
        {
            unchecked
            {
                ulong x = Hi * 0x9E3779B97F4A7C15UL ^ Lo;
                return (int)(x ^ (x >> 32)) ^ (V6 ? 0x5bd1e995 : 0);
            }
        }
        public override string ToString() { return ToIP().ToString(); }

        /// <summary>All unicast addresses assigned to this PC.</summary>
        public static HashSet<NetAddr> LocalMachineAddresses()
        {
            var set = new HashSet<NetAddr>();
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try
                    {
                        foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                            set.Add(FromIP(ua.Address));
                    }
                    catch { }
                }
            }
            catch { }
            return set;
        }
    }

    internal struct PidAddr : IEquatable<PidAddr>
    {
        public readonly int Pid;
        public readonly NetAddr Addr;
        public PidAddr(int pid, NetAddr a) { Pid = pid; Addr = a; }
        public bool Equals(PidAddr o) { return Pid == o.Pid && Addr.Equals(o.Addr); }
        public override bool Equals(object obj) { return obj is PidAddr && Equals((PidAddr)obj); }
        public override int GetHashCode() { return Addr.GetHashCode() * 31 + Pid; }
    }
}
