#!/usr/bin/env bash
# Installs the RevSocksRelay server on Ubuntu.
#
# Usage:
#   sudo ./install-ubuntu.sh /path/to/revsocks-relay-server   (the single file itself)
#   sudo ./install-ubuntu.sh /path/to/publish/linux-x64       (the folder holding it)
set -euo pipefail

SRC="${1:-./publish/linux-x64}"

# If the single file itself was given, use its directory.
if [[ -f "$SRC" && "$(basename "$SRC")" == "revsocks-relay-server" ]]; then
  SRC="$(dirname "$SRC")"
fi

APP_DIR=/opt/revsocks-relay
CFG_DIR=/etc/revsocks-relay
SERVICE=revsocks-relay-server

if [[ $EUID -ne 0 ]]; then
  echo "Run as root: sudo $0 $SRC" >&2
  exit 1
fi

if [[ ! -f "$SRC/revsocks-relay-server" ]]; then
  echo "'$SRC/revsocks-relay-server' not found. Publish it first:" >&2
  echo "  dotnet publish src/RevSocksRelay.Server/RevSocksRelay.Server.csproj -c Release -r linux-x64 -o publish/linux-x64" >&2
  exit 1
fi

echo "==> Service account"
id -u revsocks-relay &>/dev/null || useradd --system --no-create-home --shell /usr/sbin/nologin revsocks-relay

echo "==> Files"
systemctl stop "$SERVICE" 2>/dev/null || true
mkdir -p "$APP_DIR" "$CFG_DIR"
cp -r "$SRC"/. "$APP_DIR"/
chmod +x "$APP_DIR/revsocks-relay-server"

if [[ ! -f "$CFG_DIR/server.json" ]]; then
  cp "$(dirname "$0")/server.json" "$CFG_DIR/server.json"
  echo "    created $CFG_DIR/server.json"
else
  echo "    kept existing $CFG_DIR/server.json"
fi

chown -R revsocks-relay:revsocks-relay "$APP_DIR" "$CFG_DIR"

echo "==> systemd"
cp "$(dirname "$0")/$SERVICE.service" "/etc/systemd/system/$SERVICE.service"
systemctl daemon-reload
systemctl enable "$SERVICE"
systemctl restart "$SERVICE"

sleep 2
systemctl --no-pager --lines=20 status "$SERVICE" || true

cat <<'EOF'

==> Done.

  Logs     : journalctl -u revsocks-relay-server -f
  Config   : /etc/revsocks-relay/server.json  (then: systemctl restart revsocks-relay-server)

  Firewall (if you use ufw):
    ufw allow 7000/tcp                          # agent registration port
    ufw allow 1080/tcp                          # SOCKS5 - OPEN TO EVERYONE
    # or restrict SOCKS5 to your own address instead:
    # ufw allow from <your-ip> to any port 1080 proto tcp

EOF
