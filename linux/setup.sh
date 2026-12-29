#!/usr/bin/env bash
# VRC Stream Server setup for Linux (VPS).
# Installs MediaMTX to /opt/vrc-stream and runs it as a systemd service.
# RTMP is exposed on :1935 (password required), RTSP on :<port> (TCP).
# Usage: sudo ./setup.sh [--rtsp-port N] [--new-key] [--obs-ip ADDR]
#   --obs-ip: only this IP may connect to RTMP :1935 (recommended; RTMP is not encrypted)
set -euo pipefail

MTX_VERSION=v1.23.0
declare -A MTX_SHA=(
  [amd64]=cd82c51ba450f2a495a54e3a2780c63cfe06fc2686ef453171b71759f1c30bbc
  [arm64]=012019f4a4b63f3b6a0fded157ec849b0731e16a650e074ce0111f6769dbb8ef
)

SRC_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TEMPLATE="$SRC_DIR/mediamtx.template.yml"
DEST="${VRC_STREAM_DEST:-/opt/vrc-stream}"
SETTINGS="$DEST/settings.env"
RTSP_PORT=""
NEW_KEY=0
OBS_IP=""
NO_SYSTEM="${VRC_STREAM_NO_SYSTEM:-0}"   # 1 = skip systemd/firewall (for testing)

while [ $# -gt 0 ]; do
  case "$1" in
    --rtsp-port) RTSP_PORT="$2"; shift 2 ;;
    --new-key)   NEW_KEY=1; shift ;;
    --obs-ip)    OBS_IP="$2"; shift 2 ;;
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

[ -r "$TEMPLATE" ] || { echo "missing $TEMPLATE" >&2; exit 1; }
mkdir -p "$DEST"

# 1. settings (kept across runs)
# The file is read with strict patterns (never sourced), so nothing in it can run as root.
STREAM_KEY=""; PUB_PASS=""; API_PASS=""; SAVED_PORT=""
getv() { grep -E "^$1=[a-z0-9]{16,64}\$" "$SETTINGS" 2>/dev/null | head -n1 | cut -d= -f2 || true; }
if [ -f "$SETTINGS" ] && [ "$NEW_KEY" = 0 ]; then
  STREAM_KEY="$(getv STREAM_KEY)"; PUB_PASS="$(getv PUB_PASS)"; API_PASS="$(getv API_PASS)"
  SAVED_PORT="$(grep -E '^RTSP_PORT_SAVED=[0-9]{1,5}$' "$SETTINGS" 2>/dev/null | head -n1 | cut -d= -f2 || true)"
fi
if [ -z "$STREAM_KEY" ] || [ -z "$PUB_PASS" ]; then STREAM_KEY="$(randstr)"; PUB_PASS="$(randstr)"; echo "generated new key and password"; fi
[ -n "$API_PASS" ] || API_PASS="$(randstr)"
RTSP_PORT="${RTSP_PORT:-${SAVED_PORT:-8554}}"
case "$RTSP_PORT" in ''|*[!0-9]*) echo "invalid port: $RTSP_PORT" >&2; exit 1 ;; esac
if [ "$RTSP_PORT" -lt 1024 ] || [ "$RTSP_PORT" -gt 65535 ] || [ "$RTSP_PORT" = 1935 ] || [ "$RTSP_PORT" = 9997 ]; then
  echo "invalid port: $RTSP_PORT (1024-65535, not 1935/9997)" >&2; exit 1
fi
# 2. MediaMTX (after the checks above, so a bad option changes nothing)
if [ ! -x "$DEST/mediamtx" ] || ! installed_version="$("$DEST/mediamtx" --version 2>/dev/null)" || [ "$installed_version" != "$MTX_VERSION" ]; then
  (
    tgz="mediamtx_${MTX_VERSION}_linux_${ARCH}.tar.gz"
    tmp="$(mktemp -d "$DEST/.mediamtx.XXXXXXXX")"
    trap 'rm -rf -- "$tmp"' EXIT
    echo "downloading MediaMTX $MTX_VERSION ($ARCH)..."
    curl -fsSL -o "$tmp/$tgz" "https://github.com/bluenviron/mediamtx/releases/download/$MTX_VERSION/$tgz"
    echo "${MTX_SHA[$ARCH]}  $tmp/$tgz" | sha256sum -c - >/dev/null || { echo "SHA256 mismatch" >&2; exit 1; }
    echo "SHA256 OK"
    tar -xzf "$tmp/$tgz" -C "$tmp" mediamtx
    install -m 0755 "$tmp/mediamtx" "$tmp/mediamtx.new"
    # Rename on the same filesystem so a running service's binary is not overwritten in place.
    mv -fT -- "$tmp/mediamtx.new" "$DEST/mediamtx"
  )
fi

umask 077
printf 'STREAM_KEY=%s\nPUB_PASS=%s\nAPI_PASS=%s\nRTSP_PORT_SAVED=%s\n' "$STREAM_KEY" "$PUB_PASS" "$API_PASS" "$RTSP_PORT" > "$SETTINGS.new"
[ "$NO_SYSTEM" = 1 ] || chown root:root "$SETTINGS.new"
chmod 600 "$SETTINGS.new"
mv -fT -- "$SETTINGS.new" "$SETTINGS"

# 3. config
STREAM_PATH="live/$STREAM_KEY"
sed -e "s#__RTSP_PORT__#$RTSP_PORT#g" \
    -e "s#__RTMP_ADDR__#:1935#g" \
    -e "s#__PUB_PASS__#$PUB_PASS#g" \
    -e "s#__API_PASS__#$API_PASS#g" \
    -e "s#__PUB_IPS__#[]#g" \
    -e "s#__STREAM_PATH__#$STREAM_PATH#g" \
    "$TEMPLATE" > "$DEST/mediamtx.yml.new"
chmod 600 "$DEST/mediamtx.yml.new"
mv -fT -- "$DEST/mediamtx.yml.new" "$DEST/mediamtx.yml"

if [ "$NO_SYSTEM" != 1 ]; then
  # 4. systemd
  id -u vrcstream >/dev/null 2>&1 || useradd --system --no-create-home --shell /usr/sbin/nologin vrcstream
  # Everything stays owned by root; the service user can only read its config.
  chown -R root:root "$DEST"; chmod 755 "$DEST"
  chgrp vrcstream "$DEST/mediamtx.yml"; chmod 640 "$DEST/mediamtx.yml"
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
NoNewPrivileges=yes
ProtectSystem=strict
ProtectHome=yes
PrivateTmp=yes

[Install]
WantedBy=multi-user.target
EOF
  systemctl daemon-reload
  systemctl enable --now vrc-stream.service
  systemctl restart vrc-stream.service

  # 5. firewall (if ufw is active)
  if command -v ufw >/dev/null && ufw status | grep -q 'Status: active'; then
    ufw allow "$RTSP_PORT/tcp" >/dev/null
    if [ -n "$OBS_IP" ]; then
      ufw allow from "$OBS_IP" to any port 1935 proto tcp >/dev/null
      ufw delete allow 1935/tcp >/dev/null 2>&1 || true   # drop the "everyone" rule left by an earlier run
      if ufw status | awk '$1 == "1935/tcp" && /ALLOW/ && /Anywhere/ { found = 1 } END { exit !found }'; then
        echo "warning: RTMP :1935 is still open to everyone. Check: ufw status numbered" >&2
      fi
    elif ufw status | awk '$1 == "1935/tcp" && /ALLOW|LIMIT/ && !/Anywhere/ { found = 1 } END { exit !found }'; then
      echo "note: keeping the existing RTMP :1935 restriction." >&2
    else ufw allow 1935/tcp >/dev/null; echo "warning: RTMP :1935 is open to everyone (unencrypted). Use --obs-ip <your IP> to restrict it." >&2; fi
  else
    echo "note: ufw is not active; open only TCP $RTSP_PORT (and 1935 for your OBS IP) in your firewall." >&2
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
