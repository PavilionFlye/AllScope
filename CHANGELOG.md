# Changelog

What changed in each version of AllScope. Newest first.

## [1.17.2] - 2026-12-23

### Changed

- **PowerShell commands are plain text.** AllScope used to hand some scripts to
  PowerShell in encoded form with script checks bypassed, which is also what
  malware tends to do. Every command is now readable as it runs (in Task
  Manager, logs and to your antivirus), and nothing bypasses script checks.
  Microsoft Defender flagged version 1.17.0 as a trojan on at least one PC;
  this may help, but an unsigned program can still be flagged.

## [1.17.1] - 2026-12-11

### Changed

- **PowerShell windows close by themselves.** When a fix, cleanup or restart
  that AllScope runs in PowerShell finishes, the window says "Done" and closes
  after 5 seconds (press any key to keep it open). If something goes wrong it
  stays open with the error until you press Enter, and "Show all current
  adapter settings" stays open so you can read it.

## [1.17.0] - 2026-12-11

### Added

- **Explore Drive** (Disk Space tab, next to Suggestions): see everything on a
  drive, like WinDirStat. Every folder and file biggest first in a tree, a map
  where each file is a box as big as the space it takes (coloured by kind:
  game data, videos, programs, zips and disk images...), and what kinds of
  files fill the drive. Click a box to find it, double-click to zoom in.
- Pick anything and AllScope says what it is and whether it's safe to remove:
  temp files and shader caches yes; Windows' own folders, installed programs
  and the page/hibernation files no, with what to do instead (Disk Cleanup,
  uninstall, Steam's Uninstall, System Protection for restore points).
- **Delete...** sends a file or folder to the Recycle Bin; Windows' folders,
  programs and the drive's main folders can't be deleted from here.
- The Basic Disk page has **See Everything on the Drive**.

## [1.16.4] - 2026-12-08

### Changed

- **Game servers that ignore pings.** Some servers never answer a ping on
  purpose (Riot's League of Legends servers, for one), so on the Connection tab
  they showed as lost the whole time. When you save Setup, AllScope now checks
  each internet server and game service; for one that stays silent it finds the
  last stop on the route that does answer, just before the server, and offers
  to ping that instead. Its ping is within a few milliseconds of the server's.

## [1.16.3] - 2026-12-03

### Added

- **About AllScope links to GitHub**: the page names where AllScope lives, and
  an **AllScope on GitHub** button opens it (downloads, source code, updates
  and reporting a problem).

## [1.16.2] - 2026-12-02

### Changed

- **Opening AllScope while it's running brings it to the front.** A shortcut,
  the Start menu or a Stream Deck / HubDeck button now pulls the running
  AllScope out of the tray instead of saying "AllScope is already running".
  To press a deck button without the UAC prompt each time, point it at
  `schtasks.exe /run /tn "AllScope"` (with Start AllScope When I Sign In on);
  the README has the details.

## [1.16.1] - 2026-12-02

### Fixed

- New versions show up within a few hours. The automatic check only asked
  GitHub once a day, so a version released after that day's check didn't
  appear until the next day. It now asks every 4 hours (an unchanged answer is
  a tiny "nothing new" reply), and **Options > Check for Updates Now** always
  asks right away. A failed check is written to the log instead of being
  dropped silently.
- The release build uses the Node 24 versions of GitHub's actions (no more
  Node 20 warnings on the run).

## [1.16.0] - 2026-12-02

### Added

- **First-time setup.** The first time AllScope starts, a short walk-through
  sets up what's worth setting up once: Basic or Advanced; how this PC gets
  online (it finds your main router and your provider's first hops, and
  *Find It* picks out the mesh node your cable goes into); the fan-speed helper
  (LibreHardwareMonitor), with the right button for where it stands; and how
  AllScope runs. Every step can be skipped. **Options > First-Time Setup…**
  runs it again.
- **Start AllScope when I sign in** (Settings > General, and in first-time
  setup). Starts it in the tray a few seconds after you sign in, through a Task
  Scheduler task named AllScope (the way Windows lets a program that needs
  administrator rights start by itself). The task follows AllScope if you move
  its folder.

### Changed

- Buttons, menus, tabs, pills and setting names use Title Case consistently,
  and the README and in-app hints quote them the way they read.

### Fixed

- Menus showed "Blocks  changes" (the & went missing). Every menu now shows
  "&" as written.

## [1.15.4] - 2026-12-01

### Fixed

- Basic mode: the simple pages no longer cut off numbers and buttons ("87 MB
  us…", "Block…") on Windows.

## [1.15.3] - 2026-12-01

### Changed

- **What's downloading.** Click DOWNLOAD in the top bar for a live list of the
  apps downloading right now, how fast each one is going and who it's coming
  from. Click an app to see it on the map, or "Why is it slow?" for the
  download check. DOWNLOAD now counts every app on the PC, the same as the list.

## [1.15.2] - 2026-12-01

### Changed

- Something new for Melee players to find. Hint: it's a tech everyone learns
  first.

## [1.15.1] - 2026-11-30

### Changed

- **Basic | Advanced on every tab.** The switch now sits in the top bar, next to
  Options, instead of only on Home.
- **The top bar holds still.** Each number keeps its own width, so DOWNLOAD going
  from 98 KB/s to 1.2 MB/s no longer pushes the others around.
- **Arrange the top bar.** Drag a number sideways to move it; right-click to hide
  one, bring hidden ones back, or reset. Remembered. When the window is narrow,
  the ones furthest right give way first.
- **Disk space: picking a drive doesn't start a scan.** The drive button just
  chooses what the next Scan covers (and what's shown); press Scan when you're
  ready. If the last scan didn't include that drive, it says so.

## [1.15.0] - 2026-11-30

### New

- **Basic mode for every tab.** In Basic, each tab opens on a plain page: one
  verdict ("Drops out now and then", "2 apps talk to trackers", "Plenty of
  space"), a few rows in everyday words, and the obvious buttons: Block all
  trackers, Block its trackers per app, Free up memory, Find space to free,
  Undo for each block, "I just had a problem", "Why is my download slow?".
  The Connection page walks each step from the PC to the internet ("Your
  router: drops now and then") and lists what to do about the likely cause.
  "Show full details" opens the tab as in Advanced; a strip at the top goes
  back to the simple view.
- **Suggestions: Now and Earlier.** Things that happen for a while and stop (an
  app uploading far more than usual, big one-way uploads, a launcher uploading
  with no game running) only count as warnings while they're happening. After
  15 quiet minutes they move to Earlier with when, how much, where the data
  went, which other apps were busy at the time and how many times it has
  happened, so you can still decide whether to block it. Kept 14 days.
- **DOWNLOAD along the top.** How fast this PC is receiving right now, in MB/s
  like game launchers show it, plus RECEIVED and SENT totals. Click it for the
  download-speed check.
- **Right-click a country on the globe** to see the apps with servers there and
  jump to one on the map.
- **Active only: pick the window.** 5 s, 15 s, 30 s, 1 min or 5 min, by
  right-clicking the button or in Settings > Live Network Map.
- **Search in Settings.** A search box at the top (Ctrl+F) finds a setting in
  any section.
- **Disk space: scan one drive.** The drive button next to Scan picks all drives
  or just one (much faster); remembered.

### Fixed

- **A mesh node "100% lost" while the internet works.** A hop that stops
  answering pings while everything past it keeps working is now shown as "not
  answering" (hatched on the graph, "no reply" in the table, "ignoring pings" on
  Home) instead of lost, with a banner explaining it isn't an outage. Those
  stretches are left out of the diagnosis, so the node no longer takes the blame
  for problems further out. AllScope learns each node's hardware address and, if
  the mesh gives it a new IP, finds it again and follows it (marked on the
  timeline); "Find it again" picks it by hand.
- Download speed check: Battle.net and EA app get their own tips, and the
  "nothing downloading" message no longer says only Steam or Epic.

## [1.14.0] - 2026-11-30

### New

- **Basic and Advanced.** A switch at the top of Home (and in Settings > General).
  Basic is AllScope for everyone: Home says how things are in plain words, with a
  Good / Check / Problem card each for internet, privacy, memory, temperature,
  storage and blocks, and the few suggestions worth doing. The Drivers and Audio
  tabs and the more technical numbers along the top are left out. Advanced is
  everything, as before.
- **Background scenes.** Appearance > Background scene: Aurora, Nebula, Synthwave,
  Circuit, Deep sea or Dunes (painted by AllScope itself, no image files). They show
  behind the top bar, the tabs and Home, with Home's cards see-through by the
  amount you pick (Card opacity). Text stays solid. Other tabs keep a plain
  background so tables and graphs stay easy to read.
- **New fonts for headings and numbers.** Appearance > Headings & numbers: Inter,
  Outfit, Space Grotesk, Exo 2 or Rajdhani, bundled in AllScope (SIL Open Font
  License, credited in res/fonts/LICENSES.txt), plus Bahnschrift and Segoe UI
  Variable where Windows has them. Body text stays a Windows font so every symbol
  draws.
- **The title bar matches the theme.** On Windows 11 the bar with minimise and
  close takes the theme's exact colours; on Windows 10 it switches to dark for
  dark themes. Every AllScope window, dialogs included, and it changes with the
  theme.
- **A trackers list.** Clicking TRACKERS along the top (or the Privacy card in
  Basic) lists each tracking company your apps sent data to: what kind it is,
  which apps, how much, whether it's blocked, with Show (on the map) and Block.

### Fixed

- **Blocking a big provider let new addresses through.** Firefox (and Chrome with
  secure DNS) look names up privately, so AllScope blocks their servers by
  address. Google, for example, uses thousands of addresses (all named …1e100.net),
  and only tracker-type blocks kept adding the new ones, so a block on 1e100.net let
  every new Google address through. Every server block now keeps up (existing
  blocks too), cutting new TCP connections as it adds them. Blocking Google's
  network or another big cloud now warns that it can take a lot more with it
  (Search, YouTube, Gmail…).
- **"Turn off Energy Efficient Ethernet" kept being suggested for adapters that
  don't have it.** AllScope now reads which power-saving settings the adapter's
  driver actually offers (including ones still at their default) and only
  suggests it when EEE is there and on.

### Changed

- **The connection diagnosis says what it means and what to do, right under each
  suspect.** A plain-English explanation, the evidence merged into readable lines
  (how many outages, how long each, how often), then the steps to try in order.
  For a mesh node with wireless backhaul going silent: check its backhaul and
  event log in the mesh app, restart and update it, a swap test to tell a faulty
  unit from a weak spot, a stronger or wired backhaul, and a once-only test that
  rules out the PC. It also explains that the percentages are how the evidence
  splits, not certainty.

## [1.13.1] - 2026-11-30

### Changed

- AllScope's home is now github.com/PavilionFlye/AllScope. Update checks, Update
  now, Report a problem and every link point there, and Update now only installs
  releases from that address. Copies of 1.12.0 and 1.13.0 still find new
  versions (GitHub forwards the old address) but open the download page instead
  of updating in one click, so update those by hand once.

## [1.13.0] - 2026-11-30

### New

- **Home is a board of cards you arrange.** Drag a card to move it; drop it on
  the middle of another card to swap the two, or on an edge or empty space to
  slot it in (the cards below move down). Drag a card's right edge, bottom edge
  or bottom-right corner to resize it. Cards glide into place, Esc cancels a
  drag, and the layout is saved. Right-click a card to hide it or reset the
  layout; Customize has Reset the layout too.
- **Bigger cards show more.** Small: the number. Taller: a chart. Bigger again:
  details beside or under the chart:
  - Live Network Map: the apps that sent the most, with their grade and trackers
  - Connection: each link's typical ping and loss, and the latest incidents
  - Memory: the programs using the most RAM (flagged ones in orange)
  - Heat & fans: temperatures, every fan, and the busiest programs
  - Disk space: every drive's free space, and the biggest things you could free
  - Drivers: newer drivers from Windows Update, and the oldest ones
  - Audio: headphone EQ and correction, the mic chain and strength, the devices
  - Blocks & changes: the latest blocks and other changes
  - Worth a look and Apps right now add their reason lines and more columns
    as they get wider
- **Active only** on the Live Network Map (the heartbeat button next to the Map,
  Globe and List switch): the map and globe show only the servers that moved
  data in the last 5 seconds, and the apps using them, so you see what's talking
  right now. Click it again for every server so far. It's remembered.
- Cards grow with the window: the standard layout always fills it, so a bigger
  screen means bigger cards with more in them.
- Segoe UI Variable (Windows 11's own UI font) in Appearance > Font, where it's
  installed.

### Changed

- **The top bar is centred and bigger.** The numbers are larger, each column is
  as wide as its value (nothing is cut short with "…"), and the group sits in the
  middle of the bar. When the window is too narrow for all of them, the least
  important numbers step aside instead.
- The tabs are centred.
- Refined type and cards: one type scale throughout, crisper ClearType text on
  Windows, softer card borders with a faint lift at the top (a soft shadow on
  Daylight), small-caps style section labels, guide lines and a live dot on
  charts, and share bars behind list rows.
- Long lines on Home drop whole "·" parts or wrap onto a second line instead
  of ending in "…".

## [1.12.0] - 2026-11-30

### New

- **One-click updates.** When a new version is out, click the button next to
  Options (or "Check for updates now", the tray menu, or Settings > Updates &
  help) and choose **Update now**. AllScope downloads the new zip from its GitHub
  releases, checks it against the SHA-256 checksum GitHub lists for that file,
  makes sure the AllScope.exe inside is the version the release says, swaps the
  files in and restarts. It picks up where it left off. No installer: Windows lets
  a running program be renamed, so the old files are set aside and deleted on the
  next start, and if anything fails partway they're put back. It only ever
  updates when you click. Only the files in the zip are replaced; anything else in
  AllScope's folder is left alone.
- "Check for updates now" shows what's new in a found version and offers to
  update straight away.

Updating from 1.11 or older still has to be done by hand once (unzip 1.12.0 over
the old copy); from then on it's one click.

## [1.11.0] - 2026-11-30

A real Settings window, a way to see exactly where AllScope's blocks live in
Windows, a legend for the Connection graph, and the Audio tab now tells you
whether the mic chain is actually doing anything. 1.10.0 wasn't published on its
own, so this release also includes everything listed under 1.10.0 below
(picking up where it left off after an update, instant theme switching, the tray
menu, the smoother globe, AllScope explaining its own connections, and File
watch's removal).

### New

- **Settings window.** Options > Settings… (or right-click the tray icon >
  Settings…). Everything that used to be a tick in the Options menu is here, in
  sections (General, Live Network Map, Connection, Blocks & safety, Updates &
  help, Your data), each with a plain explanation. Switches take effect straight
  away. It also shows which edition of the globe's country list you have (with an
  Update button), your globe home country, the Connection setup and recordings
  folder, and the data folder.
- **See where your blocks are in Windows.** Settings > Blocks & safety (or "Where
  are they in Windows?" on Blocks & changes):
  - *Show AllScope's rules* reads AllScope's rules straight from Windows Firewall
    (name, program, addresses, whether it's on), and *Open Windows Firewall* opens
    Windows Defender Firewall with Advanced Security. The rules are under Outbound
    Rules, named "AllScope block …" in the group "AllScope".
  - *Show AllScope's lines* shows AllScope's section of the hosts file, and *Open
    the folder* opens `drivers\etc` with the file selected.
- **Connection graph legend.** Click "Show legend" under the lane names (or press
  L) for a key to every colour, band and mark on the graph: this PC's lanes, each
  hop's latency band and loss bars, DNS lookups, which layer a problem was blamed
  on, and the drop, gap and marker lines.
- **The mic chain checks itself.** Under the mic effects, the Audio tab now says
  whether Equalizer APO is actually processing your mic. It only works if Equalizer
  APO is installed on that exact mic and Windows' "Audio enhancements" are on for
  it; if either isn't true, Windows quietly skips it and the ticks change nothing.
  It tells you which one, with a click to fix it (opens Equalizer APO's device
  picker, or turns enhancements back on). The output device gets the same check.
- **Mic strength.** The mic effects were deliberately gentle (2-3 dB), which can
  sound like nothing at all. Pick Subtle, Normal or Strong (twice as much), and the
  checkboxes show the dB actually used.

### Changed

- The Options menu is shorter: Settings…, Appearance, Blocks & changes, Check for
  updates, Report a problem, About and Exit.
- Resetting all stats from Settings asks first.
- "Check for updates now" on a version newer than anything published on GitHub
  says so, instead of calling it the latest version.

## [1.10.0] - 2026-11-30

Mostly about not losing your place: updating or restarting AllScope no longer
throws away what it had learned. Plus a smoother globe, a proper tray menu, and
File watch is gone.

### New

- **Picks up where it left off.** Close AllScope (to update it, a restart, even a
  crash) and start it again within 12 hours, and it carries on: every app and server
  with its totals, the trackers it already told you about (no "new tracker" flood),
  stopped attempts, the live feed, what the suggestions have learned, the heat
  history, and the Connection tab's recording, which continues the same session so
  the diagnosis keeps its history. The gap while it was closed isn't counted as a
  problem. Anything not seen for a day is dropped. You can turn it off in Options.
- **Themes switch instantly.** Picking a theme or accent in Appearance applies right
  away. Text size and font changes still restart, but now it picks up where it left off.
- **A real tray menu.** Right-click the tray icon for a quick status line and
  shortcuts: open any tab, pause monitoring, block an app's internet, start or stop
  connection monitoring, mark a drop, check a slow download, clean up memory, sound
  effects and presets, notifications, updates, report a problem.
- **AllScope explains its own connections.** Owner lookups, the update check, the
  speed test, DNS timing, the device-maker list, the globe's country list and driver
  updates are tagged ALLSCOPE with a plain reason and how to turn each one off.
  Anything else AllScope connects to gets flagged as unexpected.

### Changed

- **The globe is smoother and opens faster.** It only redraws the globe itself when
  it turns, keeps lines unsmoothed while you're dragging, and the country list loads
  in one read (and in the background, once you've used the globe).
- **File watch has been removed.** Good antivirus already covers it, and antivirus kept
  flagging it. If you had it turned on, AllScope removes the audit entries it added and
  puts Windows' audit setting back the first time it starts. You can delete
  `AllScope.FileWatch.dll` if it's still in the folder.

## [1.9.0] - 2026-11-30

The big one this time is the globe, plus a proper look at driver health and a few
things that should make updates and bug reports less of a hassle.

### New

- **Globe view.** The Live Network Map has a third view next to Map and List: your country
  in the middle and an arc out to every country your apps' servers sit in. Thicker arcs
  carried more data, colours are the kind of company, and dots fly along them as data moves.
  Hover a country to see which companies and apps sent data there and how far away it is,
  drag to spin, scroll to zoom, right-click to change your home country.
  It needs DB-IP's free country list, which it only downloads after you click the button
  on the globe. Lookups all happen on your PC.
- **Driver health** on the Drivers tab:
  - devices with a warning in Device Manager, with what the error code actually means
  - old driver versions Windows keeps after every update (graphics drivers pile up fast).
    "Remove them" uses Windows' own pnputil, which won't touch anything a device is using
  - network adapter power-saving (Energy Efficient Ethernet, Green Ethernet, selective
    suspend…), a common cause of random drops. One click turns it off, and "Put them back"
    restores exactly what was there before
- **Restore points.** Before AllScope changes drivers or Windows files (driver updates,
  removing old drivers, adapter settings, old Windows cleanup) it makes a System Restore
  point first, if System Restore is on. You can turn this off in Options.
- **Update notice.** When there's a new release, a button shows up next to Options. It
  checks GitHub about once a day; you can switch it off, or skip a version you don't want.
- **Report a problem** (Options) opens a GitHub issue with your AllScope and Windows
  versions and the last few errors from the log already filled in. Your user name and PC
  name are stripped out, and nothing is sent until you hit Submit yourself.

### Fixed

- Long descriptions in lists (Blocks & changes, File watch, Drivers) wrap onto up to three
  lines instead of being chopped off mid-sentence.
- With all 11 tabs showing, the tab strip falls back to short names before going icon-only,
  so it stays readable on smaller windows.
- File watch uses two columns on wide windows, like Blocks & changes.
- The "N more" hint on the Connection graph no longer sits on top of the lane names.

### Behind the scenes

- Every push is now built and tested on a real Windows machine (GitHub Actions), which
  already caught two problems that only showed up on Windows. Releases are built and
  published from a tag, so the zips on the Releases page always match the code.
- The About box and README list every network request AllScope makes, and credit the
  data sources.

## [1.8.1] - 2026-11-30

- **File watch is now a separate add-on** (`AllScope.FileWatch.dll`, its own zip). Windows
  Defender flagged 1.8.0 as password-stealing spyware because File watch has to know where
  browsers keep their passwords. Splitting it out keeps `AllScope.exe` clean for everyone
  who doesn't want that feature. Copy the DLL next to the exe to turn it on.
- AllScope now shows its own traffic in the map and list (registry lookups, the device-maker
  list, the speed test) instead of hiding it.
- Removing an old Windows install shows live progress (files done, time taken) instead of
  looking frozen on big folders.

## [1.8.0]

- **File watch** tab: tells you when a program that isn't a browser reads your saved
  passwords, logins or wallets.
- **Network devices**: scan your network and see each device's maker, name and when it
  first showed up. Pick one from "Center:" to look at it.
- **Download speed check** on the Connection tab for slow Steam and Epic downloads. While a
  download runs it measures your connection's top speed and watches the drive, CPU, Wi-Fi,
  cable link, VPN and other downloads, then tells you which one is holding it back. Big
  downloads filling your connection are no longer blamed on your network adapter.
- **EQ frequencies are adjustable**: drag a band's Hz tag (or Shift+drag) to move it, like
  FxSound. Presets keep their frequencies.
- **Mic analyzer** in the corner of the Audio tab, so you can actually see what each
  effect does to your voice.
- More detail on what old-Windows cleanup deletes, with a "Keep" box for anything you
  want to hang on to.
- Smoother Heat & fans graphs.
- Fixed: ended tasks hanging around on the map, suggestions that stayed after you'd
  already blocked something, and Connection graphs that couldn't scroll.
- The Live Network Map always opens on the map.

## [1.7.0]

- **Audio** tab: system-wide effects and EQ through Equalizer APO, with level modes,
  presets (including importing FxSound presets), a visualizer and mic talkback.
- Fixed LibreHardwareMonitor not being detected while it was running.

Earlier versions weren't tracked here. AllScope started as three separate tools
(LeakScope, DropScope and MemScope) that were merged into one app.
