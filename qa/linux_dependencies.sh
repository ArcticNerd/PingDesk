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
        fonts-dejavu-core) exit 1 ;;
        libicu74) echo 'installed i386'; exit ;;
    esac
fi
echo 'installed amd64'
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
reject install.sh --local --https
grep -F 'Missing Ubuntu packages: fonts-dejavu-core libicu74' out
grep -F -- '--install-deps' out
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

# script supplies a terminal to both stdin and stdout for prompt tests.
if printf '\n' | SHELL=/bin/sh PATH="$tmp/bin" /usr/bin/script -qec 'sh dependencies.sh' /dev/null >out; then exit 1; fi
grep -F 'Installation cancelled' out
[ ! -e apt.log ]
printf 'yes\n' | SHELL=/bin/sh PATH="$tmp/bin" /usr/bin/script -qec 'sh dependencies.sh' /dev/null >out
grep -Fx 'install -y --no-install-recommends --no-remove fonts-dejavu-core libicu74' apt.log
rm apt.log
PATH="$tmp/bin" sh dependencies.sh --install-deps
[ ! -e apt.log ]
rm ready
reject install.sh --install-deps --lan --https
# Fake useradd fails immediately after successful package installation.
[ -e ready ]
[ ! -e root/update.pending ]
rm queries apt.log ready
echo 'ID=debian' > os-release
PATH="$tmp/bin" sh dependencies.sh --install-deps
rm bin/ping
reject dependencies.sh --install-deps
grep -F 'Missing ping' out
[ ! -e queries ] && [ ! -e apt.log ] || exit 1
echo 'Linux dependency checks passed.'
