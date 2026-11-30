using System; using System.Linq; using AllScope;
static class NetScanTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
  static int Main() {
    string arp = "\r\nInterface: 192.168.4.20 --- 0x7\r\n  Internet Address      Physical Address      Type\r\n  192.168.4.1           f8-bb-bf-10-20-30     dynamic\r\n  192.168.4.31          7c-ed-8d-44-55-66     dynamique\r\n  192.168.4.255         ff-ff-ff-ff-ff-ff     static\r\n  224.0.0.22            01-00-5e-00-00-16     static\r\n";
    var a = NetScan.ParseArp(arp);
    Check(a.Count == 2 && a[0].Key == "192.168.4.1" && a[0].Value == "f8-bb-bf-10-20-30", "arp table parsed, broadcast/multicast skipped, any language");
    var oui = NetScan.ParseOui("Registry,Assignment,Organization Name,Organization Address\r\nMA-L,F8BBBF,\"eero inc.\",\"660 3rd St San Francisco CA US 94107 \"\r\nMA-L,7CED8D,Microsoft,\"One Microsoft Way Redmond WA US 98052 \"\r\nMA-L,002272,\"American Micro-Fuel Device Corp.\",x\r\nMA-L,5C497D,\"Samsung Electronics Co.,Ltd\",\"x\"\r\n");
    Check(oui["F8BBBF"] == "eero" && oui["7CED8D"] == "Microsoft", "IEEE list parsed, quotes handled");
    Check(oui["5C497D"] == "Samsung Electronics", "company suffixes tidied: " + oui["5C497D"]);
    Check(new NetDevice { Mac = "2a-11-22-33-44-55" }.RandomMac && !new NetDevice { Mac = "f8-bb-bf-10-20-30" }.RandomMac, "private (random) Wi-Fi address recognised");
    var d = new NetDevice { Ip = "192.168.4.66", Mac = "2a-11", Name = null, Vendor = "X", FirstSeen = DateTime.Now.AddDays(-1), LastSeen = DateTime.Now };
    var b = NetDevice.Parse(d.Line());
    Check(b != null && b.Ip == d.Ip && b.Vendor == "X" && b.Name == null && Math.Abs((b.FirstSeen - d.FirstSeen).TotalSeconds) < 1, "devices round-trip through the file");
    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}
