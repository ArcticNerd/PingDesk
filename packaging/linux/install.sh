#!/bin/sh
set -eu
cd "$(dirname "$0")"
[ "$(id -u)" = 0 ] || { echo "Run with sudo." >&2; exit 1; }
[ "$(uname -m)" = x86_64 ] && [ -d /run/systemd/system ] || {
    echo "Requires x86-64 Linux with systemd." >&2; exit 1;
}
[ -x App/PingDesk ] && [ -f App/libe_sqlite3.so ] || {
    echo "Extract the full Linux tar.gz with tar first." >&2; exit 1;
}
config=/etc/default/pingdesk
access=--local
protocol=--https
if [ -f "$config" ]; then
    if grep -qx 'PINGDESK_ACCESS=--lan' "$config"; then access=--lan; fi
    if grep -qx 'PINGDESK_PROTOCOL=--http' "$config"; then protocol=--http; fi
fi
for flag in "$@"; do
    case "$flag" in
        --local|--lan) access=$flag ;;
        --http|--https) protocol=$flag ;;
        *) echo "Usage: sudo ./install.sh [--local|--lan] [--http|--https]" >&2; exit 1 ;;
    esac
done
scheme=${protocol#--}
if [ "$scheme" = http ]; then
    echo "Warning: HTTP sends passwords and session cookies without encryption." >&2
fi
for tool in curl openssl systemctl; do
    command -v "$tool" >/dev/null || { echo "Missing $tool" >&2; exit 1; }
done
root=/opt/pingdesk
unit=/etc/systemd/system/pingdesk.service
if [ ! -L "$root/current" ] && { id pingdesk >/dev/null 2>&1 || systemctl cat pingdesk.service >/dev/null 2>&1; }; then
    echo "Existing pingdesk account or unit. Check for a conflicting installation." >&2; exit 1
fi
if ! id pingdesk >/dev/null 2>&1; then
    useradd --system --user-group --home-dir /var/lib/pingdesk --no-create-home --shell /usr/sbin/nologin pingdesk
fi
install -d -m 0755 "$root"
[ -d /etc/default ] || install -d -m 0755 /etc/default
release=$(mktemp -d "$root/server.XXXXXXXX")
install -m 0644 App/* "$release/"
chmod 0755 "$release" "$release/PingDesk" "$release/createdump"
install -m 0644 pingdesk.service "$unit"
printf 'PINGDESK_ACCESS=%s\nPINGDESK_PROTOCOL=%s\n' "$access" "$protocol" > "$config"
systemctl daemon-reload
systemctl stop pingdesk.service
ln -sfn "$release" "$root/current"
systemctl enable pingdesk.service
systemctl start pingdesk.service
for attempt in $(seq 1 30); do
    if systemctl is-active --quiet pingdesk.service && curl --noproxy '*' -kfs --max-time 2 "$scheme://127.0.0.1:8843/api/who" >/dev/null; then
        echo "PingDesk is running at $scheme://127.0.0.1:8843/"
        echo "Access: $access. Firewall rules have not been changed."
        if [ "$scheme" = https ]; then
            echo "Verify this SHA-256 fingerprint before signing in:"
            openssl pkcs12 -in /var/lib/pingdesk/server.pfx -passin pass: -clcerts -nokeys | openssl x509 -noout -fingerprint -sha256
        fi
        exit 0
    fi
    sleep 1
done
echo "Startup failed. Check journalctl -u pingdesk.service." >&2
exit 1
