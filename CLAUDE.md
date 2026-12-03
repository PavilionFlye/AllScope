# AllScope: notes for Claude

AllScope is a free Windows app (C# WinForms, .NET Framework 4.8, 64-bit, one portable `AllScope.exe` that
needs administrator rights). It merged three earlier tools: LeakScope (network privacy: which apps talk to
which companies and trackers, blocking), DropScope (connection drops: pings every hop from this PC to the
internet and says where it broke) and MemScope (memory leaks and cleanup). It has since grown Heat & Fans,
Disk Space, Drivers, Audio (an Equalizer APO front end) and Blocks & Changes tabs, a Home page of cards, a
Suggestions feed, a 3D globe, Basic and Advanced modes, first-time setup and self-update from GitHub releases.
It's shared with friends and the public, with a Ko-fi for tips. `CHANGELOG.md` is the full history; read the
top few versions to see where things stand.

## Ground rules from the owner

- **No real names anywhere public** (code, commits, README, release notes). The GitHub account is
  `PavilionFlye`; commit as `PaviFlye <PavilionFlye@users.noreply.github.com>`. If a clone's remote points at
  an older repo URL, GitHub redirects it; leave it.
- **Releases are the owner's to run.** Push to `main`, then tell them the tag to run
  (Actions > Release > Run workflow, e.g. `v1.16.3`). Never reuse a version number: bump it for every release.
- **Don't rewrite git history** (no force-push, amend of pushed commits, rebase of `main`) unless asked.
- **No zips in chat**; GitHub releases are the delivery.
- **No obfuscation**, and don't decompile other programs' exes.
- Ask before changing anything on the owner's PC outside this repo (Task Scheduler, registry, other apps).
- Plain words in the UI: written for non-technical friends. Say what it means and what to do, not jargon.
  Avoid feature bloat; prefer improving what's there over adding a new panel.

## Build and test (Windows)

```powershell
$N = '--source','https://api.nuget.org/v3/index.json','-p:AutomaticallyUseReferenceAssemblyPackages=true'
dotnet build AllScope.csproj -c Release @N            # -> build/bin/AllScope.exe

# app tests (.NET Framework): one exe per test; CI runs all of these (see .github/workflows/build.yml)
foreach ($t in 'CoreTests','BlockTests','SuggestTest','ReportTest','OldWinTest','DownloadTest','NetScanTest','UpdateTest','DriverHealthTest','GlobeTest','ResumeTest','SelfUpdateTest','HomeLayoutTest','EarlierTest') {
  dotnet build test/LeakTests.csproj -c Release -p:Test=$t @N
  Push-Location "test/bin/$t"; & ".\$t.exe"; Pop-Location }

# engine tests (.NET 8)
dotnet build tests/EngineTests -c Release --source https://api.nuget.org/v3/index.json; dotnet tests/EngineTests/bin/Release/net8.0/EngineTests.dll
dotnet build tests/MemTests -c Release --source https://api.nuget.org/v3/index.json;    dotnet tests/MemTests/bin/Release/net8.0/MemTests.dll
```

- `nuget.config` clears package sources (for offline builds), hence the explicit `--source`.
- `build.sh` is the Linux/Mono build used before (needs windres for the icon); on Windows use the above.
  Without `build/app.res` the project embeds `res/app.manifest` (requireAdministrator) directly.
- A new test goes in `test/` and in the list in **both** `build.yml` and the loop above.
- Running the real app needs an elevated prompt. `AllScope.exe --demo` runs without admin on made-up data and
  never touches the system; it's how screenshots are taken. Demo hooks (all with `--demo`): `--tab N`,
  `--basic`, `--settings N`, `--settings-search q`, `--wizard N` (`--wizard-conn N`, `--wizard-found`),
  `--traymenu`, `--downloads`, `--earlier`, `--quiet-banner`, `--globe`, `--egg`, `--render-scale N`,
  `--size WxH`, and more (`grep -rn 'Arg("--' src modules`).
- Logs: `%LOCALAPPDATA%\AllScope\` (settings.txt, log). The Connection module still keeps its own files
  where DropScope did (`%APPDATA%\DropScope\settings.ini`, `Documents\DropScope\Sessions`).

## Layout

- `src/`: the app. `Program.cs` (entry, single instance, version attributes), `MainForm.cs` + `Merged.cs`
  (main window, header, tabs), `*Tab.cs` / `*View.cs` per tab, `SimpleView.cs` + `SimpleTabs.cs` (Basic
  pages), `Suggestions*.cs`, `Settings.cs` (stored settings) + `SettingsModel.cs` (the Settings window's rows)
  + `SettingsForm.cs`, `UpdateCheck.cs` / `SelfUpdate.cs` / `UpdateInstall.cs`, `StartupTask.cs` (sign-in task),
  `SingleInstance.cs`, `SetupWizard.cs` + `SetupWizardHost.cs`, `Theme.cs` / `DarkUi.cs` / `Controls.cs`.
- `modules/DropScope/` (Connection tab: Core = analysis, Platform = pinging/discovery, UI) and
  `modules/MemScope/` (Memory tab), each split the same way.
- `res/`: icon, manifest, bundled fonts, geo database. `tools/geo`: builds `res/geo.bin`.
- Workflows: `build.yml` (every push: build + all tests on Windows), `release.yml` (manual or tag push:
  packages `AllScope-<v>.zip` with README.txt and the Connection tab's fix scripts, notes from that version's
  CHANGELOG section plus a Ko-fi line, writes a ready-to-paste Ko-fi post to the run summary).

## Conventions

- **Releasing a version**: bump `AssemblyVersion` + `AssemblyFileVersion` in `src/Program.cs`, the first line
  of `README.txt` ("AllScope X.Y.Z - ..."), and add `## [X.Y.Z] - date` at the top of `CHANGELOG.md` (the
  release notes and the Ko-fi post come from it, so write it for users). Update `README.txt` (ships in the zip)
  and `README.md` for anything user-visible.
- **Text case**: buttons, menu items, tab names, pills, setting titles and dialog titles that name a feature
  use Title Case ("Find It Again", "Check for Updates Now"); descriptions, hints, checkbox text and messages use
  sentence case. When prose refers to a button, quote it exactly as it reads.
- **Menus**: a single `&` is a mnemonic in WinForms menus. Build menu items with `DarkMenus.Item` /
  `MainForm.Item`, which escape it (`DarkMenus.MenuText`), or "Blocks & Changes" shows as "Blocks  Changes".
- **Measuring text**: `Theme.W` is the narrow typographic measure; when the text is drawn with `DrawString` or
  into a fixed box, measure the same way it's drawn (full `MeasureString` / `TextRenderer.MeasureText`) or it
  gets cut off on Windows.
- **Dialogs and colours**: use `DarkDialog` (Info/Confirm), `FlatButton`, `PillTabs`, `ToggleSwitch` and the
  `Theme` colours/fonts (`Theme.S(px)` scales for DPI) so everything follows the chosen theme.
- Settings that persist: add the field to `Settings.cs` (Load and Save), and a row in `SettingsModel.cs`
  (searchable) if users should change it.
- Basic mode: each tab has a plain page in `SimpleTabs.cs`; a new user-facing feature usually needs a line
  or button there too.

## Where things stand (Dec 2026)

- Latest code: 1.16.2. Recent: first-time setup and Start AllScope When I Sign In (1.16.0), update check every
  4 hours and Node 24 actions (1.16.1), a second start brings the running AllScope to the front (1.16.2).
- **Not yet tested on real Windows** (the code was written on Linux): the sign-in task (`StartupTask.cs`,
  a Task Scheduler task named "AllScope" that runs `AllScope.exe --tray` at sign-in with highest privileges);
  the second-start hand-off (`SingleInstance.cs`, a named event `Local\AllScope.Show`); the first-time setup
  on a clean profile (delete `%LOCALAPPDATA%\AllScope\settings.txt` to see it again).
- The owner drives AllScope from a Cooler Master HubDeck button. Running `AllScope.exe` from it gets a UAC
  prompt every press, so the button should run `C:\Windows\System32\schtasks.exe /run /tn "AllScope"` (needs
  Start AllScope When I Sign In on). Check that this really skips the prompt and brings AllScope to the front.
- Old GitHub release v1.8.1 is titled "AllScope v1.8.1" and has no zip; the owner fixes that in the GitHub UI.
- Ideas offered but not asked for: when a mesh node's IP changes before AllScope learned its MAC, find it again
  by same-vendor + reply time; a pass over features that could be merged or cut to avoid bloat.
