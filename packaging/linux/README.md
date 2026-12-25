# PingDesk on Linux x64

Use a glibc-based x86-64 server with systemd. Automatic package installation supports Ubuntu 22.04, 24.04 and 26.04. The archive includes .NET, SQLite and third-party notices. React dependency notices are in the embedded dashboard HTML source. Linux still supplies OpenSSL, ICU, the C/C++ runtime, Fontconfig, DejaVu Sans and the system ping utility. Alpine/musl and ARM are outside this build.

## Install

Start in the directory containing the Linux archive and its matching checksum file. **Restrict inbound TCP 8843 to trusted clients before installation.** A fresh install listens on all interfaces, and the first person to submit valid credentials becomes administrator.

```sh
sha256sum -c PingDesk-v1.4.2-Linux-x64.tar.gz.sha256
tar xzf PingDesk-v1.4.2-Linux-x64.tar.gz
cd PingDesk
sudo ./install.sh
```

Keep `BuildManifest.json` from the extracted folder with the package. Compare its identity with `./App/PingDesk --version` from that folder.

Open **`http://SERVER:8843/`** from your workstation. Replace SERVER with the server's hostname or IP address. Create your administrator account in the browser. To use HTTPS from the start, run `sudo ./install.sh --https` instead. To restrict access to the server itself, use `--local`.

The installer creates the dedicated `pingdesk` system account, installs binaries under `/opt/pingdesk`, and enables automatic startup. The unit grants the service `CAP_NET_RAW` for ICMP. No firewall rules are changed.

Choose access and protocol independently. The installer remembers both choices in `/etc/default/pingdesk`. Omitted flags keep their previous settings on upgrade.

| Install command | Access |
| --- | --- |
| `sudo ./install.sh --local --https` | HTTPS from the server only |
| `sudo ./install.sh --lan --https` | HTTPS on all interfaces |
| `sudo ./install.sh --lan --http` | HTTP on all interfaces (fresh default) |
| `sudo ./install.sh --local --http` | HTTP from the server only |

**HTTP exposes passwords, session cookies, and monitoring data to anyone able to observe the traffic.** Use HTTPS for shared access. Before using `--lan`, restrict inbound TCP 8843 to the intended client addresses at the firewall. Only one protocol listens at a time.

## Prerequisites

Setup requires `systemctl`, `runuser` and `flock`, plus `useradd` to create the service account. Provision these system tools separately.

On supported Ubuntu versions, setup checks packages before installing or upgrading PingDesk. When anything is missing it automatically updates APT indexes, installs the missing packages without a prompt and checks again. This requires access to the configured repositories. APT may add dependencies. PingDesk rollback does not undo system package changes.

Use `sudo ./install.sh --no-install-deps` to manage packages yourself. If any are missing, setup lists them and stops before staging the service. The previous `--install-deps` flag still works.

All three releases require `libfontconfig1`, `fonts-dejavu-core`, `iputils-ping`, `libgssapi-krb5-2`, `libstdc++6`, `zlib1g` and `tzdata`, plus these runtime packages. Keep the timezone database current so the service can render named zones and daylight-saving transitions.

| Ubuntu | ICU | OpenSSL |
| --- | --- | --- |
| 22.04 | `libicu70` | `libssl3` |
| 24.04 | `libicu74` | `libssl3t64` |
| 26.04 | `libicu78` | `libssl3t64` |

On other glibc-based x64 distributions with systemd, install equivalent packages manually and omit `--install-deps`. Include the `ping` command, Fontconfig and DejaVu Sans. Setup checks for `ping` and tests the staged program before stopping a running service.

### Check PDF and PNG exports

From the extracted folder, run `./App/PingDesk --check-exports`. It renders a sample in memory without opening a database. Exit status 0 means the check passed. If it fails, check the extracted files, native libraries and fonts. Retry the check and rerun setup if it stopped.

To test an installed copy under the service account, run `sudo -u pingdesk /opt/pingdesk/current/PingDesk --check-exports`. After repairs, restart the running service with `sudo systemctl restart pingdesk` to refresh the rendering result. Administrators can check **System → Export readiness** for storage, rendering and CSV status. CSV report jobs only need the storage check to pass. Check write access to `/var/lib/pingdesk/Exports` and at least 256 MiB of free space.

### Tune live alerts

In **Advanced settings**, set **Consecutive pings before warning or critical** on the server, a group or a device. The range is 1–100 and the default for new and upgraded installations is 3. Latency alerts require consecutive replies above the relevant threshold. Loss alerts require consecutive network failures and the corresponding rolling loss. **Misses before offline** is separate and **Offline** takes precedence. The **Up** timer carries across isolated losses, monitoring pauses and service restarts. Confirmed offline resets it and the next reply starts it again. Elapsed time can include periods of unknown reachability.

Editing a device's details preserves its saved interval. Server warning and interval overrides in **Advanced settings** take precedence over the basic settings until cleared.

### Use report and outage views

Use **Export report** from a graph and select **Period shown in dashboard** to keep that period. Files and previews use your browser's time zone by default, even on a remote server. Choose UTC or Custom to change the output. Custom accepts a named zone such as `Europe/London`. Date inputs stay in browser local time. An edited **Custom** bound inside a repeated local hour can select the earlier occurrence. Use bounds outside the repeated hour and export with numeric offsets to distinguish the readings.

Report data comes from the database when generation begins, so readings saved after the graph loaded can appear in the file. Ping filters apply to combined CSV, per-device CSV and the individual ping tables in PDF reports. Charts break lines across empty or interrupted buckets and mark the type of interruption. A bucket with both replies and an interruption can still show its measured point.

Outage pages keep the same period and rows while you page. Choose **Refresh** for new incidents or after the view expires at 15 minutes. Lists and timelines show up to 10,000 recent incidents and include the exact count. When an outage report exceeds 10,000 matches, choose a shorter period or fewer devices.

## First login

Open the URL printed by the installer using your server's name or address for SERVER. For a local-only installation, use `127.0.0.1` on the server. Both HTTP and HTTPS accept the same form. No terminal access or code is needed. For HTTPS, verify the certificate fingerprint before entering credentials.

If there are no accounts, enter an administrator username (1–48 ASCII letters, digits, dots, underscores or hyphens) and a password (12–256 characters). Confirm the password and submit the form. PingDesk signs you in automatically. If accounts exist, sign in as usual. On **Dashboard**, enter `127.0.0.1`, choose **Add devices** and select **Start monitoring** to test monitoring.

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

## Compare devices

Open a device graph and choose **Compare** to add up to seven more devices. Drag to zoom into a shared time range. PNG and PDF comparison panels display up to eight devices. In Ping history, choose **Network failures** to isolate missed replies.

## Maintain and upgrade

```sh
sudo systemctl status pingdesk
sudo journalctl -u pingdesk -n 50
sudo -u pingdesk /opt/pingdesk/current/PingDesk --data /var/lib/pingdesk --backup-now
```

Keep the unencrypted database and backups private. Manual copies go into `/var/lib/pingdesk/Backups`. Save one off the server before updating. Extract the next archive in a new folder and rerun `sudo ./install.sh`. The installer retains data, accounts, prior program directories and protocol preferences. A successful installation or upgrade enables and starts the service, even if it was previously disabled or stopped. Plan for monitoring to resume. Refresh open dashboards to load the updated React interface. Check the reported build under **System → Storage and service → Build identity** and confirm a new reading has been saved.

### Automatic backups

With devices configured, PingDesk checks about once a minute and writes `Daily.db` and `Weekly.db` in `/var/lib/pingdesk/Backups` at the first opportunity from 02:00 server time each day and each week starting Monday. Each verified copy replaces the previous copy of the same kind. Older dated backups, manual copies and upgrade backups remain on disk. Allow space for both files and a temporary full copy. Check **System → Storage and service** for both backups and errors.

Automatic backups default to on, including for upgrades with no preference. As an administrator, clear **Automatic database backups** under **Settings → Server defaults** and select **Save changes** to stop both schedules. Existing copies stay in place. Manual and upgrade backups still work.

### If setup fails

If the installed service reports a missing database, check the data volume and permissions before restoring a verified copy. Do not create an empty file.

Setup checks the staged executable, PDF and PNG rendering, configuration, storage and certificate before stopping an existing service. Allow time for a verified database backup and migration. Monitoring and edits wait until the candidate passes its startup checks. No remote device has to answer a ping.

Before accepting new readings, setup attempts to roll back failures by restoring the unit, access settings, executable link, database and prior running and enabled states. A failed first install leaves monitoring stopped. After acceptance, setup keeps the newer database to protect new readings.

If setup was interrupted, rerun the same `sudo ./install.sh` to finish recovery. Run it again for a new update attempt. If recovery cannot finish, preserve `/opt/pingdesk/update.pending`, the entire data directory including `Backups` and `Upgrade-*`, and the release directories. Check the service status and journal before proceeding. Keep these private. Confirm sign-in, device history and a new saved ping after recovery.

### Schema 122 and recovery

Before updating, keep a verified pre-upgrade backup and its matching application package together. Upgrades from v1.3.0 through v1.4.1 keep schema 122. Saved devices, accounts and retained history carry forward. Upgrades from v1.3.8, v1.4.0 and v1.4.1 also preserve the device reachability timer. Earlier supported databases migrate to schema 122. Never start v1.2.0 on schema 122. It can modify some tables even though it cannot save new readings. Use `--version` for the application build and `--backup-info FILE` to check a database copy. Backup metadata distinguishes the source build from the build that created the copy. Older backups may have unknown source builds. Never restore `.partial` files.

To roll back, stop the service and preserve the entire upgraded data directory separately, including SQLite WAL and SHM files. Restore a copy of the verified pre-upgrade database as `PingDesk.db` in a clean data directory with the original permissions. Restore the matching application and service settings before restarting. Keep certificates and keys private. Verify sign-in, history and a newly saved ping. Readings collected after the backup remain only in the preserved data.

Run `sudo -u pingdesk /opt/pingdesk/current/PingDesk --backup-info /path/to/copy.db` with a readable copy. For manual rollback, preserve `/etc/default/pingdesk`, the systemd unit, the previous release directory and the `current` symlink target. Stop the service before switching back, restore the matching database with owner `pingdesk:pingdesk` and mode 0600, reload systemd and start the service.

To reset an administrator password, stop the service, run `sudo -u pingdesk /opt/pingdesk/current/PingDesk --data /var/lib/pingdesk --reset-admin admin` and start the service again. Replace the last argument with the account name.

To migrate from Windows, create a verified database backup with Backup.cmd. Stop the Linux service with `sudo systemctl stop pingdesk`. Preserve the entire existing data folder, including any SQLite WAL and SHM files, separately. Install the backup as `/var/lib/pingdesk/PingDesk.db` with owner and group pingdesk and mode 0600. Keep old WAL and SHM files out of the restored folder. Start with `sudo systemctl start pingdesk`. Use the restored accounts. Verify the new server certificate separately.

To stop monitoring and disable automatic startup without deleting data, run `sudo systemctl disable --now pingdesk`.

## Run without systemd

From the extracted folder, run `./App/PingDesk --local --http --data "$HOME/.local/share/PingDesk"` as a regular user. Press Ctrl+C to stop. For HTTPS, replace `--http` with `--https`. The system `ping` command must work for this user. Timings may include process startup overhead in this mode.

If **System → History cleanup** shows retention clock lag, verify the server clock and review
the retention procedure in the release README before advancing cleanup.
An incorrect clock can cause permanent deletion of retained measurements.
