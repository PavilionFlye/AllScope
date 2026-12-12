AllScope 1.17.1 - network privacy, connection drops and memory, 3 in 1
======================================================================

LeakScope, DropScope and MemScope in one app, plus a few more PC check-ups:

  Home              the essentials from all three on one page
  Live Network Map  who your games (and other apps) send data to   (was LeakScope)
  Suggestions       one list of everything worth a look, from all three
  Connection        where network drops and lag spikes start           (was DropScope)
  Memory            where your RAM goes, leaks, idle apps, stutter     (was MemScope)
  Heat & Fans       what makes your PC work hard (and the fans spin up)
  Disk Space        big games/programs you haven't used, other Windows installs
  Drivers           your drivers, how old they are; newer ones, problem devices,
                    old leftover drivers, network adapter power saving
  Audio             sound effects, EQ, presets, visualizer, mic chain + analyzer
  Blocks & Changes  every block and change AllScope made, with undo

First-time setup: the first time AllScope starts it walks you through the
things worth setting up once, about a minute: Basic or Advanced, how this PC
gets online (Wi-Fi, a cable into the router, a mesh node or a switch; it finds
your main router and your provider's first hops, and "Find It" picks out the
mesh node your cable goes into), the fan-speed helper (LibreHardwareMonitor),
and how AllScope runs (start when you sign in, keep watching in the tray,
tracker notifications, new-version checks). Every step can be skipped.
Options > First-Time Setup... (or Settings > General) runs it again.

"Start AllScope When I Sign In" (Settings > General) starts it in the tray a
few seconds after you sign in, so recordings don't have gaps. Windows only lets
a program that needs administrator rights start by itself through Task
Scheduler, so it adds a task there named AllScope; turning it off removes it.
If you move AllScope's folder, the task follows the next time you open it.

Opening AllScope while it's already running (a shortcut, the Start menu, a
Stream Deck or HubDeck button) brings the running one to the front, out of the
tray if it's there. A button that starts AllScope.exe gets Windows' UAC prompt
each time, because AllScope needs administrator rights. To skip the prompt,
turn on Start AllScope When I Sign In and point the button at
    C:\Windows\System32\schtasks.exe
with the arguments
    /run /tn "AllScope"
That runs the sign-in task, which Windows already allowed: AllScope comes to
the front if it's running, or starts in the tray if it isn't.

Basic or Advanced (top bar next to Options, or Settings > General): Basic shows how
things are in plain words (internet, privacy, memory, temperature, storage,
blocks) and the few suggestions worth doing, and leaves out the Drivers and
Audio tabs and the technical numbers. In Basic every tab opens on a simple
page too: one verdict, a few plain rows and the obvious buttons (Block All
Trackers, Free Up Memory, Find Space to Free, Undo...). "Show Full Details"
there opens the tab as in Advanced; "Back to the Simple View" at the
top goes back. Advanced is everything below.

Along the top, DOWNLOAD is how fast this PC is receiving right now (in MB/s,
the way game launchers show it), RECEIVED and SENT the totals. Click DOWNLOAD
for what's downloading right now: each app, how fast, and who it's coming
from, plus "Why Is It Slow?" for the download check. Drag any number sideways to rearrange the
bar; right-click to hide one or reset. The Basic | Advanced switch is up
there too, next to Options, on every tab.

Click TRACKERS along the top for the tracking companies your apps sent data
to, with Show and Block for each.

Drag the tabs into whatever order you like (it's remembered). Home is a
board of cards: drag a card to move it (drop it on the middle of another
card to swap the two), and drag its right edge, bottom edge or bottom-right
corner to resize it. Bigger cards show more: a chart, then details like the
apps sending the most, each link's ping and the latest incidents, the apps
using the most RAM, temperatures and the busiest programs, every drive, the
oldest drivers, and the latest blocks. Right-click a card to hide it or
reset the layout; "Customize" (top right) picks which cards show. The
numbers along the top come from all three monitors (sent, trackers, blocks,
attempts, ping, incidents, RAM, leaks, heat, disk, drivers); click one to
jump to its tab. When the window is too narrow for all of them, the less
important ones step aside rather than being cut short.

Make the window as big as you like: Home's cards grow with it (and show
more), the server table and live feed grow, and Blocks & Changes splits into
two columns. AllScope remembers the window's size and position. If the window
is narrow (or the text is large) the tabs shrink to icons; hover for names.

One tray icon, one window, and the tools check each other: click a connection
incident to see which apps were using the network then and whether RAM was
running short, and the Memory tab shows what a memory-hungry app also sends.

The Live Network Map shows, live:
  - every server each game (and launcher / anti-cheat) talks to
  - how much data it SENDS out and receives
  - what kind of company runs each server: ad network, marketing tracker,
    analytics, telemetry, crash reporting, anti-cheat, game services...
  - a privacy grade (A-F) per game, based on how many data-collecting
    companies it talks to

The radar in the middle animates every burst of data flying out of a game.
Scroll on it to zoom smoothly into a crowded corner (dots and labels keep
their size and spread apart), drag to move around, double-click or press
Fit to go back. With one app picked, "All Apps" (or Esc) goes back to
everything. "Filter" on the apps list picks games / other software /
everything, and running now / history (apps that closed) / both. Switch
Map / List for the same thing as a list: each app
on one line, busiest first, rows lighting up as data moves. Click an app's
arrow to see its servers, or "Expand All". Click a column title to sort
(servers, live, sent, received, last seen); again to flip. "Full Screen" (or F11) fills the
whole monitor with just the map or list; Esc or F11 to come back.

Globe shows the same traffic by country: your country in the middle, and an
arc out to every country a server sits in. Thicker arcs carried more data,
the colour is the kind of company, and dots fly along them as data moves
(out from you, and dimmer, coming back). Drag to spin it, scroll to zoom,
hover a country to see what went there (companies, apps, distance), click
one to turn the globe to it, double-click empty space (or Home) to go back.
Right-click a country to make it your home country (it starts from Windows'
region setting). The first time, it asks to download DB-IP's free country
list (a few megabytes, refreshed about monthly). Every lookup happens on
your PC; no addresses are sent anywhere. A country here is where an address
is registered, which for big cloud and CDN companies isn't always where the
machine is.

The Home tab sums up all three: what's been sent and to how many trackers,
the live ping and any connection problem, RAM use and any leak, the top
suggestions, and the busiest apps with their upload rate and RAM side by side.


RUNNING IT
----------
Requirements: Windows 10 (1903 or later) or 11, 64-bit. Nothing to install
(it uses .NET Framework 4.8, which is already part of Windows).

If you were using LeakScope, DropScope or MemScope: exit them from their tray
icons (they can't run at the same time as AllScope), and you can delete them.
Everything carries over: LeakScope's settings, blocks and learned "normal"
amounts are copied on first start, and DropScope's setup and both tools'
saved sessions are used where they are (Documents\DropScope,
Documents\MemScope). Blocks you made in LeakScope keep working and can be
undone from AllScope (Blocks & Changes tab).

1. Double-click AllScope.exe.
2. Windows asks for administrator permission: click Yes. Windows only lets
   administrators read other programs' network activity.
3. The first time, Windows SmartScreen may say "Windows protected your PC"
   because the app isn't code-signed. Click "More info" -> "Run anyway".
4. Start a game. It shows up on the left and on the radar. Click it (in
   either place) to focus the radar on it; click it again or press Esc to
   go back to everything.
5. Click any server (on the radar, in the live feed, or in a suggestion)
   to see every app that has talked to it this session, even after the
   connection closed: who sent how much, and how long ago.

Closing the window keeps AllScope watching from the system tray (all three
monitors keep running). Right-click the tray icon for a quick summary (data
sent, trackers, connection, RAM) and shortcuts: open any tab, pause
monitoring, block an app's internet, mark a connection drop, start or stop
connection monitoring, check a slow game download, clean up memory, note
that the fans just kicked up, sound effects and presets, notifications,
updates, report a problem, and Exit.

PICKING UP WHERE IT LEFT OFF
When AllScope closes (to update it, a restart, or even a crash) and starts
again within 12 hours, it carries on with what it had: every app and server
with its byte counts, the trackers it already told you about (they aren't
"new" again), stopped attempts, the live feed, what the suggestions have
learned this session, the heat history, and the Connection tab's recording
(the same session carries on, so the diagnosis keeps its history; the gap
while AllScope was closed isn't counted as a problem). The Memory tab
carries on its session as long as Windows hasn't restarted. Anything not
seen for a day is dropped. Turn it off in Options > Settings; "Reset all
stats" there starts fresh.

New versions: when one is out, a button appears next to Options (AllScope
checks GitHub every few hours; turn it off in Options > Settings). Click it
and "Update Now": AllScope downloads the new version from its GitHub
releases, checks it against the checksum GitHub lists for it, swaps its files
in (the old ones are put back if anything fails) and restarts, picking up
where it left off. It never updates without you clicking. You can also exit
AllScope and unzip a new version over the old one yourself; settings and
blocks stay.
Found a bug? Options > "Report a Problem..." opens a GitHub issue with your
version, Windows version and recent errors filled in (your user name is taken
out of file paths), and you can read and edit it before submitting.

Want to look around first? Run "AllScope.exe --demo" for made-up sample
data (no admin needed). The Connection and Memory tabs also have example
days of every kind of problem under More > Examples.


LIVE NETWORK MAP BUTTONS
------------------------
Monitoring             Pause / resume watching the network.
Map / Globe / List     Radar, globe or list view (it always opens on the map).
Center: This PC        The devices on your network: scan, see each one's
                       maker, name and when it first appeared (NEW ones are
                       flagged). A PC can only see its own traffic, so a
                       device's own internet traffic needs your router's app
                       or a Pi-hole / AdGuard Home DNS server.
All apps               (With one app picked) back to all of them (or Esc).
Active only            (Heartbeat button) Map and globe show only servers that
                       moved data in the last few seconds: what's talking now.
                       Right-click it (or Settings > Live Network Map) to pick
                       how far back: 5 s, 15 s, 30 s, 1 min or 5 min.
Right-click the globe  On a country: the apps with servers there; pick one to
                       jump to it on the map.
-  +  Fit              Zoom the radar or globe (or scroll on it).
Expand all             (List view) Show every app's servers, or fold them.
Full screen            Just the map or list, filling the monitor (F11 / Esc).
Show all apps          (top of the games list) Show just games, launchers and
                       anti-cheat, or everything.
Snapshot               Saves the radar or globe as a picture (Pictures\AllScope) and
                       copies it, so you can paste it straight into Discord.
Copy                   Copies a text summary of the selected game (or all).
Report                 Saves a full HTML report you can send to people.
Options (top right)    Settings..., Appearance, Blocks & Changes, check for
                       updates, report a problem, about, exit.
Settings               Every on/off option with a plain explanation, in
                       sections: General (tray, notifications, picking up
                       where it left off, appearance), Live Network Map,
                       Connection, Blocks & safety (restore points, and
                       where the blocks are in Windows), Updates & help,
                       Your data. Changes take effect straight away. Also
                       on the tray icon's right-click menu. The search box
                       at the top (Ctrl+F) finds a setting in any section.
Right-click a game     "Count This as a Game" for anything AllScope didn't
                       recognize automatically.


SUGGESTIONS TAB
---------------
The Suggestions tab lists what's worth a look from all three monitors, most
important first, each with the reason, whether it's normal, and buttons to
act on it. Ones from the Connection and Memory tabs are labelled CONNECTION
or MEMORY. Network ones include:
  - games sending data to ad / marketing / analytics companies
  - an app sending far more than it usually does. AllScope learns what's
    normal for each app (it needs about 20 minutes of activity first) and
    judges tracking/telemetry data separately from gameplay, which
    naturally varies from match to match
  - big one-way uploads, heavy telemetry, launchers uploading while no
    game is running, and servers it couldn't identify
  - things that look scary but are normal, explained (for example Discord
    talking to Google Cloud: that's where Discord runs its own servers)
From the other tabs: where connection drops start (with the busiest app
on the network during the worst incidents, which matters for bufferbloat),
memory leaks, idle background apps and running short of RAM. When a
memory-hungry app is also on the Live Network Map, the suggestion links the two.
Select a game on the left to see only its suggestions. "Hide" removes a
suggestion you've decided is fine (Settings > Your data shows them again).

Now and Earlier: something that happens for a while and stops (an app
uploading far more than usual, a big one-way upload, a launcher uploading
with no game running) is only a warning while it's happening. Once it has
been quiet for 15 minutes it moves to Earlier, out of the count, with when
it happened, how much, where the data went, which other apps were busy then
and how many times it has happened. Block it from there if you decide to.
Earlier keeps 14 days.


CONNECTION TAB (was DropScope)
------------------------------
Pings every hop between your PC and the internet once a second: this PC,
the mesh node or switch you plug into, your router, the ISP's first
routers and three public servers. It also records your adapter's link,
speed and error counters, CPU, DNS, and the relevant Windows logs.

1. Press Start monitoring. The first time, Setup opens: it auto-detects your
   router and ISP hops; add the mesh node your PC plugs into ("Find my mesh
   node..."). After that it starts by itself whenever AllScope opens
   (turn that off in Setup). Setup also lists common services (Steam,
   Discord, Zoom, Xbox, PlayStation, Epic, Riot, Battle.net, Teams...),
   unticked: tick the ones you use and they appear on the graph and in the
   table, so you can see if that service drops. They don't change the
   diagnosis, and any that ignore pings are left out automatically.
2. Leave it running through good and bad periods.
3. When you notice lag or a drop, press Mark a drop (or use the tray icon).
4. The Diagnosis refreshes every 2 minutes. "Show Legend" under the lane
   names (or L) explains every colour and mark. Right-click the graph to
   diagnose just a selected bad period. Click an incident for details,
   including which apps were using the network then and whether RAM was
   short.

A real fault at one point affects everything beyond it, so each incident
is pinned on the first hop where trouble starts and carries through. A hop
that's only slow on its own (routers answer pings at low priority) is
ignored and drawn gray.

A hop that stops answering altogether while everything past it still works
(your mesh node, say) isn't an outage: traffic is getting through it. It's
shown as "not answering" (hatched on the graph, "no reply" in the table)
instead of 100% lost, and left out of the diagnosis so it can't take the
blame for problems further out. A banner says so. AllScope remembers each
node's hardware (MAC) address, so when a mesh system gives the node a new IP
it finds it again by itself and pings the new address; "Find It Again" on
the banner lets you pick it yourself.

Game servers that ignore pings: some never answer one on purpose (Riot's
League of Legends servers, for one), so they'd show as lost the whole time.
When you save Setup, AllScope checks each internet server and game service
you added; for one that stays silent it finds the last stop on the route that
does answer, just before the server, and offers to ping that instead. Its
ping is within a few milliseconds of the server's, so it's a good stand-in
for "my League ping".

Fixes page: PC-side fixes for whatever the diagnosis points at (star =
suggested). Each shows the exact PowerShell first and runs it in a normal,
visible PowerShell window that closes by itself 5 seconds after it's done
(press any key to keep it open; it stays open if something goes wrong); most
have an Undo. The same scripts are in the
Fixes folder as plain .ps1 files. While monitoring, each change is marked
on the timeline and the Diagnosis compares before vs. after.


MEMORY TAB (was MemScope)
-------------------------
Samples memory every 15 seconds and tells you, in plain words:
  - what's leaking: memory, handles or GDI objects that climb for hours and
    never come back down (in an app, a Windows service, or a driver).
    Needs 90 minutes of data before it calls anything a leak.
  - what's sitting idle: background apps you never opened that still hold RAM
  - what's oversized: apps far bigger than that kind of app normally is
  - when you actually ran short: low memory and page-file reads (stutter)
Clean up... collects the suggestions into one checklist (idle apps are
pre-ticked; leaks and apps you may be using are not). Every fix shows what
it'll do first. It never closes Windows or security processes and never
empties the standby ("cached") memory, since that only makes things slower.
If you reopen AllScope without rebooting, it continues the same session.
The findings re-check themselves after every sample (every 15 seconds), so
once you close or restart something it drops off by itself. Press "Check Again"
(next to WHAT THE MEMORY CHECK FOUND, or Refresh in the toolbar, or on a
memory suggestion) to re-check right away. The search box (top right of the
Memory tab) filters the findings, apps, startup entries and driver tags; the status
line shows what changed ("1 problem cleared", "no change"). An app you close
or restart drops off straight away, even if it leaked before.


BLOCKS & CHANGES TAB
--------------------
Everything AllScope has put in place, each with a button to undo it:
  - Network blocks: what's blocked, for which apps, the hostnames or
    addresses, when you added it and how many attempts it has stopped.
    "Unblock" removes it; "Remove All Blocks" removes every one.
  - Other changes: startup apps you turned off from the Memory tab
    ("Turn It Back On") and fixes run from the Connection tab ("Undo").
  - Your choices: suggestions you hid ("Show Again") and apps you told
    AllScope to count as games.
The BLOCKS number at the top is how many blocks are in place; ATTEMPTS (red)
is how many times a block stopped something this session. Click it for the
Stopped Attempts list: which app tried to reach which blocked hostname, how
often and when. Attempts are counted from lookups of a blocked hostname, so it only goes up when the
app tries again (often not until it restarts); firewall-only blocks stop
traffic silently and don't add to it.


HEAT & FANS TAB
---------------
Every 2 seconds AllScope notes CPU and GPU load per app, plus whatever
temperatures Windows exposes (and an NVIDIA card's temperature and fan speed).
- The graph shows the last 30 minutes or 2 hours; hover for details.
- BUSY RIGHT NOW lists what's using the CPU and graphics card, with a plain
  explanation for the usual suspects (Defender scans, Windows Update, search
  indexing, shader pre-caching, a browser tab...).
- BUSY STRETCHES: whenever the CPU stays over 50% or the GPU over 60% (that's
  when fans speed up), with who was responsible and the peak temperatures.
- Press "My Fans Just Kicked Up" when you hear them: AllScope saves the last
  minute so you can see what did it.
CPU and case fan speeds need a hardware driver. "Set Up Fan Speeds..." offers
to install LibreHardwareMonitor (free, open source; asks first), and while it
runs AllScope shows every fan's speed and the real CPU temperature here, at
the top and on Home. Tick its Start Minimized / Minimize To Tray / Run On
Windows Startup options so it's always there.
Newer LibreHardwareMonitor versions share their sensors only through their
built-in web server, which is off by default. If it's running but no fans
show, the Heat tab says so: "Turn It On for Me" switches on Options >
Remote Web Server (port 8085, this PC only needs it) and restarts it, or do
it yourself in LibreHardwareMonitor: Options > Remote Web Server > Run.


DISK SPACE TAB
--------------
Two views, switched at the top left: Suggestions (below) and Explore Drive.

EXPLORE DRIVE shows everything on a drive, like WinDirStat: pick the drive
(or "A Folder...") and press Scan. Then:
- The list: every folder and file, biggest first, opened like a tree. The
  bar is its share of the folder it's in; Files and Changed tell you how much
  is in it and when anything in it last changed. Files under 1 MB in a folder
  are added together as "smaller files".
- The map: every file is a box as big as the space it takes, inside boxes for
  its folders, so the big things jump out. The colour is the kind of file;
  "What fills it" on the right lists the kinds with their totals, and clicking
  one lights it up on the map. Click a box to find it in the list,
  double-click to zoom into that folder; the path above goes back up.
- Pick anything and AllScope says what it is in plain words and whether it's
  safe to remove: temp files and shader caches are; Windows' own folders,
  installed programs, the page and hibernation files aren't (it says what to
  do instead: Disk Cleanup, uninstalling, Steam's Uninstall...).
- Delete... moves it to the Recycle Bin (you can put it back from there; the
  space comes back when you empty the bin). Windows' folders, programs and
  the drive's main folders can't be deleted from here.
- "Used space nobody can list" is space in use that no program can see:
  mostly System Restore points and Windows' own file records.
- Cloud files that aren't downloaded (OneDrive "online-only") count as 0,
  because they take no space here.

SUGGESTIONS:
Press Scan. The drive button next to it picks what to scan: all drives, or
just one (Only C:, much faster). It's remembered; picking a drive never
starts a scan by itself, press Scan when you're ready. AllScope looks at your Steam and Epic games (their own "last
played" records), installed programs (Windows' record of when each last
started), big folders on your other drives, other copies of Windows, and the
usual leftovers (Recycle Bin, temporary files, Windows.old, Downloads).
- "Bigger than" and "Not used for" set what's listed (remembered).
- Uninstall: Steam/Epic games through their launcher; programs with their
  own uninstaller.
- Move: Steam/Epic tell you where their own Move is. Programs and folders
  are moved to the folder you pick on another drive; programs get a link
  at the old place so they keep working.
- Another copy of Windows on another drive: "Remove Windows, keep my
  files..." first looks through it and shows exactly what happens:
    DELETED      Windows, Program Files, Program Files (x86), ProgramData,
                 with the biggest things inside and anything you might
                 want: Steam's account data (local saves, screenshots;
                 kept by default), installed Steam/Epic/GOG/EA games
                 (keep them to point the new launcher at them instead of
                 downloading again), and folders with saves, documents,
                 wallets or raw photos in them (kept by default).
    KEPT         Users, renamed to "Old Windows - your files" (each
                 profile with its size).
    NOT TOUCHED  everything else on that drive.
  Tick Keep on anything: it's moved to "Old Windows - kept" first, and a
  system folder is only deleted if everything you kept from it moved out.
- WINDOWS CLEANUP: Windows Update downloads, the Delivery Optimization
  cache, crash dumps and old update files (component store, through
  Windows' own DISM cleanup). None of these are your files.
- "All Drives" (or click a drive's bar) shows one drive at a time.
Nothing is changed until you press a button and confirm.


DRIVERS TAB
-----------
Lists your devices' drivers by type (graphics, network, sound, chipset...),
oldest first, with their date and version. Drivers that came with Windows are
hidden unless you ask. "Find Newer" asks Windows Update for a newer driver
for that device and, if there is one, downloads and installs it (after you
confirm; the device may drop out for a moment, and Windows may want a
restart). "Install All" installs everything Windows Update offers.
MAKERS' OWN UPDATERS: Windows Update doesn't always have the newest
drivers, so AllScope lists the official updater for your hardware and runs
it where the maker allows it from a script:
  Dell / Alienware  Dell Command | Update: installed with winget if needed,
                    then updates BIOS and drivers unattended (no restart).
  Lenovo            Lenovo System Update: the same, unattended.
  Intel             Intel Driver & Support Assistant: installed with winget,
                    then its page lists Intel's newest drivers.
  NVIDIA            the NVIDIA app (opens it, or its download page); switch
                    on its automatic driver downloads.
  AMD / HP / your motherboard   their driver page or support assistant.
There's no single official way to script every maker's drivers: NVIDIA,
AMD and the motherboard makers only publish theirs through their own apps
and sites.
DRIVER HEALTH (below the list):
  Devices with problems   anything with a warning in Device Manager, with
                          what Windows' error code means in plain words.
  Old driver versions     Windows keeps every previous version of a driver
                          after an update (graphics drivers especially; they
                          can add up to gigabytes). "Remove Them" deletes only older copies
                          of drivers you're using now, with Windows' own
                          pnputil, which refuses anything a device uses.
  Network power-saving    Energy Efficient Ethernet, Green Ethernet, selective
                          suspend and "allow the computer to turn off this
                          device" save a watt or two but are a known cause of
                          random drops and lag spikes. "Turn Them Off" changes
                          them (the adapter blinks off for a few seconds), and
                          "Put Them Back" restores exactly what was there.
RESTORE POINTS: before AllScope changes drivers or Windows files (driver
installs and updaters, removing old drivers, adapter settings, old Windows
cleanup) it makes a System Restore point, if System Restore is on for C:.
Windows normally allows one every 24 hours; AllScope asks for one anyway.
Turn this off in Settings > Blocks & safety.


AUDIO TAB
---------
System-wide sound effects and EQ for whatever you listen on (headphones,
speakers, a USB interface...), a voice chain for any mic, a visualizer and
talkback. Windows needs an audio component to change sound for every app;
AllScope uses Equalizer APO (free, open source).
1. "Install Equalizer APO..." opens its download page. In its Configurator
   at the end, tick the output you listen on (Playback) and the mic you use
   (Capture). "Equalizer APO Devices" opens it again later.
2. Turn on "Sound Effects" and pick an Output (it starts on Windows'
   default device).
3. Preset: Flat, General, Music, Gaming (footsteps), Movies & TV, Voice &
   Podcasts, Bass Boost, Quiet Listening, Headphones (relaxed). Change
   anything and "Save Current Sound as a Preset..." keeps it under your own name.
4. Effects: Clarity (crisp highs), Bass Boost, Quiet Listening (fuller lows
   and highs at low volume), Stereo Width (left: headphone crossfeed, right:
   wider) and Volume Boost (up to +12 dB). The EQ curve shows them added in.
5. Equalizer: drag the 10 points up and down (wheel or double-click to
   fine-tune / reset). Like FxSound, each band's frequency moves too: drag
   the Hz tag under a point sideways (wheel over it nudges it,
   double-click puts it back), Shift+drag a point to move both at once, or
   right-click for an exact number. Saved presets keep the frequencies.
6. Level (next to the EQ):
     Loud (default)  boosts make it louder, like FxSound. Nothing is turned
                     down to make room.
     Balanced        half of the biggest boost comes back off.
     Never distort   everything is lowered by the biggest boost (quieter).
   FxSound has a built-in limiter that catches the loudest moments;
   Equalizer APO doesn't. If a loud song crackles on Loud, pick Balanced or
   lower the boosts.
7. "Headphone correction (AutoEq)": autoeq.app has measured corrections for
   thousands of headphones. Download yours as "ParametricEQ" and import it;
   your EQ and effects go on top.
8. Mic chain: rumble cut, less boom, less mud, more clarity, tame
   harshness, air. "Talkback" plays your mic (with the chain) into your
   output so you hear changes as you make them: use headphones, speakers
   will feed back. The meter shows your level; aim for loud speech around
   the yellow, never red. "Strength" picks Subtle, Normal or Strong
   (twice as much); the ticks show the dB used. The line under the ticks
   says whether it's really working: Equalizer APO has to be installed on
   that exact mic (its Configurator, Capture devices) and Windows' "Audio
   enhancements" have to be on for it, or Windows quietly skips the chain.
   If either is missing it says which, and clicking it fixes it.
9. Mic analyzer (bottom right): your voice's spectrum in dBFS (live and a
   slow "average voice" that only learns while you talk), plus a level
   meter with peak hold and clip warning. The mic changes are small on
   purpose (2-3 dB), so they're easier to see than hear: talk, press
   Compare, tick or untick a filter, keep talking. The yellow strip shows
   how much each frequency moved since "before"; the dashed line is what
   the filter should do. It only listens while it's on and the Audio tab is
   open (talkback turns it on too).
The visualizer shows what's playing on the chosen output while the Audio tab
is open (it stops listening on other tabs).
AllScope writes its settings into Equalizer APO's config folder (it keeps
a copy of the old config.txt as config.before-AllScope.txt).


FILE WATCH (REMOVED)
--------------------
Versions 1.8 and 1.9 had an optional File watch add-on that told you when an
unexpected program read your browser passwords and logins. It's gone: good
antivirus already covers that, and antivirus kept flagging the add-on. If
you ever turned it on, AllScope 1.10 takes off the audit entries it added
and puts Windows' audit setting back, once, the first time it starts. You
can delete AllScope.FileWatch.dll if it's still in the folder.


CONNECTION: DOWNLOAD SPEED
--------------------------
Slow Steam, Epic, Battle.net or EA app downloads? Start the download, open
Connection > Download Speed (or click DOWNLOAD along the top) and press Check. AllScope watches the download for 10
seconds (from its own traffic counts), then measures your connection's top
speed against Cloudflare's speed-test server (~100-500 MB), and checks the
link speed, Wi-Fi signal, the drive being written, CPU, other downloads
and VPNs. It then says what's holding it back, most likely first:
  - the drive (Steam's "Disk usage" outrunning "Network": hard drives and
    nearly full SSDs),
  - unpacking on the CPU,
  - a 100 Mbps cable link (a worn cable or plug) or weak Wi-Fi,
  - other apps downloading,
  - a VPN,
  - Steam's / Epic's download server (change the download region, clear
    the download cache, try off-peak), or
  - nothing: it's already using your whole plan.
Launchers show megabytes per second; plans are sold in megabits. Divide by
8: a 500 Mbps plan is about 60 MB/s in Steam.
The Connection diagnosis also no longer blames your network adapter or
mesh for lag that only happens while this PC downloads flat out: that's
your own download filling the line (fix: limit Steam's bandwidth to 80-90%
of your plan, or turn on SQM / Smart QoS on the router).


MEMORY: "READS FROM DISK"
-------------------------
Click that tile for what it means. Windows counts two things the same way:
memory coming back from the page file (only when RAM is short; causes
stutter) and programs loading files (games, updates, virus scans). With free
RAM it's the second, and nothing needs fixing. AllScope lists what was
reading from disk at each recent spike.


APPEARANCE
----------
Options > Appearance... picks how AllScope looks:
  - Theme: Midnight (default), Slate, Graphite, OLED Black, Synthwave,
    High contrast, or Daylight (light)
  - Accent colour (or the theme's own)
  - Text size: Normal, Large, Larger, Largest
  - Text font: Segoe UI, Segoe UI Variable (Windows 11's own UI font; only
    offered where it's installed), Verdana, Tahoma, Calibri, Bahnschrift
  - Headings & numbers: the same as the text, or one of the fonts bundled in
    AllScope (Inter, Outfit, Space Grotesk, Exo 2, Rajdhani; SIL Open Font
    License), Bahnschrift or Segoe UI Variable
  - Background scene: Aurora, Nebula, Synthwave, Circuit, Deep sea or Dunes,
    behind the top bar, tabs and Home, with Home's cards see-through by the
    Card opacity you pick (text stays solid)
  - The window's title bar follows the theme (exact colours on Windows 11,
    dark or light on Windows 10)
  - Bolder text, and Reduce motion (no radar sweep, fewer particles)
A preview shows the choice before you apply it. Themes, accent colours and
Reduce motion change straight away. Text size, font and bolder text need a
restart ("Apply and Restart"), because every size in the window is worked
out from them; AllScope picks up right where it left off.


BLOCKING AND ENDING TASKS
-------------------------
Select a game and use the buttons under the radar, or right-click any game
or server (in the list, the table, or on the radar itself):

  Block N trackers     Blocks the game's ad / marketing / analytics companies
                       for every app on the PC (Windows hosts file). Each
                       stopped attempt shows up as BLOCKED in the feed.
  Block for every app  Same thing for a single server or company.
  Block for <app> only A Windows Firewall rule that blocks that server just
                       for that one app.
  Block Internet       A Windows Firewall rule that cuts the app off entirely.
  End Task             Force-closes every process belonging to the app.

Open connections are closed when you block, so it takes effect immediately.
Blocks STAY IN PLACE when AllScope is closed. Undo them any time on the
Blocks & Changes tab, and use "Remove All Blocks" there before you delete
AllScope. To see them in Windows itself, Settings > Blocks & safety (or
"Where Are They in Windows?" on Blocks & Changes): firewall rules are in
Windows Defender Firewall with Advanced Security > Outbound Rules, named
"AllScope block ..." in the group "AllScope"; hosts-file blocks are between
AllScope's markers in C:\Windows\System32\drivers\etc\hosts. Both have
a "Show AllScope's ..." button that lists exactly what's there. AllScope refuses to block or end Windows' own components, and
Microsoft servers can only be blocked for a single app (Windows Security
undoes hosts-file blocks of Microsoft servers).

Heads-up: a few free games stop giving ad rewards, or won't start, when
their ad network is blocked. Just unblock it if that happens. If an app
ignores the hosts file, "Block for <app> only" still works.


WHAT IT CAN AND CAN'T SEE (please read)
---------------------------------------
- Almost all game traffic is encrypted (HTTPS/TLS). AllScope shows WHERE
  data goes and HOW MUCH, not what's inside it.
- It can't see what a company does with data after it arrives. The categories
  tell you what kind of business each company is in, and ad networks, marketing
  trackers and data brokers exist to use data for advertising.
- Labels marked "?" are educated guesses from the server's name.
- "Gameplay (likely)" is unnamed UDP traffic to game servers or other players.
  That's normal multiplayer traffic.


IS IT SAFE WITH ANTI-CHEAT?
---------------------------
Yes. AllScope only reads Windows' own built-in network event log (ETW), the
same data Resource Monitor uses. It never injects into a game, hooks anything,
or reads game memory.


ALLSCOPE'S OWN TRAFFIC
----------------------
AllScope shows up in the map and list like any other app ("All Apps"):
looking up who owns a server (rdap.org), the IEEE device-maker list, and
the download speed test. Its own Connection pings (ICMP) aren't counted.
It can't be blocked or ended from inside itself.


PRIVACY
-------
AllScope doesn't collect or send anything about you. The network requests
it makes:
  - optional lookups to the public internet registries (rdap.org) to find
    out who owns servers that have no name (turn that off in Settings)
  - the Connection tab's pings to the hops you set up
  - every few hours, a check of GitHub for a newer version (Settings),
    and the new version's zip from GitHub only when you click Update Now
  - only when you ask: DB-IP's country list for the globe, the IEEE list of
    network-card makers for the device scan, and the download speed test
  - while connection monitoring is on, a DNS lookup now and then to
    Cloudflare's public DNS (1.1.1.1), to tell DNS trouble from line trouble
Every one of these shows up in AllScope's own map and list like any other
app, tagged ALLSCOPE with a plain explanation of what it was for. Anything
else AllScope itself connects to is marked "unexpected".
"Report a Problem" (Options) only opens a pre-filled GitHub issue in your
browser; nothing is sent until you submit it there.

Credits: IP Geolocation by DB-IP (https://db-ip.com, CC BY 4.0). World
outlines from Natural Earth (public domain) via world-atlas.

The only system changes it makes are the ones you ask for: blocks (a marked
section of C:\Windows\System32\drivers\etc\hosts and Windows Firewall
rules named "AllScope block ...", added through the firewall's own
interface), connection fixes and memory clean-ups (each shown first, admin
steps in a visible PowerShell window).

Because AllScope runs as administrator, anything it starts for you (web
pages, starting a closed app again, restarting an app) is started as you, through
Explorer, not as administrator.

Settings, your list of blocks, per-app totals used to judge what's normal
(just byte counts per kind of server), an IP-owner cache, the saved session
it picks up from (resume.dat), the globe's country list (geoip.dat) and a
log live in %LOCALAPPDATA%\AllScope.
Connection sessions: Documents\DropScope\Sessions (CSV), setup in
%APPDATA%\DropScope. Memory sessions: Documents\MemScope\Sessions (CSV,
about 10-20 MB per day of tracking).
If something doesn't work, the log in %LOCALAPPDATA%\AllScope
(allscope.log) says why.
