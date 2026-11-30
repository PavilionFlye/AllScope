using System; using System.Collections.Generic; using System.Linq; using AllScope;
static class FileWatchTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
  static int Main() {
    var t = new List<WatchTarget> {
      new WatchTarget { Key = "chrome:Default:pw", App = "Chrome", What = "saved passwords", Path = @"C:\Users\A\AppData\Local\Google\Chrome\User Data\Default\Login Data", Expected = new[] { "chrome", "elevation_service" } },
      new WatchTarget { Key = "chrome:key", App = "Chrome", What = "key", Path = @"C:\Users\A\AppData\Local\Google\Chrome\User Data\Local State", Expected = new[] { "chrome" } },
      new WatchTarget { Key = "discord:token", App = "Discord", What = "login token", Folder = true, Path = @"C:\Users\A\AppData\Roaming\discord\Local Storage\leveldb", Expected = new[] { "discord" } },
    };
    Check(FileWatch.Match(t, @"C:\Users\A\AppData\Local\Google\Chrome\User Data\Default\Login Data") == t[0], "exact file matches");
    Check(FileWatch.Match(t, @"c:\users\a\appdata\local\google\chrome\user data\default\login data") == t[0], "case-insensitive");
    Check(FileWatch.Match(t, @"\Device\HarddiskVolume3\Users\A\AppData\Local\Google\Chrome\User Data\Default\Login Data") == t[0], "NT device path matches");
    Check(FileWatch.Match(t, @"C:\Users\A\AppData\Local\Google\Chrome\User Data\Default\Login Data-journal") == null, "journal file isn't the watched file");
    Check(FileWatch.Match(t, @"C:\Users\A\AppData\Local\Google\Chrome\User Data\Local State~RF1234.TMP") == t[1], "Local State temp copy counts");
    Check(FileWatch.Match(t, @"C:\Users\A\AppData\Roaming\discord\Local Storage\leveldb\000005.ldb") == t[2], "file inside a watched folder matches");
    Check(FileWatch.Match(t, @"C:\Users\A\AppData\Roaming\discord\Local Storage\leveldbX\1.ldb") == null, "sibling folder with same prefix doesn't match");
    var trusted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    Check(!FileWatch.Unexpected(t[0], @"C:\Program Files\Google\Chrome\Application\chrome.exe", trusted), "owner is expected");
    Check(!FileWatch.Unexpected(t[0], @"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\MsMpEng.exe", trusted), "Defender is fine");
    Check(FileWatch.Unexpected(t[0], @"C:\Users\A\AppData\Local\Temp\x\launcher.exe", trusted), "random exe from Temp is unexpected");
    Check(FileWatch.Unexpected(t[0], @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", trusted), "PowerShell is unexpected even from System32");
    Check(!FileWatch.Unexpected(t[0], @"C:\Windows\System32\dllhost.exe", trusted), "other System32 programs are fine");
    Check(FileWatch.Unexpected(t[2], @"C:\Program Files\Google\Chrome\Application\chrome.exe", trusted), "Chrome reading Discord's token is unexpected");
    trusted.Add("chrome:Default:pw|bitwarden");
    Check(!FileWatch.Unexpected(t[0], @"C:\Program Files\Bitwarden\Bitwarden.exe", trusted), "trusted for this file");
    Check(FileWatch.Unexpected(t[1], @"C:\Program Files\Bitwarden\Bitwarden.exe", trusted), "...but not for another file");
    trusted.Add("chrome:*|bitwarden");
    Check(!FileWatch.Unexpected(t[1], @"C:\Program Files\Bitwarden\Bitwarden.exe", trusted), "trusted for all of Chrome's files");
    trusted.Add("*|backup");
    Check(!FileWatch.Unexpected(t[2], @"C:\Tools\backup.exe", trusted), "trusted everywhere");
    string csv = "Machine Name,Policy Target,Subcategory,Subcategory GUID,Inclusion Setting,Exclusion Setting\r\nPC,System,File System,{0CCE921D-69AE-11D9-BED3-505054503030},No Auditing,\r\n";
    Check(FileWatch.ParseAuditCsv(csv) == "No Auditing", "audit policy CSV parsed");
    var a = new WatchAlert { When = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Local), Last = new DateTime(2026, 11, 28, 10, 5, 0, DateTimeKind.Local), Count = 3, Pid = 42, Exe = @"C:\x\y.exe", TargetKey = "k", App = "Chrome", What = "saved passwords", File = @"C:\f" };
    var b = WatchAlert.Parse(a.Line());
    Check(b != null && b.Count == 3 && b.Pid == 42 && b.When == a.When && b.Last == a.Last && b.Exe == a.Exe && b.What == a.What, "alerts round-trip through the file");
    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}
