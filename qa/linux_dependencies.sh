#!/bin/sh
# Run without sudo. The installer sees only disposable paths and allowlisted tools.
set -eu
cd "$(dirname "$0")/../packaging/linux"
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
sed 's|/etc/os-release|./os-release|g' dependencies.sh > "$tmp/dependencies.sh"
sed -e 's|/run/systemd/system|./system|g' -e 's|/opt/pingdesk|./root|g' \
    -e 's|/var/lib/pingdesk|./data|g' -e 's|/etc/default|./defaults|g' \
    -e 's|/etc/systemd/system|./system|g' install.sh > "$tmp/install.sh"
cd "$tmp"
mkdir bin system defaults App root
for tool in sh dirname grep install flock cat mv uname; do
    ln -s "$(command -v "$tool")" "bin/$tool"
done
ln -s /bin/true App/PingDesk
touch App/libe_sqlite3.so
ln -s /bin/true bin/ping
ln -s /bin/false bin/systemctl
ln -s /bin/false bin/runuser
ln -s /bin/false bin/useradd
cat > bin/id <<'EOF'
#!/bin/sh
[ "$1" = -u ] && echo 0
EOF
cat > bin/dpkg-query <<'EOF'
#!/bin/sh
echo "$3" >> queries
if [ ! -f ready ]; then
    case "$3" in
        fonts-dejavu-core|tzdata) exit 1 ;;
        libicu*) echo 'installed i386'; exit ;;
    esac
fi
case "$3" in
    fonts-dejavu-core|tzdata) echo 'installed all' ;;
    libicu*) printf 'installed i386\ninstalled amd64\n' ;;
    *) echo 'installed amd64' ;;
esac
EOF
cat > bin/apt-get <<'EOF'
#!/bin/sh
echo "$*" >> apt.log
[ "$DEBIAN_FRONTEND" = noninteractive ] || exit 2
[ "$1" != "${FAIL_AT:-}" ] || exit 3
if [ "$1" = install ] && [ "${FAIL_AT:-}" != recheck ]; then : > ready; fi
EOF
chmod +x bin/id bin/dpkg-query bin/apt-get
printf 'ID=ubuntu\nVERSION_ID="24.04"\n' > os-release

reject() {
    if PATH="$tmp/bin" /bin/sh "$@" </dev/null >out 2>&1; then
        echo "Unexpected success: $*" >&2
        exit 1
    fi
}
reject install.sh --no-install-deps
grep -F 'Missing Ubuntu packages: fonts-dejavu-core libicu74 tzdata' out
grep -F 'Install the listed packages manually' out
[ ! -e apt.log ] && [ ! -e root/update.pending ] || exit 1

# An already accepted update must finish recovery before any package work.
mkdir -p root/update.pending data/Upgrade-test
echo test >root/update.pending/id
echo release >root/update.pending/release
touch data/Upgrade-test/accepted
rm queries
reject install.sh --install-deps
grep -F 'Recovery complete' out
[ -d root/history.test ] && [ ! -e queries ] && [ ! -e apt.log ] || exit 1

for stage in update install recheck; do
    FAIL_AT=$stage reject dependencies.sh --install-deps
    case "$stage" in
        update) grep 'APT update failed' out; [ "$(cat apt.log)" = update ] ;;
        install) grep 'APT installation failed' out ;;
        recheck) grep 'still missing' out ;;
    esac
    rm apt.log
done

for version in 22.04 24.04 26.04; do
    case "$version" in
        22.04) icu=libicu70; ssl=libssl3 ;;
        24.04) icu=libicu74; ssl=libssl3t64 ;;
        26.04) icu=libicu78; ssl=libssl3t64 ;;
    esac
    printf 'ID=ubuntu\nVERSION_ID="%s"\n' "$version" >os-release
    rm -f queries
    PATH="$tmp/bin" sh dependencies.sh </dev/null
    printf '%s\n' update "install -y --no-install-recommends --no-remove fonts-dejavu-core $icu tzdata" >expected
    cmp expected apt.log
    grep -Fx "$ssl" queries
    rm apt.log
    PATH="$tmp/bin" sh dependencies.sh --no-install-deps
    [ ! -e apt.log ]
    rm ready
done
# The compatibility flag still works for a caller with a terminal.
SHELL=/bin/sh PATH="$tmp/bin" /usr/bin/script -qec 'sh dependencies.sh --install-deps' /dev/null </dev/null >out
[ -f ready ]
rm ready apt.log
reject install.sh
# Fake useradd fails immediately after successful package installation.
[ -e ready ]
[ ! -e root/update.pending ]
rm queries apt.log ready
printf 'ID=ubuntu\nVERSION_ID="25.10"\n' >os-release
PATH="$tmp/bin" sh dependencies.sh
echo 'ID=debian' > os-release
PATH="$tmp/bin" sh dependencies.sh --install-deps
rm bin/ping
reject dependencies.sh --install-deps
grep -F 'Missing ping' out
[ ! -e queries ] && [ ! -e apt.log ] || exit 1
# Complete fresh installs with a fake service manager and account.
# Neither a terminal nor redirected input should change the service commands.
ln -s /bin/true bin/ping
for tool in chmod mktemp tr ln touch cp readlink; do
    ln -s "$(command -v "$tool")" "bin/$tool"
done
touch App/createdump pingdesk.service
rm bin/systemctl bin/runuser bin/useradd
ln -s /bin/true bin/useradd
cat >bin/systemctl <<'EOF'
#!/bin/sh
case "$1" in daemon-reload|enable|start|stop) exit 0 ;; *) exit 1 ;; esac
EOF
cat >bin/runuser <<'EOF'
#!/bin/sh
echo "$*" >>calls
[ "$1 $2 $3" = "-u pingdesk --" ] || exit 1
[ "$5 $6" = "--data ./data" ] || exit 1
echo "$7" >>commands
EOF
cat >bin/id <<'EOF'
#!/bin/sh
if [ "$1" = -u ]; then echo 0; else [ -L root/current ]; fi
EOF
chmod +x bin/systemctl bin/runuser
printf '%s\n' --version --preflight --prepare-update --check-update >expected
for mode in terminal unattended local upgrade missing; do
    mkdir "$mode" "$mode/system" "$mode/defaults" "$mode/data" "$mode/root"
    cp -r App install.sh dependencies.sh os-release pingdesk.service "$mode/"
    (
        cd "$mode"
        access=--lan
        scheme=http
        case "$mode" in
            terminal)
                scheme=https
                SHELL=/bin/sh PATH="$tmp/bin" /usr/bin/script -qec 'sh install.sh --lan --https' /dev/null </dev/null >out || { cat out; exit 1; }
                ;;
            unattended) PATH="$tmp/bin" sh install.sh </dev/null >out ;;
            local)
                access=--local
                PATH="$tmp/bin" sh install.sh --local --http </dev/null >out ;;
            upgrade|missing)
                access=--local
                scheme=https
                ln -s ../App root/current
                touch system/pingdesk.service
                if [ "$mode" = upgrade ]; then
                    printf 'PINGDESK_ACCESS=--local\nPINGDESK_PROTOCOL=--https\n' >defaults/pingdesk
                fi
                PATH="$tmp/bin" sh install.sh </dev/null >out
                grep -F -- '--preflight --https --existing' calls
                ;;
        esac
        host=SERVER
        if [ "$access" = --local ]; then host=127.0.0.1; fi
        grep -F "$scheme://$host:8843/" out
        grep -Fx "PINGDESK_ACCESS=$access" defaults/pingdesk
        grep -Fx "PINGDESK_PROTOCOL=--$scheme" defaults/pingdesk
        grep -F 'Create the first administrator' out
        cmp ../expected commands
        if grep -E -- 'first-admin.code|ssh -|--pty|--setup-admin|Administrator (username|password)' calls out; then exit 1; fi
    )
done
echo 'Linux dependency and browser setup checks passed.'
