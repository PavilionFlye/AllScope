# AllScope

A Windows check-up tool in one small `.exe`: who your games and apps send data to, where connection drops and lag come from, where your RAM goes, and a few more PC check-ups.

| Tab | What it does |
|---|---|
| **Home** | The essentials from every tab on one customizable page |
| **Live Network Map** | Every server each game/app talks to, how much it sends, what kind of company runs it (ads, trackers, analytics, anti-cheat…), a privacy grade, one-click blocks. Shown as a map, a globe (which countries your data goes to) or a list. Also scans the devices on your network |
| **Suggestions** | One list of everything worth a look |
| **Connection** | Live ping graph and diagnosis of where drops and lag start (PC, cable, Wi-Fi, mesh, router, ISP), plus a Steam/Epic download speed check |
| **Memory** | Where your RAM goes, leaks, idle apps, stutter |
| **Heat & fans** | What makes the PC work hard and the fans spin up |
| **Disk space** | Big games/programs you haven't used, Windows leftovers, other Windows installs |
| **Drivers** | Driver ages, newer versions from Windows Update, the makers' own updaters, devices with problems, old leftover driver packages, and network adapter power-saving settings that cause drops |
| **Audio** | System-wide sound effects and EQ (via Equalizer APO), presets, visualizer, mic chain with analyzer and talkback |
| **File watch** | *Optional add-on.* Alerts when an unexpected program reads your browser passwords, logins or wallets |
| **Blocks & changes** | Every block and change AllScope made, with undo |

Full details are in [README.txt](README.txt) (also shipped with the app), and what changed in each version is in [CHANGELOG.md](CHANGELOG.md).

![The Live Network Map as a globe, in demo mode](docs/globe.png)

## Download

Get the latest zip from the [Releases](https://github.com/kylemerhi1/AllScope/releases/latest) page, unzip it anywhere and run `AllScope.exe`. Windows 10 (1903+) or 11, 64-bit. Nothing to install: it uses .NET Framework 4.8, which is part of Windows. It asks for administrator rights because it reads Windows' network events and makes firewall changes when you ask it to.

AllScope tells you when a new version is out (a dot next to Options; you can turn that off). Found a bug? **Options > Report a problem…** opens a GitHub issue with your version and recent errors filled in (with your user name taken out of any paths), and you see it all before sending.

Before it changes drivers or Windows files (old Windows removal, driver updates and cleanup, adapter settings), AllScope makes a System Restore point first, if System Restore is on. That's under Options too.

### About antivirus and the File watch add-on

File watch is a separate download (`AllScope.FileWatch.dll`). To watch password and login files it has to contain a list of where they are, and antivirus flags any program containing that list as password-stealing spyware, even one that only watches. Keeping it separate keeps `AllScope.exe` clean for everyone who doesn't want it. If you want it, copy the DLL next to `AllScope.exe` and restart; if Defender flags it, restore it from Windows Security > Protection history and report it at <https://www.microsoft.com/en-us/wdsi/filesubmission> as incorrectly detected.

## Building

C# on .NET Framework 4.8 with Windows Forms (custom-drawn UI).

- **Windows:** Visual Studio 2022 with the ".NET desktop development" workload. Build `AllScope.csproj` first, then `addon/FileWatch/AllScope.FileWatch.csproj` (it links against the built exe). From a terminal: `dotnet build AllScope.csproj -c Release` then `dotnet build addon/FileWatch/AllScope.FileWatch.csproj -c Release`. Output goes to `build/`.
- **Linux:** `./build.sh` (needs the .NET SDK, Mono's 4.8 reference assemblies and `windres`). It produces `build/AllScope.exe` and `build/addon/AllScope.FileWatch.dll`.

Every push is built and tested on a real Windows machine by GitHub Actions (`.github/workflows/build.yml`). Pushing a `v*` tag builds the release zips and publishes a GitHub Release with the notes from CHANGELOG.md (`release.yml`).

Code layout:

```
src/                 the app: UI, tabs, network monitor, blocking, disk, drivers, audio
modules/DropScope/   connection drop / lag diagnosis
modules/MemScope/    memory and leak analysis
addon/FileWatch/     the optional File watch add-on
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
