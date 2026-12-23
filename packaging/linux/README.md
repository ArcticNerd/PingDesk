# PingDesk on Linux x64

Use a glibc-based x86-64 server with systemd. The reference environment is Ubuntu 24.04. The archive includes .NET and SQLite. Linux still supplies OpenSSL, ICU, the C/C++ runtime, Fontconfig, DejaVu Sans and the system ping utility. Alpine/musl and ARM are outside this build.

## Install

On Ubuntu 24.04, start in the directory containing the Linux archive and its matching checksum file.

```sh
sha256sum -c PingDesk-v1.3.2-Linux-x64.tar.gz.sha256
tar xzf PingDesk-v1.3.2-Linux-x64.tar.gz
cd PingDesk
sudo ./install.sh
```

If setup lists missing packages, review them and enter **Y** to install them. Press Enter to decline and stop setup. See [Prerequisites](#prerequisites) for unattended and manual installation.

A successful fresh install starts an HTTPS service on 127.0.0.1 port 8843. The installer creates the dedicated `pingdesk` system account, installs binaries under `/opt/pingdesk`, and enables automatic startup. The unit grants the service `CAP_NET_RAW` for ICMP. No firewall rules are changed.

Choose access and protocol independently. The installer remembers both choices in `/etc/default/pingdesk`. Omitted flags keep their previous settings on upgrade.

| Install command | Access |
| --- | --- |
| `sudo ./install.sh --local --https` | HTTPS from the server only (initial default) |
| `sudo ./install.sh --lan --https` | HTTPS on all interfaces |
| `sudo ./install.sh --lan --http` | HTTP on all interfaces |
| `sudo ./install.sh --local --http` | HTTP from the server only |

**HTTP exposes passwords, session cookies, and monitoring data to anyone able to observe the traffic.** Use HTTPS for shared access. Before using `--lan`, restrict inbound TCP 8843 to the intended client addresses at the firewall. Only one protocol listens at a time.

## Prerequisites

Setup requires `systemctl`, `runuser` and `flock`, plus `useradd` to create the service account. Provision these system tools separately.

On Ubuntu 24.04, setup checks the packages below before installing or upgrading PingDesk. If any are missing, an interactive terminal prompts for permission. Without a terminal, setup stops unless you have already authorized package installation. To authorize it in advance, run `sudo ./install.sh --local --https --install-deps` for a fresh local installation or `sudo ./install.sh --install-deps` to retain the current access settings on upgrade.

When packages are missing and you approve, setup refreshes APT indexes, requests only the missing packages and checks again. APT needs access to your configured repositories and can install additional dependencies. PingDesk rollback does not undo system package changes.

To provision the packages yourself on Ubuntu 24.04, run the following commands before setup.

```sh
sudo apt update
sudo apt install libfontconfig1 fonts-dejavu-core iputils-ping libicu74 libssl3t64 libgssapi-krb5-2 libstdc++6 zlib1g
```

On other glibc-based x64 distributions with systemd, install equivalent packages manually and omit `--install-deps`. Include the `ping` command, Fontconfig and DejaVu Sans. Setup checks for `ping` and tests the staged program before stopping a running service.

### Check PDF and PNG exports

From the extracted folder, run `./App/PingDesk --check-exports`. It renders a sample in memory without opening a database. Exit status 0 means the check passed. If it fails, check the extracted files, native libraries and fonts. Retry the check and rerun setup if it stopped.

To test an installed copy under the service account, run `sudo -u pingdesk /opt/pingdesk/current/PingDesk --check-exports`. After repairs, restart the running service with `sudo systemctl restart pingdesk` to refresh the rendering result. Administrators can check **Settings → Server health → Export readiness** for storage, rendering and CSV status. CSV report jobs only need the storage check to pass. Check write access to `/var/lib/pingdesk/Exports` and at least 256 MiB of free space.

## First login

The installer never asks for PingDesk credentials. Open the dashboard as soon as installation finishes. Anyone with access to the server's loopback port can create the first administrator until an account exists. Keep reverse proxies and shared port forwards disabled during setup.

### Open the dashboard

- **On the server**, open `https://127.0.0.1:8843/`.
- **Over SSH**, run the command below on your workstation with your SSH login and host. Leave it running and open `https://127.0.0.1:18843/` on that workstation. This works with the default `--local` setting and needs no setup code.

```sh
ssh -N -L 127.0.0.1:18843:127.0.0.1:8843 USER@SERVER
```

- **Directly over the LAN** with `--lan --https`, open `https://SERVER:8843/` using the server's name. With no accounts, opening the page generates a one-time code. On the server, read it with `sudo cat /var/lib/pingdesk/first-admin.code`. Enter it in the setup form. Keep the code private. It expires after 10 minutes and stops working after a service restart or account creation. If it expires or the service restarts, refresh the page and read the file again.

For HTTPS, compare the browser certificate's SHA-256 fingerprint with the installer output before entering credentials or a code. Stop if they differ. If you selected HTTP, substitute `http://` and use the server or SSH tunnel for first setup. Direct LAN setup requires HTTPS.

If there are no accounts, enter an administrator username (1–48 ASCII letters, digits, dots, underscores or hyphens) and a password (12–256 characters). Confirm the password and submit the form. PingDesk signs you in automatically. If accounts exist, sign in as usual. Add `127.0.0.1` to test monitoring.

### Optional offline setup

To create the first administrator in an interactive terminal instead, complete any interrupted update first. Stop the service and wait for the command to finish before restarting it.

```sh
sudo systemctl stop pingdesk
sudo -u pingdesk /opt/pingdesk/current/PingDesk --data /var/lib/pingdesk --setup-admin
sudo systemctl start pingdesk
```

The command requires exclusive access to an existing database with no accounts. Enter the username and confirm the hidden password at the prompts. After restarting, sign in with that account. For a forgotten password, see the reset instructions below.

### Shared access

For LAN users, share the server's DNS name and port. A trusted certificate matching that name can replace `/var/lib/pingdesk/server.pfx` while stopped. Use an empty-password PFX owned by pingdesk with mode 0600.

## Maintain and upgrade

```sh
sudo systemctl status pingdesk
sudo journalctl -u pingdesk -n 50
sudo -u pingdesk /opt/pingdesk/current/PingDesk --data /var/lib/pingdesk --backup-now
```

Keep the unencrypted database and backups private. Manual copies go into `/var/lib/pingdesk/Backups`. Save one off the server before updating. Extract the next archive in a new folder and rerun `sudo ./install.sh`. The installer retains data, accounts, prior program directories and protocol preferences. A successful installation or upgrade enables and starts the service, even if it was previously disabled or stopped. Plan for monitoring to resume. Refresh open dashboards after upgrading.

### Automatic backups

With devices configured, PingDesk checks about once a minute and writes `Daily.db` and `Weekly.db` in `/var/lib/pingdesk/Backups` at the first opportunity from 02:00 server time each day and each week starting Monday. Each verified copy replaces the previous copy of the same kind. Older dated backups, manual copies and upgrade backups remain on disk. Allow space for both files and a temporary full copy. Check **Settings → Server health** for both backups and errors.

Automatic backups default to on, including for upgrades with no preference. As an administrator, clear **Settings → Advanced settings → Automatic database backups** and save to stop both schedules. Existing copies stay in place. Manual and upgrade backups still work.

### If setup fails

If the installed service reports a missing database, check the data volume and permissions before restoring a verified copy. Do not create an empty file.

Setup checks the staged executable, PDF and PNG rendering, configuration, storage and certificate before stopping an existing service. Allow time for a verified database backup and migration. Monitoring and edits wait until the candidate passes its startup checks. No remote device has to answer a ping.

Before accepting new readings, setup attempts to roll back failures by restoring the unit, access settings, executable link, database and prior running and enabled states. A failed first install leaves monitoring stopped. After acceptance, setup keeps the newer database to protect new readings.

If setup was interrupted, rerun the same `sudo ./install.sh` to finish recovery. Run it again for a new update attempt. If recovery cannot finish, preserve `/opt/pingdesk/update.pending`, the entire data directory including `Backups` and `Upgrade-*`, and the release directories. Check the service status and journal before proceeding. Keep these private. Confirm sign-in, device history and a new saved ping after recovery.

### Schema 122 and recovery

Before updating, keep a verified pre-upgrade backup and its matching application package together. Upgrades from v1.3.0 or v1.3.1 keep schema 122. Earlier supported databases migrate to schema 122. Never start v1.2.0 on schema 122. It can modify some tables even though it cannot save new readings. Use `--version` for the application build and `--backup-info FILE` to check a database copy. Backup metadata distinguishes the source build from the build that created the copy. Older backups may have unknown source builds. Never restore `.partial` files.

To roll back, stop the service and preserve the entire upgraded data directory separately, including SQLite WAL and SHM files. Restore a copy of the verified pre-upgrade database as `PingDesk.db` in a clean data directory with the original permissions. Restore the matching application and service settings before restarting. Keep certificates and keys private. Verify sign-in, history and a newly saved ping. Readings collected after the backup remain only in the preserved data.

Run `sudo -u pingdesk /opt/pingdesk/current/PingDesk --backup-info /path/to/copy.db` with a readable copy. For manual rollback, preserve `/etc/default/pingdesk`, the systemd unit, the previous release directory and the `current` symlink target. Stop the service before switching back, restore the matching database with owner `pingdesk:pingdesk` and mode 0600, reload systemd and start the service.

To reset an administrator password, stop the service, run `sudo -u pingdesk /opt/pingdesk/current/PingDesk --data /var/lib/pingdesk --reset-admin admin` and start the service again. Replace the last argument with the account name.

To migrate from Windows, create a verified database backup with Backup.cmd. Stop the Linux service with `sudo systemctl stop pingdesk`. Preserve the entire existing data folder, including any SQLite WAL and SHM files, separately. Install the backup as `/var/lib/pingdesk/PingDesk.db` with owner and group pingdesk and mode 0600. Keep old WAL and SHM files out of the restored folder. Start with `sudo systemctl start pingdesk`. Use the restored accounts. Verify the new server certificate separately.

To stop monitoring and disable automatic startup without deleting data, run `sudo systemctl disable --now pingdesk`.

## Run without systemd

From the extracted folder, run `./App/PingDesk --local --http --data "$HOME/.local/share/PingDesk"` as a regular user. Press Ctrl+C to stop. For HTTPS, replace `--http` with `--https`. The system `ping` command must work for this user. Timings may include process startup overhead in this mode.
