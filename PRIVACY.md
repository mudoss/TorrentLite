# TorrentLite privacy policy

Last updated: 2026-12-23

TorrentLite is a BitTorrent client that runs entirely on your PC. There is no account, no sign-in, no telemetry and no advertising. The app does not send any information to the author of TorrentLite, and no analytics or crash-reporting service is used.

## What TorrentLite stores on your PC

All of the following files are written to `%APPDATA%\TorrentLite` (or to `TorrentLite.data` next to the executable when the app is used without installation) and never leave your computer unless you copy them yourself:

| File | Contents |
| --- | --- |
| `settings.ini` | Your options: download folder, port, speed limits, language, theme, enabled features |
| `session.dat` | The list of torrents you added and their progress, used to resume downloads |
| `torrents\*.torrent` | Copies of the torrent files you opened, so they can be resumed |
| `dht.dat` | Known DHT nodes, so the DHT can start faster |
| `geoip.cache` | Country codes of peer IP addresses (only when country flags are enabled) |
| `error.log` | Local error messages, when something goes wrong |

Uninstalling the app removes these files when you choose to delete your data; you can also delete the folder yourself at any time.

## Network connections the app makes

TorrentLite makes network connections only to download and share the torrents you add:

- **Trackers** listed in your torrent files or magnet links (HTTP, HTTPS or UDP), to find other peers.
- **Other peers** in the BitTorrent swarm (TCP and uTP), to exchange pieces of the files you asked for.
- **DHT nodes** on the public BitTorrent DHT network (UDP), to find peers without a tracker.
- **Local network** discovery messages (UDP broadcast) when Local Peer Discovery is enabled.
- **UPnP / NAT-PMP** requests to your own router, to open the listening port.
- **Country flags (optional, off-switch in Options):** when country flags are enabled, the app sends the IP addresses of peers it is connected to, in batches, to `http://ip-api.com` to obtain their country code. The result is cached locally. No other data is sent to that service. If you disable "Country flags" in Options, no request is made.

As with any BitTorrent client, the peers and trackers you connect to can see your IP address, and the files you share are visible to the swarm. This is inherent to the BitTorrent protocol.

## Children's privacy

The app does not knowingly collect any personal information at all, from anyone.

## Changes

Any change to this policy will be published in this file in the project repository.

## Contact

Questions about this policy: open an issue at https://github.com/mudoss/TorrentLite/issues
