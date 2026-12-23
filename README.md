# TorrentLite

**TorrentLite** is an ultra-lightweight BitTorrent client for Windows, written in C# on .NET Framework 4.x (WinForms).
It compiles to a single native executable with the compiler that ships with Windows — no NuGet packages, no runtime downloads, no installer dependencies.

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4)
![.NET](https://img.shields.io/badge/.NET%20Framework-4.x-512BD4)
![License](https://img.shields.io/badge/license-MIT-green)

## Screenshots

| Main window | Options |
| --- | --- |
| ![Main window](docs/screenshots/main-window.png) | ![Options](docs/screenshots/options.png) |

## Features

- **Files and magnets** — `.torrent` files and `magnet:` links (with `ut_metadata`), HTTP/HTTPS/UDP trackers, incoming and outgoing connections.
- **DHT, PeX and LPD** — BEP 5 DHT, BEP 11 Peer Exchange and BEP 14 Local Peer Discovery (each can be toggled in Options). DHT and uTP share the same UDP port.
- **uTP** — BEP 29 µTP transport alongside TCP; the *Peers* tab shows a badge per peer for TCP / uTP and IPv6.
- **IPv6** — TCP, uTP, HTTP/UDP trackers, PeX and LPD work over IPv6 (DHT is IPv4-only for now).
- **NAT traversal** — UPnP and NAT-PMP / PCP port mapping.
- **Encryption** — MSE/PE protocol encryption: off, preferred, or required.
- **Persistence & resume** — fast resume with piece verification, download/upload speed limits, per-file selection.
- **Lists that sort** — click any column header in the Files, Peers and Trackers tabs to sort.
- **Native look** — Windows 10 (sharp corners) and Windows 11 (rounded corners) chrome, accent colour and light/dark mode follow the system (or pick manually in Options).
- **English & Turkish** — automatic language detection from Windows, or choose manually.
- **Tray icon** — closing the window keeps TorrentLite running in the notification area.
- **Shut down when done** — optional button that starts a cancellable 30-second countdown once all downloads finish.
- **Geo flags** — optional country flags per peer.

## Download

Grab the latest **`TorrentLite-Setup.exe`** or the portable **`TorrentLite.zip`** from the [Releases](https://github.com/mudoss/TorrentLite/releases) page.

> **Microsoft Store:** an MSIX package is prepared in [`store/`](store/SUBMISSION.md) (English and Turkish Store listings included). The listing goes live after the Partner Center submission — see the [submission guide](store/SUBMISSION.md).

### Installer (`TorrentLite-Setup.exe`)

Per-user installer — run it and follow the wizard (destination folder, desktop shortcut, `.torrent` and `magnet:` associations, launch after install). It also offers two optional administrator steps, both performed with a single UAC prompt:

- Adds an inbound **Windows Firewall** rule for TorrentLite (TCP + UDP, IPv4 + IPv6).
- Enables **long path** support (`LongPathsEnabled`) on Windows.

If you decline the UAC prompt, TorrentLite is still installed — only those two steps are skipped.
Uninstalling removes the firewall rule (the long-path switch stays on the system).

### Portable (`TorrentLite.zip`)

Extract the archive and run `build.cmd` once to produce `TorrentLite.exe`, then run it. The portable edition needs no installation and no administrator rights.

The installer can also be built from the same folder: run `setup.bat` — it builds `TorrentLite.exe` and `Setup.exe` (which embeds `TorrentLite.exe` as a resource).

## Requirements

- Windows 10 or Windows 11
- .NET Framework 4.x (preinstalled on Windows 10/11) and the `csc.exe` compiler that comes with it — `build.cmd` / `setup.bat` find it automatically

## Usage

| Action | How |
| --- | --- |
| Add a torrent | `Ctrl+O`, drag & drop, or drop a `.torrent` file onto the executable |
| Add a magnet | `Ctrl+V` (magnet link in clipboard), drag & drop, or **Add Magnet** |
| Resume / Pause / Remove | Buttons on the toolbar |
| Options | Language, theme, port, speed limits, DHT/PeX/LPD/uTP/IPv6, encryption, download folder |

Settings and session state live in `%APPDATA%\TorrentLite` (falling back to `TorrentLite.data` next to the executable, then `%TEMP%\TorrentLite` when that folder is not writable). A single instance is enforced: launching the app again hands the command line over to the running window.

**Port forwarding:** the default listening port is **6881** (TCP + UDP). Forwarding it on your router improves upload and peer connectivity.

## Build from source

```bat
build.cmd
```

This compiles `src\*.cs` with the .NET Framework 4.x `csc.exe` and produces `TorrentLite.exe` (portable, AnyCPU, optimized).

```bat
setup.bat
```

This additionally compiles the installer (`Setup.exe`) which embeds `TorrentLite.exe`.

A GitHub Actions workflow (`.github/workflows/build.yml`) builds the same binaries on every push to `main` and uploads them as artifacts.

## Project layout

| File | Purpose |
| --- | --- |
| `src/Program.cs` | Entry point, single-instance handling, data directory selection |
| `src/MainForm.cs` | Main window: torrent list, tabs, menus, tray |
| `src/Controls.cs`, `src/Theme.cs`, `src/Dialogs.cs` | Custom controls, theming, dialogs |
| `src/Settings.cs`, `src/Loc.cs` | Settings persistence, English/Turkish localisation |
| `src/Torrent.cs`, `src/TorrentMeta.cs`, `src/Storage.cs` | Torrent state machine, `.torrent` parsing, disk I/O |
| `src/Engine.cs` | Coordinates torrents, peers and listeners |
| `src/PeerConnection.cs`, `src/Utp.cs`, `src/Mse.cs` | Peer wire protocol, µTP transport, MSE/PE encryption |
| `src/Tracker.cs`, `src/Dht.cs`, `src/Lpd.cs` | HTTP/HTTPS/UDP trackers, DHT, Local Peer Discovery |
| `src/Upnp.cs`, `src/NatPmp.cs` | UPnP and NAT-PMP / PCP port mapping |
| `src/Bencode.cs`, `src/Util.cs`, `src/Native.cs`, `src/Flags.cs` | Bencode codec, helpers, Win32 interop, country flags |
| `src/Setup.cs` | Installer and uninstaller logic |
| `store/` | Microsoft Store packaging: MSIX build script, manifest template, tile images, English + Turkish listings |
| `docs/screenshots/` | Screenshots used by the README and the Store listing |
| `README.txt` | Short plain-text readme shipped inside the ZIP |
| `PRIVACY.md` | Privacy policy (linked from the Store listing) |

## License

[MIT](LICENSE) — free to use, modify and redistribute.

TorrentLite is a file-transfer tool. You are responsible for what you download and share.
