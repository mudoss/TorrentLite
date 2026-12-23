TorrentLite - ultra-lightweight BitTorrent client
=================================================

BUILD (one time, 5 seconds)
  Double-click build.cmd.
  It uses the .NET Framework 4.x compiler that ships with Windows 10/11,
  so nothing needs to be downloaded. The result is TorrentLite.exe (portable).

USAGE
  - Add a torrent: Ctrl+O, drag & drop, or drop a .torrent file onto the exe.
  - Add a magnet: Ctrl+V (magnet link in the clipboard), drag & drop, or "Add Magnet".
  - Settings and session are stored in the TorrentLite.data folder next to the exe.
    (If the folder is not writable, %APPDATA%\TorrentLite is used.)

FEATURES
  - Windows 10 (sharp corners) and Windows 11 (rounded corners) look
  - Accent colour, light/dark mode and language are taken from the system
    (can also be set manually in Options)
  - .torrent + magnet (ut_metadata), HTTP/HTTPS/UDP trackers, incoming/outgoing connections
  - Fast resume, piece verification, speed limits, Files/Peers/Trackers tabs
  - "Shut down when done" button: 30-second countdown once downloads finish, can be cancelled

INSTALLATION (Setup.exe)
  Double-click setup.bat: it compiles the source and creates Setup.exe next to it.
  During installation Setup.exe can do the following (with a single administrator prompt):
    - Add an inbound Windows Firewall rule for TorrentLite (TCP+UDP, IPv4+IPv6)
    - Enable long path support (260+ characters) on Windows (LongPathsEnabled)
  If administrator permission is not granted, the program is still installed and only
  these two steps are skipped.
  Uninstalling removes the firewall rule (the long path setting stays on the system).

NOTES
  - DHT, PeX (BEP 11), Local Peer Discovery (BEP 14) and uTP (BEP 29) are supported;
    the first three can be switched on/off in Options. DHT and uTP share the same UDP port.
  - The "Connection" column in the Peers tab shows with an icon whether each peer is TCP
    or uTP (and IPv6). In the lists below (Files, Peers, Trackers) click a column header
    to sort.
  - IPv6: TCP, uTP, trackers (HTTP/UDP), PeX and Local Peer Discovery work over IPv6.
    DHT is currently IPv4-only.
  - Forward the listening port (default 6881, TCP+UDP) on your router to improve
    upload speed and connectivity.
