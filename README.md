<img src="docs/icon.png" width="96" align="right" alt="">

# VRC Stream Server

**日本語** | [English](README.en.md) | [中文（简体）](README.zh-CN.md) | [한국어](README.ko.md)

自分の Windows PC から、OBS の配信を VRChat の友達に低遅延で届けるアプリ。

> [!IMPORTANT]
> ### ⚠ 使う前に必ず読んでください
> 1. **ルーターで「ポート開放」が必要です。** これをしないと、インターネット越しには誰も見られません（見る人は何もしなくて大丈夫）
> 2. **ポート開放できない回線では使えません。** マンションの共有回線やモバイル回線（CGNAT）などは不可
> 3. **見る人は VRChat の設定で「Allow Untrusted URLs」を ON** にする必要があります。Public インスタンスでは再生できません

## ダウンロード

[Releases](https://github.com/SoLSN-oA-H/vrc-stream-server/releases) から `VrcStreamServer.exe` を取って起動するだけ（インストール不要、Windows 10/11）。

## 使い方

1. 画面の **①** に出るサーバーとストリームキーを、OBS（設定 → 配信 → サービス「カスタム」）に貼る
2. **「サーバー起動」** を押して、OBS で配信を開始する
3. **③** の URL を、VRChat の動画プレイヤーに貼る

画面上の 1 行が **「✔ 準備OK」** なら完了。**「⚠」** が出たら、その指示に従う。

## 大事なこと

- **上りの回線速度 ＞ ビットレート × 見る人数** にする。超えると全員止まる
- **映像は H.264 にする**（OBS のエンコーダーで H.264 を選ぶ）。H.265（HEVC）や AV1 だと、音は聞こえるのに映像が黒い画面になることがある
- OBS のその他のおすすめ：CBR、キーフレーム 1 秒、B フレーム 0

## もっと詳しく

[詳しい説明](docs/DETAILS.md)：画面の各項目、OBS の設定、自分も同じ URL で見る方法、中国の視聴者、トラブル対処、ビルド方法

## ライセンス

非商用なら自由に使える・改造できる・配れる。**商用利用は禁止。改造版を配るときはソース公開が必須。**（[LICENSE](LICENSE)、同梱の MediaMTX は [MIT](THIRD-PARTY-NOTICES.md)）
