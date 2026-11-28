#!/usr/bin/env bash
# VRC Stream Server setup for Linux (VPS).
# Installs MediaMTX to /opt/vrc-stream and runs it as a systemd service.
# RTMP is exposed on :1935 (password required), RTSP on :<port> (TCP).
# Usage: sudo ./setup.sh [--rtsp-port N] [--new-key]
set -euo pipefail

MTX_VERSION=v1.21.4
declare -A MTX_SHA=(
  [amd64]=be0c05d9c8af8338116977e7f1c3fcb409fbf882075e5ab075cf8baad76a59d2
  [arm64]=47784081da54c0608ea4dc359f5cfb19880209434769c532b3ed3a67ea99c29d
)

SRC_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TEMPLATE="$SRC_DIR/mediamtx.template.yml"
DEST="${VRC_STREAM_DEST:-/opt/vrc-stream}"
SETTINGS="$DEST/settings.env"
RTSP_PORT=""
NEW_KEY=0
NO_SYSTEM="${VRC_STREAM_NO_SYSTEM:-0}"   # 1 = skip systemd/firewall (for testing)

while [ $# -gt 0 ]; do
  case "$1" in
    --rtsp-port) RTSP_PORT="$2"; shift 2 ;;
    --new-key)   NEW_KEY=1; shift ;;
    *) echo "unknown option: $1" >&2; exit 1 ;;
  esac
done

if [ "$NO_SYSTEM" != 1 ] && [ "$(id -u)" -ne 0 ]; then
  echo "run as root (sudo)" >&2; exit 1
fi

case "$(uname -m)" in
  x86_64)        ARCH=amd64 ;;
  aarch64|arm64) ARCH=arm64 ;;
  *) echo "unsupported arch: $(uname -m)" >&2; exit 1 ;;
esac

randstr() { (set +o pipefail; LC_ALL=C tr -dc 'abcdefghijkmnpqrstuvwxyz23456789' < /dev/urandom | head -c 24); }

mkdir -p "$DEST"

# 1. MediaMTX
if [ ! -x "$DEST/mediamtx" ]; then
  tgz="mediamtx_${MTX_VERSION}_linux_${ARCH}.tar.gz"
  tmp="$(mktemp -d)"
  echo "downloading MediaMTX $MTX_VERSION ($ARCH)..."
  curl -fsSL -o "$tmp/$tgz" "https://github.com/bluenviron/mediamtx/releases/download/$MTX_VERSION/$tgz"
  echo "${MTX_SHA[$ARCH]}  $tmp/$tgz" | sha256sum -c - >/dev/null || { echo "SHA256 mismatch" >&2; rm -rf "$tmp"; exit 1; }
  echo "SHA256 OK"
  tar -xzf "$tmp/$tgz" -C "$tmp" mediamtx
  install -m 0755 "$tmp/mediamtx" "$DEST/mediamtx"
  rm -rf "$tmp"
fi

# 2. settings (kept across runs)
STREAM_KEY=""; PUB_PASS=""; SAVED_PORT=""
if [ -f "$SETTINGS" ] && [ "$NEW_KEY" = 0 ]; then
  # shellcheck disable=SC1090
  . "$SETTINGS"
  SAVED_PORT="${RTSP_PORT_SAVED:-}"
fi
[ -n "$STREAM_KEY" ] || { STREAM_KEY="$(randstr)"; PUB_PASS="$(randstr)"; echo "generated new key and password"; }
RTSP_PORT="${RTSP_PORT:-${SAVED_PORT:-8554}}"
case "$RTSP_PORT" in ''|*[!0-9]*) echo "invalid port: $RTSP_PORT" >&2; exit 1 ;; esac
umask 077
cat > "$SETTINGS" <<EOF
STREAM_KEY=$STREAM_KEY
PUB_PASS=$PUB_PASS
RTSP_PORT_SAVED=$RTSP_PORT
EOF

# 3. config
STREAM_PATH="live/$STREAM_KEY"
sed -e "s#__RTSP_PORT__#$RTSP_PORT#g" \
    -e "s#__RTMP_ADDR__#:1935#g" \
    -e "s#__PUB_PASS__#$PUB_PASS#g" \
    -e "s#__STREAM_PATH__#$STREAM_PATH#g" \
    "$TEMPLATE" > "$DEST/mediamtx.yml"
chmod 600 "$DEST/mediamtx.yml"

if [ "$NO_SYSTEM" != 1 ]; then
  # 4. systemd
  id -u vrcstream >/dev/null 2>&1 || useradd --system --no-create-home --shell /usr/sbin/nologin vrcstream
  chown -R vrcstream: "$DEST"
  cat > /etc/systemd/system/vrc-stream.service <<EOF
[Unit]
Description=VRC Stream Server (MediaMTX)
After=network-online.target
Wants=network-online.target

[Service]
User=vrcstream
WorkingDirectory=$DEST
ExecStart=$DEST/mediamtx $DEST/mediamtx.yml
Restart=always
RestartSec=2
LimitNOFILE=65536

[Install]
WantedBy=multi-user.target
EOF
  systemctl daemon-reload
  systemctl enable --now vrc-stream.service
  systemctl restart vrc-stream.service

  # 5. firewall (if ufw is active)
  if command -v ufw >/dev/null && ufw status | grep -q 'Status: active'; then
    ufw allow "$RTSP_PORT/tcp" >/dev/null
    ufw allow 1935/tcp >/dev/null
  fi
fi

IP="$(curl -fsS --max-time 5 https://api.ipify.org || echo '<server-ip>')"
cat <<EOF

== VRC Stream Server ==
OBS   server : rtmp://$IP/live
OBS   key    : $STREAM_KEY?user=obs&pass=$PUB_PASS
VRChat URL   : rtspt://$IP:$RTSP_PORT/$STREAM_PATH
Open TCP $RTSP_PORT and 1935 in your VPS provider's firewall.
Upload = bitrate x viewers (200Mbps x 5 = 1Gbps).
EOF
