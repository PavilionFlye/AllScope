using System; using System.Collections.Generic; using System.Linq; using AllScope;
static class DriverHealthTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
  static DriverPackage P(string inf, string orig, string prov, string ver, bool used) { return new DriverPackage { Inf = inf, Original = @"C:\Windows\System32\DriverStore\FileRepository\" + orig + @"_amd64_" + inf + @"\" + orig, Provider = prov, Version = ver, InUse = used, Bytes = 100 }; }
  static int Main() {
    var all = new List<DriverPackage> {
      P("oem41.inf", "nv_dispi.inf", "NVIDIA", "32.0.15.6094", true),
      P("oem33.inf", "nv_dispi.inf", "NVIDIA", "32.0.15.5612", false),
      P("oem27.inf", "nv_dispi.inf", "NVIDIA", "31.0.15.3623", false),
      P("oem50.inf", "nv_dispi.inf", "NVIDIA", "32.0.15.7000", false),   // newer than the one in use (staged): keep
      P("oem12.inf", "headset.inf", "Logitech", "1.0.0.1", false),      // nothing uses any version: unplugged device, keep
      P("oem13.inf", "headset.inf", "Logitech", "1.0.0.0", false),
      P("oem60.inf", "rt640x64.inf", "Realtek", "10.50.0.0", false),
      P("oem61.inf", "rt640x64.inf", "Realtek", "10.68.0.0", true),
      P("oem70.inf", "rt640x64.inf", "SomeoneElse", "9.0.0.0", false), // same file, other maker: keep
    };
    var old = DriverHealth.Superseded(all).Select(p => p.Inf).OrderBy(x => x).ToList();
    Check(string.Join(",", old) == "oem27.inf,oem33.inf,oem60.inf", "only older copies of in-use drivers: " + string.Join(",", old));
    var parsed = DriverHealth.ParsePackages("{\"Driver\":\"oem1.inf\",\"OriginalFileName\":\"C:\\\\x\\\\a.inf\",\"ProviderName\":\"Intel\",\"ClassName\":\"Net\",\"Version\":\"1.2.3.4\",\"Date\":\"2024-05-06\"}");
    Check(parsed.Count == 1 && parsed[0].Inf == "oem1.inf" && parsed[0].Date == new DateTime(2024, 5, 6), "single-object JSON from PowerShell parsed");
    Check(DriverHealth.ParsePackages("[{\"Driver\":\"oem1.inf\"},{\"Driver\":\"oem2.inf\"}]").Count == 2, "array JSON parsed");
    Check(AdapterHealth.IsOn("*EEE", "1") && !AdapterHealth.IsOn("*EEE", "0"), "EEE on/off");
    Check(AdapterHealth.IsOn("AllowComputerToTurnOffDevice", "Enabled") && !AdapterHealth.IsOn("AllowComputerToTurnOffDevice", "Disabled") && !AdapterHealth.IsOn("AllowComputerToTurnOffDevice", "Unsupported"), "power management on/off");
    var ap = AdapterHealth.Parse("[{\"Adapter\":\"Ethernet\",\"Description\":\"Intel I225-V\",\"Keyword\":\"EEELinkAdvertisement\",\"Display\":\"\",\"Value\":\"1\"}]");
    Check(ap.Count == 1 && ap[0].On && ap[0].Display == "Energy Efficient Ethernet", "adapter setting parsed, friendly name filled in");
    Check(AdapterHealth.Parse("[]").Count == 0, "no adapters -> empty");
    string script = AdapterHealth.Script(ap, false, s => "'" + s + "'");
    Check(script.Contains("-RegistryKeyword 'EEELinkAdvertisement' -RegistryValue '0'"), "switch-off script sets 0");
    Check(AdapterHealth.Script(ap, true, s => "'" + s + "'").Contains("-RegistryValue '1'"), "undo script puts the old value back");
    Check(DriverHealth.CodeText(43).Contains("code 43") && DriverHealth.CodeText(999).Contains("999"), "problem codes explained");
    string rp = RestorePoint.Script("before x");
    Check(rp.Contains("Checkpoint-Computer") && rp.Contains("SystemRestorePointCreationFrequency") && rp.Contains("Read-Host"), "restore point script lifts the daily limit and asks if it fails");
    // PowerShell commands go in as plain text: quotes and backslashes have to survive
    Check(ScriptWindow.Quote("a b") == "\"a b\"" && ScriptWindow.Quote("say \"hi\"") == "\"say \\\"hi\\\"\"", "quotes escaped");
    Check(ScriptWindow.Quote(@"C:\x\") == "\"C:\\x\\\\\"" && ScriptWindow.Quote("\\\"") == "\"\\\\\\\"\"", "backslashes doubled only before a quote");
    Check(!ScriptWindow.Args("x", true).Contains("EncodedCommand") && !ScriptWindow.Args("x", false).Contains("Bypass"), "nothing encoded, no policy bypass");
    if (Environment.OSVersion.Platform == PlatformID.Win32NT) {
      string err;
      string got = DriverHealth.PowerShell("# a comment\r\n$a = \"two  words\"\r\nif ($a) {\r\n  Write-Output ($a + '|C:\\dir\\|' + \"q'q\" + '|\"x\"|caf\u00e9')\r\n}", 60000, out err);
      Check(got == "two  words|C:\\dir\\|q'q|\"x\"|caf\u00e9", "a real multi-line script runs unchanged (got: " + got + " " + err + ")");
    }
    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}
