#!/bin/sh
# Run separately so package tools do not inherit install.sh's private umask.
set -eu
umask 022

fail() {
    echo "$1" >&2
    exit 1
}

check_packages() {
    missing=
    for package in libfontconfig1 fonts-dejavu-core iputils-ping "$icu" "$ssl" libgssapi-krb5-2 libstdc++6 zlib1g tzdata; do
        if ! dpkg-query -W -f='${db:Status-Status} ${Architecture}\n' "$package" 2>/dev/null |
            grep -Eq '^installed (amd64|all)$'; then
            missing="$missing $package"
        fi
    done
}

ID=
VERSION_ID=
if [ -r /etc/os-release ]; then . /etc/os-release; fi
case "$ID:$VERSION_ID" in
    ubuntu:22.04) icu=libicu70; ssl=libssl3 ;;
    ubuntu:24.04) icu=libicu74; ssl=libssl3t64 ;;
    ubuntu:26.04) icu=libicu78; ssl=libssl3t64 ;;
    *) icu= ;;
esac

if [ -n "$icu" ]; then
    command -v dpkg-query >/dev/null || fail "Install dpkg on Ubuntu to check dependencies."
    check_packages
    if [ -n "$missing" ]; then
        echo "Missing Ubuntu packages:$missing" >&2
        if [ "${1:-}" = --no-install-deps ]; then
            fail "Install the listed packages manually or rerun install.sh without --no-install-deps."
        fi
        command -v apt-get >/dev/null || fail "Install the listed packages manually, then retry."
        export DEBIAN_FRONTEND=noninteractive
        apt-get update || fail "APT update failed. Check the configured repositories and retry."
        # Intentional splitting of fixed package names from check_packages.
        # shellcheck disable=SC2086
        apt-get install -y --no-install-recommends --no-remove $missing ||
            fail "APT installation failed. Check the listed packages and retry."
        check_packages
        [ -z "$missing" ] || fail "Packages still missing after APT installation:$missing"
    fi
    command -v ping >/dev/null || fail "Missing ping. Check PATH and repair iputils-ping."
else
    echo "Automatic package installation is available on Ubuntu 22.04, 24.04 and 26.04. See README.md for manual prerequisites."
    command -v ping >/dev/null || fail "Missing ping. Install your distribution's system ping utility and retry."
fi
