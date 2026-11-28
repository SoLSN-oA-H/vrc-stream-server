# VRC Stream Server

[日本語](README.md) | **English** | [中文（简体）](README.zh-CN.md) | [한국어](README.ko.md)

Stream OBS from your own Windows PC to your friends in VRChat with low latency.

## Download

Get `VrcStreamServer.exe` from [Releases](https://github.com/SoLSN-oA-H/vrc-stream-server/releases) and run it (no installation, Windows 10/11).

## How to use

1. Paste the server and stream key shown in **①** into OBS (Settings → Stream → Service "Custom")
2. Press **"Start server"**, then start streaming in OBS
3. Paste the URL in **③** into a VRChat video player

You're done when the top line shows **"✔ Ready"**. If **"⚠"** appears, follow its instructions.

## Important

- **Port forwarding on your router is required** (only for the streamer; viewers need nothing). It won't work on lines that can't forward ports (CGNAT, etc.)
- **Viewers must turn ON "Allow Untrusted URLs"** in VRChat settings. Use Friends+ or Invite instances (Public instances can't play it)
- **Keep upload speed > bitrate × number of viewers.** Otherwise everyone stalls
- **Use H.264 for video** (select an H.264 encoder in OBS). With H.265 (HEVC) or AV1, viewers may hear the audio but see only a black screen
- Other recommended OBS settings: CBR, keyframe interval 1 s, B-frames 0

## More

[Details](docs/DETAILS.en.md): every screen item, OBS settings, watching with the same URL yourself, viewers in China, troubleshooting, building

## License

Free to use, modify and share for noncommercial purposes. **No commercial use. Modified versions must publish their source.** ([LICENSE](LICENSE); bundled MediaMTX is [MIT](THIRD-PARTY-NOTICES.md))
