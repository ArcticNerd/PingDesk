# PingDesk

Monitor network devices from one Windows or Linux server and review the results in a browser. PingDesk keeps checking devices when everyone closes the dashboard. When a connection drops, you can see when it happened, how long it lasted, and whether other devices dropped at the same time.

## Download PingDesk v1.3.2

**Upgrading from v1.3.0 or v1.3.1?** The database stays on schema 122. Save a verified backup before upgrading and refresh open dashboards afterward.

**Upgrading from v1.2.0?** PingDesk v1.3.2 migrates the database to **schema 122**. Keep the previous package and a verified pre-upgrade backup together. Never run v1.2.0 against schema 122. It can modify some tables even though it cannot save new readings. Restore the matching pre-upgrade copy before starting the older service.

| Platform | Download | Verify | Install |
| --- | --- | --- | --- |
| Windows Server x64 | **[Windows ZIP](https://github.com/ArcticNerd/PingDesk/releases/download/v1.3.2/PingDesk-v1.3.2-Windows-x64.zip)** | [SHA-256](https://github.com/ArcticNerd/PingDesk/releases/download/v1.3.2/PingDesk-v1.3.2-Windows-x64.zip.sha256) | [Windows guide](https://github.com/ArcticNerd/PingDesk/blob/v1.3.2/packaging/START%20HERE.txt) |
| Linux x64 with systemd | **[Linux tar.gz](https://github.com/ArcticNerd/PingDesk/releases/download/v1.3.2/PingDesk-v1.3.2-Linux-x64.tar.gz)** | [SHA-256](https://github.com/ArcticNerd/PingDesk/releases/download/v1.3.2/PingDesk-v1.3.2-Linux-x64.tar.gz.sha256) | [Linux guide](https://github.com/ArcticNerd/PingDesk/blob/v1.3.2/packaging/linux/README.md) |

Both packages include .NET and SQLite. Download the archive for your server and extract it in full. GitHub’s **Source code** archives are for developers.

**[Release notes](https://github.com/ArcticNerd/PingDesk/releases/tag/v1.3.2)** · [Windows upgrade guide](https://github.com/ArcticNerd/PingDesk/blob/v1.3.2/packaging/START%20HERE.txt) · [Linux upgrade guide](https://github.com/ArcticNerd/PingDesk/blob/v1.3.2/packaging/linux/README.md#maintain-and-upgrade)

## How AI was used

**PingDesk was created largely with AI.** The project maintainer chose the features and guided development. AI wrote much of the application code, tests, packaging scripts and documentation. Please [report issues](https://github.com/ArcticNerd/PingDesk/issues) with the PingDesk version and operating system, and remove private network details from any examples.

## Screenshots

These screenshots show PingDesk v1.2.0 with fictional devices, example addresses and simulated readings.

### Dashboard

Guest Wi-Fi shows a latency warning, while Patio Wi-Fi has stopped replying. Select a device to investigate.

![PingDesk dashboard with 13 healthy devices, two warnings, and one offline device](docs/screenshots/dashboard.png)

### Compare two devices

Guest Wi-Fi peaks above 90 ms while the edge router stays below 10 ms. Drag across a spike to zoom in.

![Five-minute graph comparing Guest Wi-Fi in teal with the edge router in purple](docs/screenshots/comparison.png)

### Ping history

Check each response around the spike. Select **View graph** to jump back to that moment.

![Individual Guest Wi-Fi readings with high latency highlighted and a View graph link on each row](docs/screenshots/history.png)

### Bulk editing and device activity

| Change thresholds on four devices | Review a device’s notes and activity |
| --- | --- |
| ![Bulk editor with latency, missed replies and interval selected](docs/screenshots/bulk-edit.png) | ![Guest Wi-Fi details and a timestamped maintenance note](docs/screenshots/activity.png) |

### Export reports

Choose the devices, time range and report sections. Here, four access points share one PDF report and a CSV summary.

![Export options for four devices over the last hour with Preview PDF and Export report buttons](docs/screenshots/export.png)

## What’s new in v1.3.2

Create your first administrator in the browser after installation. The Linux installer no longer asks for credentials, even in an interactive terminal. Existing users sign in as usual.

- **On the server or through an SSH tunnel**, enter a username, password and confirmation. PingDesk signs you in automatically after setup.
- **Over a direct LAN connection**, use HTTPS and enter the one-time code from the server as well. Open the page first to generate it. See [First setup over the LAN](#first-setup-over-the-lan).

## Features introduced in v1.3.1

- **Linux prerequisites.** On Ubuntu 24.04, setup lists missing packages and asks before installing them. Press Enter to decline. Use `--install-deps` to authorize installation in advance.
- **PDF and PNG checks.** Both installers test rendering before stopping a running service. Administrators can check storage, rendering and CSV in **Settings → Server health → Export readiness**. To test rendering alone, run `.\App\PingDesk.exe --check-exports` on Windows or `./App/PingDesk --check-exports` on Linux from the extracted folder.
- **Database and account safeguards.** Installed services refuse to start if their database is missing. Startup and backup checks catch more invalid settings and storage layouts. Creating an account in the dashboard rejects a duplicate username. Password replacement is a separate action.
- **Offline setup.** The optional `--setup-admin` command creates the first administrator with the service stopped. See the [Linux guide](packaging/linux/README.md#optional-offline-setup).

- **Automatic backups.** With devices configured, the server keeps one `Backups/Daily.db` and one `Backups/Weekly.db`. Each verified replacement overwrites its own file at the first opportunity from 02:00 server time each day or week starting Monday. Older dated files stay in place. Backups default to on for new and upgraded installations without a saved preference. Administrators can clear **Settings → Advanced settings → Automatic database backups** and save. This keeps existing files and allows manual and upgrade backups. Check **Settings → Server health** for both schedules and any errors.
- **Windows upgrades.** Set a disabled service to Manual before upgrading. Setup briefly starts a stopped service to validate it, then leaves it stopped. It checks the installer-managed firewall rule and preserves configured service recovery actions.

## Configure devices and export reports

### Track upstream outages

Open a device’s **⋯** menu and choose a **Parent device**. A device can have one parent and multiple dependants. Parents can be in other groups. A failed device with an offline ancestor appears in purple. Checks continue independently for every device. The outage list shows a possible upstream device when incidents overlap. This uses the current dependency tree, so verify the cause before taking action.

### Tune monitoring

Use **Advanced settings** in Settings, the group editor or a device’s menu. Set warning and critical latency, warning and critical loss, consecutive misses before offline, and timeout. Groups can also set the default interval. Blank fields inherit individually. Device settings take priority, followed by the first assigned group with a value (including its parent group), then server defaults. The device editor shows group priority and effective limits.

### Work with several devices

Click **Select** in tile or table view. Click devices individually, Shift-click a range or use Ctrl+A outside a text field to select devices matching the current filters. Selections carry across groups and filters. The toolbar shows how many selected devices are outside your current filter. Choose **Done** or press Escape to leave selection mode.

- **Edit selected** applies only checked fields. Leave a checked number blank to restore inheritance. The server validates the whole change before saving.
- **Groups** adds, removes, replaces or clears memberships. You can also pause, resume or export the selection.
- **Undo** restores the last bulk configuration change until the next saved configuration or page reload. It cannot recreate missed checks or reopen closed outages. Only administrators can remove devices. Removal requires confirmation and cannot be undone.

### Keep device information and activity notes

Expand **Device information** when adding or editing devices. Type, location, description, management URL, asset tag and notes are optional and searchable in the current group. Enable **Show device type icons** in Settings to display them in tiles and tables.

Open **⋯** to copy the address, open an HTTP or HTTPS management link or read **Notes & activity**. Operators and administrators can post timestamped notes alongside automatic change entries. Activity stays with the device until removal. Everyone with dashboard access can see this information. Keep credentials out of URLs and notes.

### Export and preview

1. Open **Export** from the dashboard or a device graph. Choose one device, a group, selected devices or all devices. The graph opens with its displayed time range selected. You can also choose a preset or custom range.
2. Choose **PDF** for a printable report, **CSV** for data, **PDF + CSV** for a ZIP, or **PNG** for a graph. CSV layouts include combined readings, per-device files, summary statistics, timestamp-aligned comparisons and outage history.
3. Choose **Preview PDF** to inspect or print the report. Select **Edit options** to change sections. Reopen **View export** to check progress or cancel background work.

**Include device information and notes** is off by default. It adds device details, including management URLs and notes, to the PDF and a separate CSV in a ZIP. Activity entries are excluded.

Reports use UTC. Statistics use the original readings. Graphs retain the peak of each time bucket. Comparison charts split after eight devices. PDF ping tables show up to 100 recent matching readings per device. Use combined or per-device CSV for full readings. Outage lists include up to 10,000 recent incidents. Temporary exports are session-restricted and expire after 15 minutes. Protect the data directory and allow disk space for large exports.

## What you can do

- **Watch live status.** See latency, packet loss, and minimum, average, and maximum response times on device tiles. Filter by group or pin favourites.
- **Investigate an outage.** Zoom into a time range, compare two devices, and filter individual checks by failed replies or a latency threshold.
- **Share results.** Preview a PDF, download a PNG graph, or export CSV files for multiple devices.
- **Monitor on separate schedules.** Checks run independently for each device. The default interval is five seconds, with per-device settings from 1 to 3,600 seconds.
- **Keep history locally.** PingDesk retains 90 days of readings by default. With devices configured, automatic backups keep one daily and one weekly copy by default.

## Choose HTTP or HTTPS

HTTPS is the default. You can opt into HTTP for an internal server. Both use port 8843, and only the selected protocol listens. **HTTP sends passwords, session cookies, and monitoring data in clear text.** Use HTTPS if anyone else can observe traffic on the network.

## Install on Linux

On Ubuntu 24.04 x64 with systemd, download the archive and checksum above. Run these commands from the download folder.

```sh
sha256sum -c PingDesk-v1.3.2-Linux-x64.tar.gz.sha256
tar xzf PingDesk-v1.3.2-Linux-x64.tar.gz
cd PingDesk
sudo ./install.sh --local --https
```

If packages are missing, review the list and enter **Y** to install them with APT. For unattended setup, preinstall the [prerequisites](https://github.com/ArcticNerd/PingDesk/blob/v1.3.2/packaging/linux/README.md#prerequisites) or add `--install-deps` on Ubuntu 24.04.

Open `https://127.0.0.1:8843/` on the server. For a headless server, run this command on your workstation with your SSH login and host. Keep it running and open `https://127.0.0.1:18843/` on the workstation.

```sh
ssh -N -L 127.0.0.1:18843:127.0.0.1:8843 USER@SERVER
```

Verify the certificate fingerprint printed by setup. Create the first administrator promptly with a password of 12–256 characters. Anyone who can reach the server's loopback port can complete setup without a code.

Use `--lan` to listen on all interfaces and `--http` for unencrypted HTTP. Restrict port 8843 to trusted clients yourself. The Linux installer leaves firewall rules unchanged. See the [Linux guide](https://github.com/ArcticNerd/PingDesk/blob/v1.3.2/packaging/linux/README.md) for first login over SSH, backups, upgrades and Windows migration.

## Install on Windows Server

Use Windows Server 2022 or 2025 (x64) with a local disk, administrator access, an available TCP port 8843, and permission to send ICMP echo requests to your devices. Users only need a browser.

1. Download the Windows ZIP. Compare `Get-FileHash .\PingDesk-v1.3.2-Windows-x64.zip -Algorithm SHA256` in PowerShell with the linked checksum, then extract the entire archive on the server. Keep the `App` folder next to `Install.cmd`.
2. Right-click **Install.cmd** and choose **Run as administrator**. Enter **Y** to install the Windows service.
3. Press Enter to keep HTTPS or answer **Y** to use HTTP. At the network prompt, choose **N** for server-only access or **Y** for local subnet access on Domain and Private firewall profiles.
4. On the server, open the address printed by setup, either `https://127.0.0.1:8843/` or `http://127.0.0.1:8843/`. If the browser warns about the generated certificate, compare its SHA-256 fingerprint with the one printed by setup. Stop if they differ.
5. Create the first administrator with a password of 12–256 characters and confirm it. Select **Add**, enter `127.0.0.1`, and choose **Start monitoring**. The first readings should appear within a few seconds.

For shared access, create accounts under **Settings → User accounts** and share the server address printed by setup. The loopback address above works only on the server.

## First setup over the LAN

With HTTPS and LAN access enabled (`--lan --https` on Linux), open `https://SERVER:8843/` using the server's name and verify the certificate fingerprint. If there are no accounts, opening the page generates a one-time code. Read it on the server and enter it with the new administrator credentials.

- Linux — `sudo cat /var/lib/pingdesk/first-admin.code`
- Windows, elevated PowerShell — `Get-Content "$env:ProgramData\PingDesk\first-admin.code"`

Keep the code private. It expires after 10 minutes, a service restart or account creation. After expiry or restart, refresh the page and read the file again. For HTTP, use a browser on the server or the SSH tunnel above with `http://` for initial setup.

## User roles

| Role | Access |
| --- | --- |
| Viewer | Browse history and activity, select and filter devices, export reports, and save favourites |
| Operator | Viewer permissions plus adding, editing, grouping, and pausing devices individually or in bulk, and writing activity notes |
| Admin | Operator permissions plus removing devices, managing users, and changing server defaults |

## Troubleshooting a connection

Add the gateway and a device beyond it. When an outage appears, open the device graph, select **Compare**, and choose the gateway. Drag across the affected interval to zoom in. Check **Ping history → Failures only** to see individual misses.

All checks originate on the server. A missed reply can also mean a firewall or device filters ICMP. By default, three consecutive misses trigger **Offline**. Pauses and server shutdowns leave gaps in history.

## Windows maintenance and upgrades

Keep PingDesk on a trusted internal network. The application is unsigned. The SQLite database and backups contain network addresses, account names, password hashes, device notes, and history in unencrypted files. Restrict access to `%ProgramData%\PingDesk` and protect off-server copies.

- **Back up** by running `Backup.cmd` as administrator. Check **Settings → Server health** for backup status and certificate expiry.
- **Upgrade** by making a manual backup, extracting the new ZIP to a new folder, and running `Install.cmd` as administrator. Confirm the update, choose the protocol and network access, and refresh the dashboard. Keep the previous package and backup for rollback.
- **Remove the service** with `Remove Service.cmd`. Data and program folders remain on disk.

See the [operations guide](packaging/START%20HERE.txt) for restoring backups, replacing certificates, recovering an administrator account, and sizing storage.

## History and export consistency

Ping history keeps the same set of saved readings as you page back and forth. A ping that finishes late appears in a new view. Its historical thresholds still come from when the check started. Use **Go live** to see new results. If the view expires, choose **Refresh history**. Views last up to 30 minutes and can expire earlier after a restart, configuration change, retention cleanup or heavy use.

Each export uses the device settings selected at submission and the database contents visible when file generation starts. The PDF, graphs and CSV in one job share that view. Separate exports can include different readings. Direct CSV downloads use temporary disk space on the server so slow downloads do not hold the database open.

CSV report jobs can still run if graphics are unavailable. After repairing fonts or graphics libraries, restart PingDesk to refresh the rendering result. For storage errors, check that the service can write to the `Exports` folder under the data directory.

File generation has a two-minute time budget and checks for at least 256 MiB of free space on the export volume. If an export stops at either limit, free disk space or select fewer devices or a shorter period.

## Upgrade recovery and rollback

The installers check the staged application before stopping monitoring. During the update, probes and edits wait for local readiness checks. If startup fails before acceptance, setup attempts to restore the previous installation and verified database. If setup is interrupted, rerun the same installer to finish recovery. Check service status after recovery. If the service was running before the update, also check for newly saved readings. After acceptance, automatic rollback is disabled to protect new data.

Run the packaged executable with `--version` to see the application version, source revision, input fingerprint and supported schema. Server Health displays the same information. On a source archive without Git metadata the revision may read `local`.

Use `--data <directory> --backup-now` for an automatically named backup or `--data <directory> --backup <new-file>` for a specific location. Backups are staged beside the destination and published only after verification. A forced stop may leave a hidden `.partial` file. Never restore it. Use `--backup-info <file>` to check a completed copy and read its schema, source build, creator and creation time. Older copies may lack this metadata. A backup created by a newer tool can still contain an older schema.

To roll back, stop the service and preserve the entire current data directory separately, including SQLite WAL and SHM files. Restore a **copy** of the verified pre-upgrade database as `PingDesk.db` in a clean location with the appropriate service permissions. Restore the matching executable, certificates and service settings before restarting. Never combine the restored copy with WAL or SHM files from another database. Check sign-in, historical readings and newly saved pings. Later readings remain in the preserved data directory. See the [Windows](packaging/START%20HERE.txt) and [Linux](packaging/linux/README.md) instructions.

## Development

<details>
<summary>Build, test, and navigate the source</summary>

### Building on Windows or Linux x64

Use PowerShell 7.4+, the x64 .NET 10 SDK (tested with 10.0.405), and access to NuGet. Python 3.12+ is needed for the packaged smoke test.

    pwsh -File ./Build.ps1
    dotnet run --project qa/Storage.csproj

The build uses locked restore and creates self-contained archives and SHA-256 files in `dist/`. Use `-Target linux-x64` or `-Target win-x64` to build one package. Use `-DotNetRoot` to specify a portable SDK. Each publish uses a new staging folder under `work/build/`.

Test the archive matching your current OS. The test starts a temporary loopback server, checks HTTP and HTTPS, creates a test account, pings loopback, checks role permissions, device metadata, activity notes and PDF, PNG and CSV exports, restarts the server and checks a database backup. It leaves services and firewall rules alone.

    python qa/smoke.py dist/PingDesk-v1.3.2-Windows-x64.zip
    python3 qa/smoke.py dist/PingDesk-v1.3.2-Linux-x64.tar.gz

Run **Build and test PingDesk** in GitHub Actions for build artifacts. A pushed version tag matching the project version (for example `v1.3.2`) creates a draft release after both platform jobs pass. The workflow checks fresh service installation and startup on disposable Windows and Ubuntu runners. Upgrade, interrupted recovery and sustained load checks are tracked in the [reliability roadmap](docs/roadmap.md). Review the draft before publishing.

### Code guide

- src/Program.cs runs the HTTP or HTTPS server, endpoints, CSV downloads and command line.
- src/Monitoring.cs schedules server-side ICMP probes and calculates statistics.
- src/Database.cs owns the SQLite schema, configuration, history and backups.
- src/Accounts.cs handles salted password hashes, sessions and user administration.
- src/Reports.cs manages export jobs and CSV layouts. src/ReportGraphics.cs draws PDFs and PNGs.
- src/Installer.cs handles the Windows service, network access and file permissions.
- src/Deployment.cs handles update checks, recovery snapshots, startup verification and rollback on both platforms.
- src/index.html contains the dashboard, charts and browser controls. Rebuild
  after editing it because it is embedded into the application.
- packaging contains the setup scripts, user guide and third-party notices.

See the [architecture](docs/architecture.md), [monitoring decisions](docs/decisions.md) and [v1.3.2 release notes](docs/releases/v1.3.2.md).

</details>
