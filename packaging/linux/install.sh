#!/bin/sh
set -eu
umask 077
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
previous_protocol=$protocol
deps=
for flag in "$@"; do
    case "$flag" in
        --install-deps) deps=$flag ;;
        --local|--lan) access=$flag ;;
        --http|--https) protocol=$flag ;;
        *) echo "Usage: sudo ./install.sh [--local|--lan] [--http|--https] [--install-deps]" >&2; exit 1 ;;
    esac
done
scheme=${protocol#--}
if [ "$scheme" = http ]; then
    echo "Warning: HTTP sends passwords and session cookies without encryption." >&2
fi
for tool in systemctl runuser flock; do
    command -v "$tool" >/dev/null || { echo "Missing $tool" >&2; exit 1; }
done
root=/opt/pingdesk
data=/var/lib/pingdesk
unit=/etc/systemd/system/pingdesk.service
state=$root/update.pending
install -d -m 0755 "$root"
exec 9>"$root/installer.lock"
flock -n 9 || { echo "Another installer is running." >&2; exit 1; }
as_service() {
    runuser -u pingdesk -- "$release/PingDesk" --data "$data" "$@"
}
activate() {
    link="$root/link.$(cat /proc/sys/kernel/random/uuid)"
    ln -s "$1" "$link"
    mv -Tf "$link" "$root/current"
}
finish_record() {
    mv "$state" "$root/history.$id"
}
recover() {
    id=$(cat "$state/id")
    release=$(cat "$state/release")
    if [ -f "$data/Upgrade-$id/accepted" ]; then
        echo "Update already accepted. Keeping candidate data."
        finish_record
        return
    fi
    echo "Restoring the previous installation." >&2
    if [ -f "$unit" ] || [ -f "$state/unit" ] || systemctl cat pingdesk.service >/dev/null 2>&1; then
        # A reboot during restore must not start the candidate on the old data.
        # Restore the previous enablement only after rebinding the release.
        systemctl disable pingdesk.service
        systemctl stop pingdesk.service
    fi
    as_service --restore-update "$id"
    if [ -f "$state/current" ] && { [ ! -f "$data/PingDesk.db" ] || [ ! -s "$data/PingDesk.db" ] || [ -L "$data/PingDesk.db" ]; }; then
        echo "Previous database missing. Check the data volume before recovery." >&2
        exit 1
    fi
    if [ -f "$state/current" ]; then activate "$(cat "$state/current")"; else rm -f "$root/current"; fi
    if [ -f "$state/unit" ]; then cp -p "$state/unit" "$unit"; else rm -f "$unit"; fi
    if [ -f "$state/config" ]; then cp -p "$state/config" "$config"; else rm -f "$config"; fi
    systemctl daemon-reload
    if [ -f "$state/enabled" ]; then systemctl enable pingdesk.service; fi
    if [ -f "$state/running" ]; then
        systemctl start pingdesk.service
        as_service --check-previous "$(cat "$state/protocol")"
        echo "Previous service restored and responding."
    else
        echo "Previous installation state restored. Monitoring is stopped."
    fi
    finish_record
}
if [ -d "$state" ]; then
    recover
    echo "Recovery complete. Run the installer again to retry installation."
    exit 1
fi
existing=--new-install
if [ -L "$root/current" ]; then
    existing=--existing
    [ -x "$root/current/PingDesk" ] && [ -f "$unit" ] && id pingdesk >/dev/null || {
        echo "Check the existing service, current link and service account." >&2; exit 1; }
elif [ -e "$root/current" ] || systemctl cat pingdesk.service >/dev/null 2>&1 || { id pingdesk >/dev/null 2>&1 && [ ! -f "$root/managed-account" ]; }; then
    echo "Check for a conflicting pingdesk account, unit or directory." >&2; exit 1
fi
if [ "$existing" = --new-install ] && [ -t 0 ] && [ -t 1 ]; then
    [ -x /bin/stty ] && runuser --help | grep -q -- '--pty' || {
        echo "Interactive admin setup requires /bin/stty (coreutils) and runuser with --pty (util-linux)." >&2
        exit 1
    }
fi
sh ./dependencies.sh "$deps" 9>&-
if ! id pingdesk >/dev/null 2>&1; then
    command -v useradd >/dev/null || { echo "Missing useradd for service account creation." >&2; exit 1; }
    useradd --system --user-group --home-dir "$data" --no-create-home --shell /usr/sbin/nologin pingdesk
    touch "$root/managed-account"
fi
if [ -L "$data" ]; then echo "Refusing linked service data directory." >&2; exit 1; fi
if [ ! -d "$data" ]; then install -d -m 0700 -o pingdesk -g pingdesk "$data"; fi
[ -d /etc/default ] || install -d -m 0755 /etc/default
release=$(mktemp -d "$root/server.XXXXXXXX")
install -m 0644 App/* "$release/"
chmod 0755 "$release" "$release/PingDesk" "$release/createdump"
as_service --version
as_service --preflight "$protocol" "$existing"
id=$(tr -d '-' </proc/sys/kernel/random/uuid)
stage=$(mktemp -d "$root/prepare.XXXXXXXX")
echo "$id" > "$stage/id"
echo "$release" > "$stage/release"
printf '%s\n' "$previous_protocol" > "$stage/protocol"
if [ -L "$root/current" ]; then readlink "$root/current" > "$stage/current"; fi
if [ -f "$unit" ]; then cp -p "$unit" "$stage/unit"; fi
if [ -f "$config" ]; then cp -p "$config" "$stage/config"; fi
if systemctl is-active --quiet pingdesk.service; then touch "$stage/running"; fi
if systemctl is-enabled --quiet pingdesk.service 2>/dev/null; then touch "$stage/enabled"; fi
mv "$stage" "$state"
failed() {
    trap - EXIT HUP INT TERM
    echo "Installation failed. If recovery cannot finish, preserve $state and $data and rerun this installer." >&2
    recover
    exit 1
}
trap failed EXIT
trap 'exit 1' HUP INT TERM
if [ "$existing" = --existing ]; then
    systemctl stop pingdesk.service
    if [ -f "$state/enabled" ]; then systemctl disable pingdesk.service; fi
fi
as_service --prepare-update "$id" "$protocol" "$existing"
setup_deferred=false
if [ "$existing" = --new-install ]; then
    if [ -t 0 ] && [ -t 1 ]; then
        runuser --pty -u pingdesk -- "$release/PingDesk" --data "$data" --setup-admin-for-install "$id"
    else
        setup_deferred=true
    fi
fi
install -m 0644 pingdesk.service "$unit"
printf 'PINGDESK_ACCESS=%s\nPINGDESK_PROTOCOL=%s\n' "$access" "$protocol" > "$config"
activate "$release"
systemctl daemon-reload
systemctl enable pingdesk.service
systemctl start pingdesk.service
as_service --check-update "$id" "$protocol"
trap - EXIT HUP INT TERM
finish_record
echo "PingDesk is running at $scheme://127.0.0.1:8843/"
echo "Access: $access. Firewall rules have not been changed."
if [ "$setup_deferred" = true ]; then
    echo "If you still need a first administrator, run these commands in an interactive console or SSH session:"
    echo "  sudo systemctl stop pingdesk"
    echo "  sudo -u pingdesk /opt/pingdesk/current/PingDesk --data /var/lib/pingdesk --setup-admin"
    echo "  sudo systemctl start pingdesk"
fi
if [ "$access" = --local ]; then
    echo "From another computer, run: ssh -L 127.0.0.1:8843:127.0.0.1:8843 USER@SERVER"
    echo "Keep SSH open and visit $scheme://127.0.0.1:8843/ in your browser."
fi
