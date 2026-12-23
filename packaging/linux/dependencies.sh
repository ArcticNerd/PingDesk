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
    for package in libfontconfig1 fonts-dejavu-core iputils-ping libicu74 libssl3t64 libgssapi-krb5-2 libstdc++6 zlib1g; do
        status=$(dpkg-query -W -f='${db:Status-Status} ${Architecture}' "$package" 2>/dev/null || :)
        case "$status" in
            'installed amd64'|'installed all') ;;
            *) missing="$missing $package" ;;
        esac
    done
}

# Only the reference distribution has a tested package mapping. On other
# systems the staged executable checks the native runtime and report rendering.
if grep -Eq '^ID=(ubuntu|"ubuntu")$' /etc/os-release &&
   grep -Eq '^VERSION_ID=(24\.04|"24\.04")$' /etc/os-release; then
    command -v dpkg-query >/dev/null || fail "Install dpkg on Ubuntu to check dependencies."
    check_packages
    if [ -n "$missing" ]; then
        echo "Missing Ubuntu packages:$missing" >&2
        command -v apt-get >/dev/null || fail "Install the listed packages manually, then retry."
        if [ "${1:-}" != --install-deps ]; then
            if [ ! -t 0 ] || [ ! -t 1 ]; then
                fail "Install them manually or rerun install.sh with --install-deps."
            fi
            printf 'Update APT indexes and install the missing packages now? [y/N] '
            read -r reply || exit 1
            case "$reply" in
                y|Y|[Yy][Ee][Ss]) ;;
                *) fail "Installation cancelled. Install the listed packages before retrying." ;;
            esac
        fi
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
    echo "Automatic package installation is available only on Ubuntu 24.04. See README.md for manual prerequisites."
    command -v ping >/dev/null || fail "Missing ping. Install your distribution's system ping utility and retry."
fi
