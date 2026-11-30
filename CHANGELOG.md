# Changelog

What changed in each version of AllScope. Newest first.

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
