# AllScope

[![Support AllScope on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/F7Y82BL96M)

A Windows check-up tool in one small `.exe`: who your games and apps send data to, where connection drops and lag come from, where your RAM goes, and a few more PC check-ups. Free, no ads, no tracking.

**First-time setup:** a one-minute walk-through on first start: Basic or Advanced, how the PC gets online (it finds your router, your provider's hops and the mesh node your cable goes into), the fan-speed helper, and starting at sign-in. Every step can be skipped; **Options > First-Time Setup…** runs it again.

**Basic or Advanced:** Basic mode puts every tab in plain words with the obvious buttons, for anyone who isn't a PC person; Advanced shows everything.

| Tab | What it does |
|---|---|
| **Home** | The essentials from every tab as cards you can drag, swap and resize; bigger cards show more |
| **Live Network Map** | Every server each game/app talks to, how much it sends, what kind of company runs it (ads, trackers, analytics, anti-cheat…), a privacy grade, one-click blocks. Shown as a map, a globe (which countries your data goes to) or a list. Also scans the devices on your network. AllScope's own connections show up too, each with a plain reason |
| **Suggestions** | One list of everything worth a look. Spikes that stop move to *Earlier* with what was going on at the time, instead of piling up |
| **Connection** | Live ping graph and diagnosis of where drops and lag start (PC, cable, Wi-Fi, mesh, router, ISP), and a "why is my download slow?" check for Steam, Epic, Battle.net and EA. Steps that ignore pings aren't counted as drops, and a mesh node that gets a new address is followed |
| **Memory** | Where your RAM goes, leaks, idle apps, stutter |
| **Heat & Fans** | What makes the PC work hard and the fans spin up |
| **Disk Space** | Big games/programs you haven't used, Windows leftovers, other Windows installs; **Explore Drive** maps every folder and file by size (like WinDirStat) and says what's safe to remove |
| **Drivers** | Driver ages, newer versions from Windows Update, the makers' own updaters, devices with problems, old leftover driver packages, and network adapter power-saving settings that cause drops |
| **Audio** | System-wide sound effects and EQ (via Equalizer APO), presets, visualizer, mic chain with analyzer and talkback |
| **Blocks & Changes** | Every block and change AllScope made, with undo |

Full details are in [README.txt](README.txt) (also shipped with the app), and what changed in each version is in [CHANGELOG.md](CHANGELOG.md).

![The Live Network Map as a globe, in demo mode](docs/globe.png)

## Download

Get the latest zip from the [Releases](https://github.com/PavilionFlye/AllScope/releases/latest) page, unzip it anywhere and run `AllScope.exe`. Windows 10 (1903+) or 11, 64-bit. Nothing to install: it uses .NET Framework 4.8, which is part of Windows. It asks for administrator rights because it reads Windows' network events and makes firewall changes when you ask it to.

AllScope tells you when a new version is out (a button next to Options; you can turn that off in **Options > Settings…**). To update, click that button and **Update Now**: AllScope downloads the new zip from this repository's releases, checks it against the SHA-256 checksum GitHub lists for it, swaps the files in (no installer; the old files are put back if anything fails) and restarts. It picks up where it left off (apps, servers, trackers already seen, the feed, the Connection recording and more). Updating is always your call; it never installs anything on its own. You can also exit AllScope and unzip a new version over the old one yourself (1.11 and older have to be updated that way once). Found a bug? **Options > Report a Problem…** opens a GitHub issue with your version and recent errors filled in (with your user name taken out of any paths), and you see it all before sending.

Before it changes drivers or Windows files (old Windows removal, driver updates and cleanup, adapter settings), AllScope makes a System Restore point first, if System Restore is on. That's in Settings too, along with where AllScope's blocks live in Windows: **Settings > Blocks & safety** lists its Windows Firewall rules (Outbound Rules, named "AllScope block …", group "AllScope") and its lines in the hosts file, with buttons to open Windows Firewall and the hosts file's folder.

## Support

AllScope is free and always will be. If it helped you, you can [buy me a coffee on Ko-fi](https://ko-fi.com/F7Y82BL96M). The first goal is a code-signing certificate, so Windows stops warning about the download. A star, a bug report or telling a friend helps just as much.

## Building

C# on .NET Framework 4.8 with Windows Forms (custom-drawn UI).

- **Windows:** Visual Studio 2022 with the ".NET desktop development" workload, or from a terminal: `dotnet build AllScope.csproj -c Release`. Output goes to `build/bin/`.
- **Linux:** `./build.sh` (needs the .NET SDK, Mono's 4.8 reference assemblies and `windres`). It produces `build/AllScope.exe`.

Every push is built and tested on a real Windows machine by GitHub Actions (`.github/workflows/build.yml`). Pushing a `v*` tag builds the release zips and publishes a GitHub Release with the notes from CHANGELOG.md (`release.yml`).

Code layout:

```
src/                 the app: UI, tabs, network monitor, blocking, disk, drivers, audio
modules/DropScope/   connection drop / lag diagnosis
modules/MemScope/    memory and leak analysis
test/, tests/        tests (run under Mono / .NET 8)
res/                 icon, manifest, version info, world map for the globe
tools/geo/           how res/geo.bin is made
```

Demo mode (`AllScope.exe --demo`) runs with made-up data, for trying it out or taking screenshots without changing anything.

## Credits

- IP Geolocation by [DB-IP](https://db-ip.com) (country list, CC BY 4.0), downloaded by the app when you open the globe and say yes.
- World outlines from [Natural Earth](https://www.naturalearthdata.com/) (public domain) via [world-atlas](https://github.com/topojson/world-atlas).
- Network card makers from the [IEEE OUI registry](https://standards-oui.ieee.org/).
- Sound effects and EQ run through [Equalizer APO](https://sourceforge.net/projects/equalizerapo/), which you install separately (AllScope points you to it).
