<img src="docs/icon.png" width="96" align="right" alt="">

# VRC Stream Server

[日本語](README.md) | [English](README.en.md) | [中文（简体）](README.zh-CN.md) | **한국어**

내 Windows PC에서 OBS 방송을 VRChat 친구들에게 낮은 지연으로 보내는 앱입니다.

> [!IMPORTANT]
> ### ⚠ 사용하기 전에 꼭 읽어 주세요
> 1. **공유기에서 「포트 포워딩」이 필요합니다.** 하지 않으면 인터넷으로는 아무도 볼 수 없습니다 (시청자는 아무것도 안 해도 됨)
> 2. **포트 포워딩이 안 되는 회선에서는 쓸 수 없습니다** (아파트 공유 회선, 모바일 회선 / CGNAT 등)
> 3. **시청자는 VRChat 설정에서 「Allow Untrusted URLs」를 ON** 해야 합니다. Public 인스턴스에서는 재생할 수 없습니다

## 다운로드

[Releases](https://github.com/SoLSN-oA-H/vrc-stream-server/releases)에서 `VrcStreamServer.exe`를 받아 실행하면 됩니다 (설치 불필요, Windows 10/11).

## 사용법

1. 화면 **①**의 서버와 스트림 키를 OBS (설정 → 방송 → 서비스 「사용자 지정」)에 붙여넣습니다
2. **「서버 시작」**을 누르고 OBS에서 방송을 시작합니다
3. **③**의 URL을 VRChat 동영상 플레이어에 붙여넣습니다

맨 위 한 줄이 **「✔ 준비 완료」**면 끝입니다. **「⚠」**가 나오면 그 안내를 따릅니다.

## 중요한 점

- **업로드 속도 ＞ 비트레이트 × 시청자 수**여야 합니다. 넘으면 모두 멈춥니다
- **영상은 H.264로 하세요** (OBS에서 H.264 인코더 선택). H.265 (HEVC)나 AV1이면 소리는 들리는데 화면이 검게 나올 수 있습니다
- 그 밖의 OBS 권장 설정: CBR, 키프레임 간격 1초, B 프레임 0

## 더 보기

[자세한 설명](docs/DETAILS.ko.md): 화면 항목, OBS 설정, 나도 같은 URL로 보는 방법, 중국 시청자, 문제 해결, 빌드 방법

## 라이선스

비상업적 목적이라면 자유롭게 사용·수정·배포할 수 있습니다. **상업적 이용 금지. 수정 버전을 배포할 때는 소스 공개 필수.** ([LICENSE](LICENSE), 내장된 MediaMTX는 [MIT](THIRD-PARTY-NOTICES.md))
