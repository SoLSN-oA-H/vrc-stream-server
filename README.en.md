<img src="docs/icon.png" width="96" align="right" alt="">

# VRC Stream Server

[日本語](README.md) | **English** | [中文（简体）](README.zh-CN.md) | [한국어](README.ko.md)

Stream OBS from your own Windows PC to your friends in VRChat with low latency.

> [!IMPORTANT]
> ### ⚠ Read this before you start
> 1. **Port forwarding on your router is required.** If your router supports UPnP, the app does it automatically. If not, set it up by hand in your router's settings page. Without it, nobody can watch over the internet (viewers don't need to do anything)
> 2. **It does not work on lines that can't forward ports** (shared apartment lines, mobile lines / CGNAT, etc.)
> 3. **Viewers must turn ON "Allow Untrusted URLs"** in VRChat settings. Public instances can't play it
> 4. **Use H.264 for video in OBS.** With H.265 (HEVC) or AV1, viewers may hear the audio but see only a black screen

## Features

<img src="docs/screenshot.en.png" width="640" alt="Screenshot">

- **One exe, one button**: no installation. Firewall setup is automatic, and so is the router if it supports UPnP
- **No bitrate cap**: set any bitrate you like in OBS and stream in high quality (the only limit is network speed)
- **See your viewers at a glance**: speed, packet loss, country and network (VPN / accelerator guess) for each viewer, plus the bitrate to lower to
- **Same URL for you and your friends**: add a virtual adapter with one button and watch the internet URL from this PC too
- **Japanese IPv6 lines (MAP-E) supported**: picks a reachable port automatically on OCN Virtual Connect and similar lines
- **Viewers in China have watched without a VPN** (as long as the streamer's global IP isn't blocked)
- **4 languages, dark mode**: 日本語 / 中文 / English / 한국어. Works outside Japan too (port forwarding is needed in every country; the MAP-E calculation is for Japanese lines only)
- **In-app updates**: “Check for updates” verifies the signature before installing a new version

## Download

Get `VrcStreamServer.exe` from [Releases](https://github.com/SoLSN-oA-H/vrc-stream-server/releases) and run it (no installation, Windows 10/11).

## How to use

1. Paste the server and stream key shown in **①** into OBS (Settings → Stream → Service "Custom")
2. Press **"Start server"**, then start streaming in OBS
3. Paste the URL in **③** into a VRChat video player

You're done when the top line shows **"✔ Ready"**. If **"⚠"** appears, follow its instructions.

## Important

- **Keep upload speed > bitrate × number of viewers.** Otherwise everyone stalls
- Other recommended OBS settings: CBR, keyframe interval 1 s, B-frames 0

## More

[Details](docs/DETAILS.en.md): every screen item, OBS settings, watching with the same URL yourself, viewers in China, troubleshooting, building

## Support the developer

- [Ko-fi](https://ko-fi.com/SoL5noAH) (credit card, PayPal)
- [爱发电 (Afdian)](https://afdian.com/a/SoL5noAH) (Alipay, WeChat Pay)

## License

Free to use, modify and share for noncommercial purposes. **No commercial use. Modified versions must publish their source.** ([LICENSE](LICENSE); bundled MediaMTX is [MIT](THIRD-PARTY-NOTICES.md))
