# PingDesk on Linux x64

Use a glibc-based x86-64 server with systemd. The reference environment is Ubuntu 24.04. The archive includes .NET and SQLite. Linux still supplies OpenSSL, ICU, the C/C++ runtime, and the system ping utility. Alpine/musl and ARM are outside this build.

## Install

On Ubuntu 24.04, start in the directory containing the Linux archive and its matching checksum file.

```sh
sha256sum -c PingDesk-v1.3.0-Linux-x64.tar.gz.sha256
sudo apt install libfontconfig1 fonts-dejavu-core curl openssl iputils-ping libicu74 libssl3t64 libgssapi-krb5-2 libstdc++6 zlib1g
tar xzf PingDesk-v1.3.0-Linux-x64.tar.gz
cd PingDesk
sudo ./install.sh
```

This starts an HTTPS service on 127.0.0.1 port 8843. The installer creates the dedicated `pingdesk` system account, installs binaries under `/opt/pingdesk`, and enables automatic startup. The unit grants the service `CAP_NET_RAW` for ICMP. No firewall rules are changed.

Choose access and protocol independently. The installer remembers both choices in `/etc/default/pingdesk`. Omitted flags keep their previous settings on upgrade.

| Install command | Access |
| --- | --- |
| `sudo ./install.sh --local --https` | HTTPS from the server only (initial default) |
| `sudo ./install.sh --lan --https` | HTTPS on all interfaces |
| `sudo ./install.sh --lan --http` | HTTP on all interfaces |
| `sudo ./install.sh --local --http` | HTTP from the server only |

**HTTP exposes passwords, session cookies, and monitoring data to anyone able to observe the traffic.** Use HTTPS for shared access. Before using `--lan`, restrict inbound TCP 8843 to the intended client addresses at the firewall. Only one protocol listens at a time.

## First login

Open `https://127.0.0.1:8843/` on the server. For a headless server, forward the loopback port from your workstation with `ssh -N -L 18843:127.0.0.1:8843 user@server` and open `https://127.0.0.1:18843/` on the workstation. Substitute `http://` if you selected HTTP.

For HTTPS, compare the browser certificate's SHA-256 fingerprint with the installer output. Stop if they differ. Create the first administrator locally, then add `127.0.0.1` to test monitoring. For LAN users, share the server's DNS name and port. A trusted certificate matching that name can replace `/var/lib/pingdesk/server.pfx` while stopped. Use an empty-password PFX owned by pingdesk with mode 0600.

## Maintain and upgrade

```sh
sudo systemctl status pingdesk
sudo journalctl -u pingdesk -n 50
sudo -u pingdesk /opt/pingdesk/current/PingDesk --data /var/lib/pingdesk --backup-now
```

Keep the unencrypted database and backups private. Manual copies go into `/var/lib/pingdesk/Backups`. Save one off the server before updating. Extract the next archive in a new folder and rerun `sudo ./install.sh`. The installer retains data, accounts, prior program directories and protocol preferences.

### If setup fails

Setup checks the staged executable, configuration, storage and certificate before stopping an existing service. Allow time for a verified database backup and migration. Monitoring and edits wait until the candidate passes its startup checks. No remote device has to answer a ping.

Before accepting new readings, setup attempts to roll back failures by restoring the unit, access settings, executable link, database and prior running and enabled states. A failed first install leaves monitoring stopped. After acceptance, setup keeps the newer database to protect new readings.

If setup was interrupted, rerun the same `sudo ./install.sh` to finish recovery. Run it again for a new update attempt. If recovery cannot finish, preserve `/opt/pingdesk/update.pending`, the entire data directory including `Backups` and `Upgrade-*`, and the release directories. Check the service status and journal before proceeding. Keep these private. Confirm sign-in, device history and a new saved ping after recovery.

### Schema 122 and recovery

Before updating, keep a verified pre-upgrade backup and its matching application package together. PingDesk v1.3.0 migrates databases to schema 122. Never start v1.2.0 on schema 122. It can modify some tables even though it cannot save new readings. Use `--version` for the application build and `--backup-info FILE` to check a database copy. Backup metadata distinguishes the source build from the build that created the copy. Older backups may have unknown source builds. Never restore `.partial` files.

To roll back, stop the service and preserve the entire upgraded data directory separately, including SQLite WAL and SHM files. Restore a copy of the verified pre-upgrade database as `PingDesk.db` in a clean data directory with the original permissions. Restore the matching application and service settings before restarting. Keep certificates and keys private. Verify sign-in, history and a newly saved ping. Readings collected after the backup remain only in the preserved data.

Run `sudo -u pingdesk /opt/pingdesk/current/PingDesk --backup-info /path/to/copy.db` with a readable copy. For manual rollback, preserve `/etc/default/pingdesk`, the systemd unit, the previous release directory and the `current` symlink target. Stop the service before switching back, restore the matching database with owner `pingdesk:pingdesk` and mode 0600, reload systemd and start the service.

To reset an administrator password, stop the service, run `sudo -u pingdesk /opt/pingdesk/current/PingDesk --data /var/lib/pingdesk --reset-admin admin` and start the service again. Replace the last argument with the account name.

To migrate from Windows, create a verified database backup with Backup.cmd. Stop the Linux service with `sudo systemctl stop pingdesk`. Preserve the entire existing data folder, including any SQLite WAL and SHM files, separately. Install the backup as `/var/lib/pingdesk/PingDesk.db` with owner and group pingdesk and mode 0600. Keep old WAL and SHM files out of the restored folder. Start with `sudo systemctl start pingdesk`. Use the restored accounts. Verify the new server certificate separately.

To stop monitoring and disable automatic startup without deleting data, run `sudo systemctl disable --now pingdesk`.

## Run without systemd

From the extracted folder, run `./App/PingDesk --local --http --data "$HOME/.local/share/PingDesk"` as a regular user. Press Ctrl+C to stop. For HTTPS, replace `--http` with `--https`. The system `ping` command must work for this user. Timings may include process startup overhead in this mode.
