# VRC Stream Server: Details ([← Back](../README.en.md))

[日本語](DETAILS.md) | **English** | [中文（简体）](DETAILS.zh-CN.md) | [한국어](DETAILS.ko.md)

Turn your own Windows PC into a server and stream OBS to your friends in VRChat with low latency.

```
OBS →(RTMP, 127.0.0.1)→ MediaMTX →(RTSP over TCP)→ friends' VRChat video players (AVPro)
```

> **Upload usage = bitrate × number of viewers.** 200 Mbps × 5 viewers = 1 Gbps. If this exceeds your upload speed, everyone stalls.

## Quick start

1. Put `VrcStreamServer.exe` anywhere and run it (no installation; MediaMTX is bundled inside; .NET Framework 4.8 is preinstalled on Windows 10/11). Download it from [Releases](https://github.com/SoLSN-oA-H/vrc-stream-server/releases)
2. Choose a language at the top right (日本語 / 中文 / English / 한국어; defaults to your Windows language). The box to its left picks the theme (Match Windows / Light / Dark)
3. Follow the 3 steps on the **Home** tab
   1. **① Paste into OBS**: "Copy" the server and stream key, and paste them into OBS → Settings → Stream → Service "Custom"
   2. **② Press "Start server", then start streaming in OBS** (the first time, a UAC prompt appears for the firewall setting; choose "Yes")
   3. **③ Paste the URL into a VRChat video player** (viewers must turn ON "Allow Untrusted URLs"; use Friends+ or Invite instances)
4. You are done when the line at the top shows "✔ Ready". If "⚠" appears, follow its instructions (usually checked on the **Network** tab)

- "Viewers" shows each viewer's region, network (guessing VPNs and game accelerators), speed, and whether they have packet loss. Region and network are looked up by sending the viewer's IP to ip-api.com. If someone has packet loss, "OBS suggestion" shows the bitrate to lower to
- Closing the app also stops the server
- Settings and data are stored in `%LOCALAPPDATA%\VrcStreamServer` (`settings.json` contains a password; do not share it)
- To change the URL, use "Regenerate key" on the **Details** tab

Port forwarding on your router is required for viewers over the internet (if the router supports UPnP the app does it automatically; otherwise set it up by hand in the router's settings page). Viewers themselves do not need to do anything. It does not work on lines where port forwarding is impossible (CGNAT, many mobile lines, etc.).

### Screen layout

- **Home**: the 3 steps above, and who is watching
- **Network**: network to use, line type, port, firewall, router (UPnP), incoming connections, line speed, watching from this PC
- **Details**: rule management, key regeneration, data folder, log

### The "Network" tab

- **Network to use**: choose the network (wired, Wi-Fi, etc.) that receives connections from outside. "Auto" uses the default route to the internet. The LAN URL, line (usable ports) and router (UPnP) are rebuilt for the selected network. Connecting/disconnecting networks is detected automatically
  - If the PC is connected to several networks (e.g. wired and Wi-Fi), select the one connected to a router that can forward ports, and forward the TCP port to that IP on that router. Windows replies through the network a connection arrived on, so both can stay connected
  - UPnP is not used on a network that is not the default route (it cannot be guaranteed which router would receive it). Forward the port on the modem manually
  - Old UPnP entries are not removed automatically; they appear as "unused" in rule management
- **Incoming connections**: when a real connection arrives from outside (a non-private IP), it shows "reachable (time, source)". This tells you port forwarding works. Internet scanners also connect every few minutes, so it usually shows up quickly
  - Many routers do not loop back connections from inside to your own global IP (no hairpin NAT), so testing from this PC often does not work
- **Firewall and network type**: checks every 15 seconds whether the network is "Public" or "Private". If the rule is not active for that type, it is shown in red and a rule valid for all network types is created when the server starts. Rules created by the app are valid for all types, so "Public" does not affect port forwarding
- **Line**: MAP-E lines (OCN Virtual Connect, v6 Plus — Japanese ISPs) share one IPv4 address among several subscribers, and each has a fixed set of usable ports. The app computes the range from the PC's IPv6 address and, if the port is outside it, switches to a port inside it (the first one at 8000 or above). "Usable ports" shows all ranges
  - v6 Plus is not verified
- **Firewall**: an inbound TCP allow rule named `VRC Stream Server (TCP <port>)`. Checked on every server start and added via UAC if missing. Duplicate rules for the same port are rebuilt into one. No outbound rule is needed
- **Router (UPnP)**: port forwarding registration on the router. If it says "failed", forward the port manually. Routers also accept ports outside the MAP-E range, so always pick a port inside it
- **When changing the port**: if rules for the old port remain, you are asked whether to delete them (done together with adding the new rule in one UAC prompt)
- **Rule management**: lists the firewall rules and UPnP entries created by this app as in use / unused / duplicate, and lets you delete them (you can remove everything here when you stop using the app)
- **Double router warning**: shown when there are two routers between the PC and the internet (e.g. modem → another router → PC). Then the outer router must also forward "port → the inner router's WAN IP". If it still does not work, connect the PC directly to the outer router (or a device in AP mode)

## Updates

The app contacts GitHub for updates only when you click “Check for updates.” If a new version is available and you confirm, the app downloads it, verifies the signature, replaces the exe, and restarts. Your settings are kept, but any stream is interrupted. Click “Start server” after the app restarts.

Version 1.0.0 has no update button. For the first update only, close the app and manually replace the exe with the new one from [Releases](https://github.com/SoLSN-oA-H/vrc-stream-server/releases).

## OBS settings

- Settings → Stream: Service "Custom", Server `rtmp://127.0.0.1/live`, Stream key: copy it from the app (including `?user=obs&pass=...`)
- Settings → Output (Output Mode: Advanced) → Streaming
  - Encoder: NVIDIA NVENC (choose H.264)
  - Rate control: CBR. Raise the bitrate step by step: 20000 → 50000 → 100000 → 200000 Kbps
  - Keyframe interval: 1 s, B-frames: 0 (for low latency)
- Audio: AAC 320 kbps

### Codecs

| | Server relay | Viewer playback |
|---|---|---|
| H.264 | Verified | Everyone can play it (recommended) |
| HEVC | Verified | **Don't use.** Viewers may hear audio but see a black screen |
| AV1 | Verified | **Don't use.** Viewers may hear audio but see a black screen |

**Use H.264.** HEVC/AV1 only show video if the viewer's PC has a decoder (extension or supported GPU). If there is audio but a black screen, switch back to H.264.

## Watching from this PC with the internet URL (one URL for everyone)

A VRChat video player URL is shared by everyone in the instance, so you and your friends must be able to use the same URL. But many routers do not loop back connections from inside your home to your own global IP (no hairpin NAT).

So the global IP is assigned to a virtual adapter (Microsoft KM-TEST Loopback Adapter), and connections from this PC go straight to your own server. When "Watch from this PC with the internet URL (automatic)" is on, the app:

- On server start, re-assigns the address if it differs from the current global IP (UAC only then)
- Checks the global IP every 5 minutes and updates the URL and address if it changed
- Removes the address when turned off. It also appears in rule management as "address for this PC"

Adding the virtual adapter (once): press "Add virtual adapter" on the **Network** tab (one UAC prompt). It uses a component built into Windows, so nothing is downloaded. If that fails, add it by hand: Win + R → `hdwwiz` → "Install the hardware that I manually select from a list (Advanced)" → "Network adapters" → Manufacturer "Microsoft" → "Microsoft KM-TEST Loopback Adapter". Remove it from Device Manager when no longer needed.

Caveats:
- Assigning the global IP to a real wired/Wi-Fi adapter makes Windows disable DHCP on it and the internet drops. The app only assigns it to the virtual adapter
- Marking the address "SkipAsSource" makes connections from this PC fail. The virtual adapter has no outbound route, so leaving it off does not affect normal traffic
- Only works when VRChat runs on this PC (including Air Link / Virtual Desktop). Not for standalone Quest

## Viewers in China

- `rtspt://<global IP>:<port>/...` URLs can be watched from China without a VPN
- Names that need DNS (DDNS, nip.io, etc.) may not resolve reliably from China, so use the IP URL
- On international links such as Japan–China, each connection may top out at a few Mbps (e.g. about 5 Mbps) (beyond that MediaMTX drops frames with `reader is too slow, discarding frames`). With viewers in China, set OBS to 4000–5000 Kbps. The limit varies by time of day
- Going faster would require a relay server with good routes to China (e.g. a CN2 GIA VPS in Japan/Hong Kong) (not verified)

## VRChat limitations

- For domains not on the allowlist (such as your home IP), each viewer must turn ON "Allow Untrusted URLs"
- Public / Group Public instances cannot play it unless the world creator allows the domain
- PC uses `rtspt://` (RTSP over TCP)
- Quest: this server only accepts TCP. Clients requesting UDP via `rtsp://` get 461. ffmpeg was verified to switch to TCP on 461. **Not verified whether Quest (ExoPlayer) and VLC switch**

## Configuration (mediamtx.template.yml)

Main changes from the official MediaMTX v1.23.0 default `mediamtx.yml` are listed below. Viewers are capped at 50; the web UI (`ui`) stays disabled, as in the defaults.

- `writeQueueSize: 16384` (default 512; prevents queue overflow when a keyframe arrives at 200 Mbps; must be a power of 2)
- `rtspTransports: [tcp]`
- `rtmpAddress: 127.0.0.1:1935` (OBS is on the same PC; `:1935` on Linux)
- `api: true`, `apiAddress: 127.0.0.1:9997` (for status display; this PC only)
- `hls` `webrtc` `srt` `moq` disabled
- Auth: only user `obs` (password) can publish, anonymous can only read; both limited to `live/<key>`
- Only path `live/<key>` (other paths are rejected as "not configured")

Viewers are not authenticated (a VRChat URL is visible to everyone in the instance). A hard-to-guess key protects it.
Anyone who knows the password and publishes to the same path replaces the current stream (MediaMTX default behavior).

## Troubleshooting

- "Start server" fails: open the log. If it says the port is used by another app, close that app
- OBS cannot connect: make sure the stream key includes `?user=obs&pass=...`. `authentication failed` in the log means a wrong key
- VRChat does not play: check Allow Untrusted URLs, port forwarding, and that the URL starts with `rtspt://`. First check from another PC on the same LAN with the LAN URL. To check outside reachability, use a port-check website (while the server is running)
- Stutters/stalls: check that bitrate × viewers does not exceed your upload speed, and whether the log shows `too slow` / `discarding`

## Source and build

`src/` (C# / WinForms / .NET Framework 4.8). Install the .NET SDK (6 or later) and run:

```powershell
.\build.ps1
```

This downloads the MediaMTX zip into `vendor/`, verifies its SHA256, embeds it in the exe and produces `dist/VrcStreamServer.exe` (about 29 MB, works on its own). UI translations are in `src/Strings.cs` (a table keyed by the Japanese text).

## Running on Linux (VPS)

`sudo linux/setup.sh [--rtsp-port N] [--new-key]` installs to `/opt/vrc-stream` and runs it as a systemd service (`vrc-stream.service`). RTMP is exposed on `:1935` (password required). Open TCP 8554 and 1935 in the VPS firewall.


## License

[VRC Stream Server Noncommercial Share-Alike License 1.0](../LICENSE) (noncommercial; modified versions must publish their source).

- **For noncommercial purposes** you may freely use, modify and distribute it
- **Commercial use is not allowed** (selling, paid distribution or support, inclusion in paid products, services or hardware, etc.)
- **If you distribute a modified version**, use the same license, publish the complete source code free of charge and say where to get it. Keep the copyright notice and license
- For commercial use, contact the author

The bundled MediaMTX is under the MIT License ([THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)).
