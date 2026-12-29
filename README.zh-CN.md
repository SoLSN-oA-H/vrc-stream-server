<img src="docs/icon.png" width="96" align="right" alt="">

# VRC Stream Server

[日本語](README.md) | [English](README.en.md) | **中文（简体）** | [한국어](README.ko.md)

从自己的 Windows 电脑，以低延迟把 OBS 直播送到 VRChat 里的朋友那里。

> [!IMPORTANT]
> ### ⚠ 使用前请务必阅读
> 1. **必须在路由器上做端口转发。** 路由器支持 UPnP 时，本应用会自动完成；不支持时，请在路由器的设置页面手动设置。没有做好的话，任何人都无法通过互联网观看（观看者不需要做任何设置）
> 2. **无法端口转发的网络无法使用**（公寓共享网络、移动网络 / CGNAT 等）
> 3. **观看者需要在 VRChat 设置中打开「Allow Untrusted URLs」**。Public 房间无法播放
> 4. **OBS 的视频请使用 H.264。** 使用 H.265（HEVC）或 AV1 时，可能能听到声音但画面全黑

## 特点

<img src="docs/screenshot.zh.png" width="640" alt="界面">

- **一个 exe，一个按钮**：无需安装。防火墙自动设置；路由器支持 UPnP 时也会自动设置
- **没有码率上限**：OBS 中可以设置任意码率，高画质直播（唯一的限制是网络速度）
- **观看者一目了然**：显示每个人的速度、丢包、国家和线路（推测 VPN・加速器），还会告诉你应降到多少码率
- **自己和朋友用同一个 URL**：一键添加虚拟网卡，本机也能用互联网 URL 观看
- **支持日本的 IPv6 线路（MAP-E）**：在 OCN Virtual Connect 等线路上自动选择外部可达的端口
- **有过中国观众无需 VPN 观看的实例**（前提是直播者的公网 IP 没有被屏蔽）
- **4 种语言・深色模式**：日本語・中文・English・한국어。日本以外也能用（任何国家都需要端口转发；MAP-E 自动计算仅适用于日本线路）
- **应用内更新**：点击「检查更新」，验证签名后可安装新版本

## 下载

从 [Releases](https://github.com/SoLSN-oA-H/vrc-stream-server/releases) 下载 `VrcStreamServer.exe` 并运行即可（无需安装，Windows 10/11）。

## 使用方法

1. 把界面 **①** 中的服务器和串流密钥粘贴到 OBS（设置 → 直播 → 服务「自定义」）
2. 点击 **「启动服务器」**，然后在 OBS 中开始直播
3. 把 **③** 中的 URL 粘贴到 VRChat 的视频播放器

顶部那一行显示 **「✔ 准备就绪」** 即完成。出现 **「⚠」** 时按照提示操作。

## 重要事项

- **上行带宽 ＞ 码率 × 观看人数**，否则所有人都会卡住
- OBS 其他推荐设置：CBR、关键帧间隔 1 秒、B 帧 0

## 更多信息

[详细说明](docs/DETAILS.zh-CN.md)：界面各项目、OBS 设置、自己也用同一 URL 观看的方法、中国的观看者、故障排除、构建方法

## 支持开发者

- [爱发电](https://afdian.com/a/SoL5noAH)（支付宝・微信支付）
- [Ko-fi](https://ko-fi.com/SoL5noAH)（信用卡・PayPal）

## 许可证

非商用可以自由使用、修改和分发。**禁止商用。分发修改版时必须公开源码。**（[LICENSE](LICENSE)，内置的 MediaMTX 为 [MIT](THIRD-PARTY-NOTICES.md)）
