# TorrentLite

An ultra-lightweight BitTorrent client for Windows, written in C# on .NET Framework 4.x (WinForms).
It compiles to a single executable with the compiler that ships with Windows — no NuGet packages, no runtime downloads.

![Main window](docs/screenshots/main-window.png)

## Features

- `.torrent` files and `magnet:` links, HTTP/HTTPS/UDP trackers
- DHT (BEP 5), Peer Exchange (BEP 11), Local Peer Discovery (BEP 14), uTP (BEP 29)
- IPv6, MSE/PE encryption, UPnP and NAT-PMP/PCP port mapping
- Fast resume, piece verification, speed limits, per-file selection
- Windows 10 / Windows 11 look, system accent colour and light/dark mode
- English and Turkish interface
- Tray icon and a "shut down when done" countdown

## Download

From the [Releases](https://github.com/mudoss/TorrentLite/releases) page:

- **`TorrentLite-Setup.exe`** — per-user installer: shortcuts, `.torrent` and `magnet:` associations, uninstall entry. Optionally adds a Windows Firewall rule and enables long path support (one UAC prompt).
- **`TorrentLite.zip`** — portable source package: run `build.cmd` once to compile `TorrentLite.exe`.

## Build

```bat
build.cmd
```

compiles `src\*.cs` with the .NET Framework 4.x `csc.exe` into `TorrentLite.exe`; `setup.bat` also builds the installer (`Setup.exe`).

## License

[MIT](LICENSE)
