# PingDesk

Monitor network devices from one Windows or Linux server and review the results in a browser. PingDesk keeps checking devices when everyone closes the dashboard. When a connection drops, you can see when it happened, how long it lasted, and whether other devices dropped at the same time.

## Download PingDesk v1.3.8

**Upgrading from v1.3.0–v1.3.7?** The database stays on schema 122. Keep the previous package and a verified pre-upgrade backup together. Refresh open dashboards after upgrading.

**Upgrading from v1.2.0?** PingDesk v1.3.8 migrates the database to schema 122. Never run v1.2.0 against schema 122. It can modify some tables even though it cannot save new readings. To roll back, restore the matching pre-upgrade database before starting the older service.

| Platform | Download | Verify | Install |
| --- | --- | --- | --- |
| Windows Server x64 | **[Windows ZIP](https://github.com/ArcticNerd/PingDesk/releases/download/v1.3.8/PingDesk-v1.3.8-Windows-x64.zip)** | [SHA-256](https://github.com/ArcticNerd/PingDesk/releases/download/v1.3.8/PingDesk-v1.3.8-Windows-x64.zip.sha256) | [Windows guide](https://github.com/ArcticNerd/PingDesk/blob/v1.3.8/packaging/START%20HERE.txt) |
| Linux x64 with systemd | **[Linux tar.gz](https://github.com/ArcticNerd/PingDesk/releases/download/v1.3.8/PingDesk-v1.3.8-Linux-x64.tar.gz)** | [SHA-256](https://github.com/ArcticNerd/PingDesk/releases/download/v1.3.8/PingDesk-v1.3.8-Linux-x64.tar.gz.sha256) | [Linux guide](https://github.com/ArcticNerd/PingDesk/blob/v1.3.8/packaging/linux/README.md) |

Both packages include .NET and SQLite. The license and notice files in `App` cover the bundled third-party components. Download the archive for your server and extract it in full. GitHub’s **Source code** archives are for developers.

**[Release notes](https://github.com/ArcticNerd/PingDesk/releases/tag/v1.3.8)** · [Windows upgrade guide](https://github.com/ArcticNerd/PingDesk/blob/v1.3.8/packaging/START%20HERE.txt) · [Linux upgrade guide](https://github.com/ArcticNerd/PingDesk/blob/v1.3.8/packaging/linux/README.md#maintain-and-upgrade)

## How AI was used

**PingDesk was created largely with AI.** The project maintainer chose the features and guided development. AI wrote much of the application code, tests, packaging scripts and documentation. Please [report issues](https://github.com/ArcticNerd/PingDesk/issues) with the PingDesk version and operating system, and remove private network details from any examples.

## Screenshots

These screenshots show PingDesk v1.2.0 with fictional devices, example addresses and simulated readings.

### Dashboard

Guest Wi-Fi shows a latency warning, while Patio Wi-Fi has stopped replying. Select a device to investigate.

![PingDesk dashboard with 13 healthy devices, two warnings, and one offline device](docs/screenshots/dashboard.png)

### Compare up to eight devices

Open a device graph and select **Compare**. Search by name or address and select up to seven more devices. The graph uses a shared time range and latency scale. Each comparison panel groups readings by the fastest selected interval, up to 700 time buckets. Slower devices may show isolated points between gaps. Hover to read the values for each device. Summary metrics describe the device you opened. Choose **Stop comparing** to return to its graph.

PNG and report exports from the comparison start with all plotted devices selected. For a spreadsheet, choose **CSV data** and the **Side by side** layout. Blank cells indicate missing observations for that occurrence. For more than eight devices, use the export dialog. PNG and PDF comparison graphs split larger selections into panels of eight.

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

## Other features

- **PDF and PNG checks.** Both installers test rendering before stopping a running service. Administrators can check storage, rendering and CSV in **Settings → Server health → Export readiness**. To test rendering alone, run `.\App\PingDesk.exe --check-exports` on Windows or `./App/PingDesk --check-exports` on Linux from the extracted folder.
- **Database and account safeguards.** Installed services refuse to start if their database is missing. Startup and backup checks catch more invalid settings and storage layouts. Creating an account in the dashboard rejects a duplicate username. Password replacement is a separate action.
- **Offline setup.** The optional `--setup-admin` command creates the first administrator with the service stopped. See the [Linux guide](packaging/linux/README.md#optional-offline-setup).

- **Automatic backups.** With devices configured, the server keeps one `Backups/Daily.db` and one `Backups/Weekly.db`. Each verified replacement overwrites its own file at the first opportunity from 02:00 server time each day or week starting Monday. Older dated files stay in place. Backups default to on for new and upgraded installations without a saved preference. Administrators can clear **Settings → Advanced settings → Automatic database backups** and save. This keeps existing files and allows manual and upgrade backups. Check **Settings → Server health** for both schedules and any errors.
- **Windows upgrades.** Set a disabled service to Manual before upgrading. Setup briefly starts a stopped service to validate it, then leaves it stopped. It checks the installer-managed firewall rule and preserves configured service recovery actions.

## Configure devices and export reports

### Track upstream outages

Open a device’s **⋯** menu and choose a **Parent device**. A device can have one parent and multiple dependants. Parents can be in other groups. A failed device with an offline ancestor appears in purple. Checks continue independently for every device. The outage list shows a possible upstream device when incidents overlap. This uses the current dependency tree, so verify the cause before taking action.

### Tune monitoring

Use **Advanced settings** in Settings, the group editor or a device’s menu. Set warning and critical latency and loss, the consecutive alert count, consecutive misses before offline, and timeout. Groups can also set the default interval. Blank fields inherit individually. Device settings take priority, followed by the first assigned group with a value (including its parent group), then server defaults. The device editor shows group priority and effective limits. Editing a device's name or other details preserves its saved cadence. In server **Advanced settings**, the warning and interval overrides take precedence over the basic settings until cleared.

**Consecutive pings before warning or critical** accepts 1–100 and defaults to 3, including on upgrade. With a 50 ms warning threshold and a count of 3, a device warns after three consecutive replies above 50 ms. Critical latency needs three consecutive replies above the critical threshold. A reply at or below the warning threshold clears a latency alert. A loss alert needs the configured number of consecutive network failures and the corresponding rolling loss threshold. A local check error breaks the alert streak and has its own status. **Misses before offline** is evaluated separately and **Offline** takes precedence over a loss alert. Individual checks still appear in history. Gaps can delay alerts. Pausing a device or restarting the service starts a fresh streak. For example, a rule requiring three hourly replies needs three new readings after a restart. A clock correction can put the latest reading outside the visible chart. Live status still uses the latest committed reading in acquisition order.

The device’s **Up** timer shows elapsed time since the device first replied or recovered from confirmed offline. Network failures reset it when they reach the effective **Misses before offline** setting. Failures below that threshold still count toward packet loss and appear in outage history. A local check error breaks a pending miss streak. The timer carries across a service restart or monitoring pause, so it can include gaps of unknown reachability. A device already confirmed offline starts a new timer on its next reply, even after a restart. To check operating system uptime, use the device itself. After upgrading, each device needs a new reply to establish its first timer.

### Work with several devices

Click **Select** in tile or table view. Click devices individually, Shift-click a range or use Ctrl+A outside a text field to select devices matching the current filters. Selections carry across groups and filters. The toolbar shows how many selected devices are outside your current filter. Choose **Done** or press Escape to leave selection mode.

- **Edit selected** applies only checked fields. Leave a checked number blank to restore inheritance. The server validates the whole change before saving.
- **Groups** adds, removes, replaces or clears memberships. You can also pause, resume or export the selection.
- **Undo** restores the last bulk configuration change until the next saved configuration or page reload. It cannot recreate missed checks or reopen closed outages. Only administrators can remove devices. Removal requires confirmation and cannot be undone.

### Keep device information and activity notes

Expand **Device information** when adding or editing devices. Type, location, description, management URL, asset tag and notes are optional and searchable in the current group. Enable **Show device type icons** in Settings to display them in tiles and tables.

Open **⋯** to copy the address, open an HTTP or HTTPS management link or read **Notes & activity**. Operators and administrators can post timestamped notes alongside automatic change entries. Activity stays with the device until removal. Everyone with dashboard access can see this information. Keep credentials out of URLs and notes.

### Export and preview

1. Open **Export** from the dashboard or a device graph. Choose one device, a group, selected devices or all devices. Export from a graph to reuse its displayed time range. The dates stay fixed while the export dialog is open. You can also choose a preset or custom range.
2. Choose **PDF** for a printable report, **CSV** for data, **PDF + CSV** for a ZIP, or **PNG** for a graph. CSV layouts include combined readings, per-device files, summary statistics, timestamp-aligned comparisons and outage history.
3. **Export time zone** defaults to **Local**, the time zone detected by your browser. Select **UTC** for the original timestamp format or **Custom** to search for a named zone such as `America/Halifax`. If detection is unavailable, the dialog defaults to UTC.
4. Choose **Preview PDF** to inspect or print the report. Select **Edit options** to change sections. Reopen **View export** to check progress or cancel background work.

**Include device information and notes** is off by default. It adds device details, including management URLs and notes, to the PDF and a separate CSV in a ZIP. Activity entries are excluded.

The time zone controls timestamps in files, previews and download names. Date inputs stay in browser local time. Changing the output zone keeps the same readings and durations. Outside UTC, numeric offsets distinguish repeated times during daylight-saving changes. In New York, for example, `01:30:00 -04:00` and `01:30:00 -05:00` are an hour apart. If a zone is unavailable on the server, select UTC or another supported zone.

Statistics and charts use the full selected period. Graphs retain the peak of each time bucket. Dashboard graphs and PDF and PNG charts break lines across empty or interrupted buckets. Markers distinguish network failures, pauses, skipped checks, check errors and unknown coverage. A bucket with both replies and an interruption can still show its measured point. Comparison charts split after eight devices. Ping filters apply to combined and per-device CSV rows and to the **Individual pings** section of a PDF. Clear the ping filter to export PNG, summary CSV, comparison CSV or outage CSV. PDF ping tables show up to 100 recent matching readings per device. Use combined or per-device CSV for all matching readings.

Comparison CSV pairs readings within each UTC second by reading sequence within each device. If one device has more readings in that second, the other columns are blank on the extra rows. Use a raw CSV layout when you need exact timestamps or reading IDs. Outage reports allow up to 10,000 matching incidents. For a larger result, select a shorter period or fewer devices.

Temporary exports are session-restricted and expire after 15 minutes. Protect the data directory and allow disk space for large exports.

## What you can do

- **Watch live status.** See latency, packet loss, and minimum, average, and maximum response times on device tiles. Filter by group or pin favourites.
- **Investigate an outage.** Zoom into a time range, compare up to eight devices, and filter individual checks by failed replies or a latency threshold.
- **Share results.** Preview a PDF, download a PNG graph, or export CSV files for multiple devices.
- **Monitor on separate schedules.** Checks run independently for each device. The default interval is five seconds, with per-device settings from 1 to 3,600 seconds.
- **Keep history locally.** PingDesk retains 90 days of readings by default. With devices configured, automatic backups keep one daily and one weekly copy by default.

## First browser sign-in

Open the address printed by setup. On a fresh installation, enter an administrator username, choose a password of 12–256 characters and confirm it. PingDesk signs you in immediately. The same form works over HTTP or HTTPS, without a setup token or SSH. Existing accounts sign in as usual after an upgrade.

The first person to submit valid credentials becomes administrator. Restrict access to the intended clients before starting a shared installation. **HTTP sends passwords, session cookies and monitoring data in clear text.** For shared access, choose HTTPS and verify the server certificate before entering credentials.

## Install on Linux

A fresh Linux service listens on all interfaces over HTTP. Restrict inbound TCP 8843 to trusted clients at the firewall before running the installer. From the directory containing the archive and its matching checksum, run the following commands on the server.

```sh
sha256sum -c PingDesk-v1.3.8-Linux-x64.tar.gz.sha256
tar xzf PingDesk-v1.3.8-Linux-x64.tar.gz
cd PingDesk
sudo ./install.sh
```

Open `http://SERVER:8843/` from your browser, substituting the server's hostname or IP address. For HTTPS from the first visit, install with `--https`. Add `--local` for server-only access. On upgrade, omitted flags keep the saved Linux access settings. To change an existing local-only installation to LAN HTTP, run `sudo ./install.sh --lan --http`.

On Ubuntu 22.04, 24.04 and 26.04 x64 with systemd, the installer uses APT only when prerequisites are missing. Use `--no-install-deps` to manage packages yourself. If any are missing, install the listed packages and rerun setup. See the [Linux guide](packaging/linux/README.md#prerequisites) for prerequisites on other distributions.

## Install on Windows Server

Use Windows Server 2022 or 2025 (x64) with a local disk, administrator access, an available TCP port 8843, and permission to send ICMP echo requests to your devices. Users only need a browser.

1. Download or build the Windows ZIP and its matching `.sha256` file. Run `Get-FileHash .\PingDesk-v1.3.8-Windows-x64.zip -Algorithm SHA256` in PowerShell. Compare the result with the checksum before extracting the entire archive on the server. Keep the `App` folder next to `Install.cmd`.
2. Right-click **Install.cmd** and choose **Run as administrator**. Enter **Y** to install the Windows service.
3. Press Enter to keep HTTPS or answer **Y** to use HTTP. At the network prompt, press Enter for server-only access or **Y** for local subnet access on Domain and Private firewall profiles.
4. On the server, open the address printed by setup, either `https://127.0.0.1:8843/` or `http://127.0.0.1:8843/`. If the browser warns about the generated certificate, compare its SHA-256 fingerprint with the one printed by setup. Stop if they differ.
5. Complete the [first browser sign-in](#first-browser-sign-in). Select **Add**, enter `127.0.0.1`, and choose **Start monitoring**. The first readings should appear within a few seconds.

For shared access, create accounts under **Settings → User accounts** and share the server address printed by setup. The loopback address above works only on the server.

## User roles

| Role | Access |
| --- | --- |
| Viewer | Browse history and activity, select and filter devices, export reports, and save favourites |
| Operator | Viewer permissions plus adding, editing, grouping, and pausing devices individually or in bulk, and writing activity notes |
| Admin | Operator permissions plus removing devices, managing users, and changing server defaults |

## Troubleshooting a connection

Add the gateway and a device beyond it. When an outage appears, open the device graph, select **Compare**, and choose the gateway. Drag across the affected interval to zoom in. Check **Ping history → Network failures** to see individual misses.

All checks originate on the server. A missed reply can also mean a firewall or device filters ICMP. By default, three consecutive misses trigger **Offline**. Pauses and server shutdowns leave gaps in history.

## Windows maintenance and upgrades

Keep PingDesk on a trusted internal network. The application is unsigned. The SQLite database and backups contain network addresses, account names, password hashes, device notes, and history in unencrypted files. Restrict access to `%ProgramData%\PingDesk` and protect off-server copies.

- **Back up** by running `Backup.cmd` as administrator. Check **Settings → Server health** for backup status and certificate expiry.
- **Upgrade** by making a manual backup, extracting the new ZIP to a new folder, and running `Install.cmd` as administrator. Confirm the update, choose the protocol and network access, and refresh the dashboard. Keep the previous package and backup for rollback.
- **Remove the service** with `Remove Service.cmd`. Data and program folders remain on disk.

See the [operations guide](packaging/START%20HERE.txt) for restoring backups, replacing certificates, recovering an administrator account, and sizing storage.

## Retention and scheduled backup health

**Settings → Server health** shows the clock lag and current cleanup cutoff.
After a long shutdown or a large forward time change, PingDesk protects
readings by advancing the retention clock conservatively. Older records may
remain on disk outside the dashboard's visible history. This can increase disk
usage. The last scheduled copy and verification times are shown in milliseconds
after the first successful check of a new automatic copy in this process.

To advance a delayed cutoff, verify the server date and time against a trusted
source and check the configured retention period. Make and verify a database
backup. Stop PingDesk and run the following with the service account and the
actual data path. Replace `YYYY-MM-DD` with today's verified **UTC** date.
Use `PingDesk.exe` on Windows.

```sh
./PingDesk --data /path/to/data --confirm-retention-clock YYYY-MM-DD
```

The command records the acknowledgement in the audit log. **The next cleanup
can permanently delete records outside the retention period.** Restart only
after checking the result. If the server clock is wrong, correct it first.
Do not advance the cutoff while the correct time is uncertain.

## History and export consistency

Ping history keeps the same set of saved readings as you page back and forth. A ping that finishes late appears in a new view. Its historical thresholds still come from when the check started. Use **Go live** to see new results. If the view expires, choose **Refresh history**. Views last up to 30 minutes and can expire earlier after a restart, configuration change, retention cleanup or heavy use.

Outage pages keep the selected period and incident list fixed as you page. Choose **Refresh** to pick up new incidents or recover an expired view. An outage view lasts up to 15 minutes and can expire earlier if configuration changes. The lists and timeline display up to 10,000 recent incidents and show when more match. Outage counts include all matches. The longest interruption uses all matches. It is marked approximate when the result includes uncertain timing and shown as unknown when an incident cannot be timed within the selected window.

Packet loss divides network failures by replies plus network failures. Check errors, skipped slots and pauses are excluded. Coverage measures valid network outcomes among known slots. Check errors, skips and recorded collisions reduce coverage. A pause is outside the coverage denominator. Missing schedule evidence can make coverage unknown. Estimated no-reply time adds the recorded check interval for each network failure. The estimate can exceed the selected period. Outages show elapsed incident duration. Older records can include approximate durations and legacy failed-check counts.

Each report uses the device selection, UTC range and threshold basis submitted with the job. The PDF, graphs and CSV in one job share the database snapshot taken when generation starts. Select **Full history at export start** to resolve the retained span when generation begins. If a fixed period has aged out by then, choose a new period. A reading committed after the dashboard was loaded can appear in an export. Direct CSV uses its own database snapshot and stages a temporary file so slow downloads do not hold the database open.

CSV report jobs can still run if graphics are unavailable. After repairing fonts or graphics libraries, restart PingDesk to refresh the rendering result. For storage errors, check that the service can write to the `Exports` folder under the data directory.

Report files and direct CSV downloads share temporary space under `Exports/.pingdesk-tmp`. PingDesk accounts for active and ready files together and protects a 256 MiB free-space reserve. File generation has a two-minute budget. History detail and export generation share a limit of three database readers. If history is busy, retry shortly. If a history request times out, select a shorter period. For exports that reach the storage limit, let existing files expire, free disk space, or reduce the period or device selection.

**Settings → Server health → Export readiness** shows temporary space in use, pending or failed file cleanup, active history readers, cancellations and timeouts. If PingDesk reports unrecognized files in `Exports/.pingdesk-tmp`, stop the service and preserve the existing scratch directory in a separate location. Provide an empty, ordinary directory at `Exports/.pingdesk-tmp` with service write access, or let PingDesk create it on restart.

## Upgrade recovery and rollback

The installers check the staged application before stopping monitoring. During the update, probes and edits wait for local readiness checks. If startup fails before acceptance, setup attempts to restore the previous installation and verified database. If setup is interrupted, rerun the same installer to finish recovery. Check service status after recovery. If the service was running before the update, also check for newly saved readings. After acceptance, automatic rollback is disabled to protect new data.

Run the packaged executable with `--version` to see the application version, source revision, input fingerprint and supported schema. Server Health displays the same information. On a source archive without Git metadata the revision may read `local`.

Use `--data <directory> --backup-now` for an automatically named backup or `--data <directory> --backup <new-file>` for a specific location. Backups are staged beside the destination and published only after verification. A forced stop may leave a hidden `.partial` file. Never restore it. Use `--backup-info <file>` to check a completed copy and read its schema, source build, creator and creation time. Older copies may lack this metadata. A backup created by a newer tool can still contain an older schema.

The `verification` field reports the checks completed. `structural-only` means an older file lacks required tables and cannot be used for automatic recovery. `compatible-for-upgrade` means the legacy format passed compatibility checks. `compatible-policy-checked` also confirms that recorded historical threshold settings were readable and valid. Always test restoration on an isolated copy.

When a settings save stalls, the dashboard allows 30 seconds for the write and then up to 30 seconds to check the saved revision. It never repeats the write automatically. If the result is still unknown, copy any draft text you need and reload before editing again.

To roll back, stop the service and preserve the entire current data directory separately, including SQLite WAL and SHM files. Restore a **copy** of the verified pre-upgrade database as `PingDesk.db` in a clean location with the appropriate service permissions. Restore the matching executable, certificates and service settings before restarting. Never combine the restored copy with WAL or SHM files from another database. Check sign-in, historical readings and newly saved pings. Later readings remain in the preserved data directory. See the [Windows](packaging/START%20HERE.txt) and [Linux](packaging/linux/README.md) instructions.

## Development

<details>
<summary>Build, test, and navigate the source</summary>

### Building on Windows or Linux x64

Use PowerShell 7.4+, the x64 .NET 10 SDK (tested with 10.0.405), and access to NuGet. Python 3.12+ is needed for the packaged smoke test.

    pwsh -File ./Build.ps1
    dotnet restore qa/Storage.csproj --locked-mode
    dotnet run --project qa/Storage.csproj --no-restore

The separate [dashboard tests](qa/dashboard.cjs) use Node.js, Playwright and Chromium with intercepted requests. In a development environment with Playwright available to Node, run `node --test qa/dashboard.cjs`. To use installed Edge, set `BROWSER_CHANNEL=msedge`. The local test environment used Node 24 and Playwright 1.62.1. These tools are only needed for browser tests.

Keep the archive's `BuildManifest.json` with your release records. It lists source input hashes, target platform, dependency versions, SDK, runtimes and build identity. Compare that identity with `--version`, Server health and `createdBy` from `--backup-info FILE` on a new backup. The separate `sourceBuild` field describes the source database and may identify an older build. The bundled third-party license files apply to those components. PingDesk's own terms remain unchanged.

The build uses locked restore and creates self-contained archives and SHA-256 files in `dist/`. Use `-Target linux-x64` or `-Target win-x64` to build one package. Use `-DotNetRoot` to specify a portable SDK. Each publish uses a new staging folder under `work/build/`.

Test the archive matching your current OS. The test starts a temporary loopback server, checks HTTP and HTTPS, creates a test account, pings loopback, checks role permissions, device metadata, activity notes and PDF, PNG and CSV exports, restarts the server and checks a database backup. It leaves services and firewall rules alone.

    python qa/smoke.py dist/PingDesk-v1.3.8-Windows-x64.zip
    python3 qa/smoke.py dist/PingDesk-v1.3.8-Linux-x64.tar.gz

Run `python qa/export_timezones.py <published-executable>` for the dedicated
export checks. Supply the extracted `App/PingDesk.exe` or `App/PingDesk` path.
The test uses Python 3.12+, Pillow, pypdfium2 and IANA time zone data
(`tzdata` on Windows). These are test dependencies only.

Run **Build and test PingDesk** in GitHub Actions for build artifacts. A pushed version tag matching the project version (for example `v1.3.8`) creates a draft release after both platform jobs pass. The workflow checks fresh service installation and startup on disposable Windows and Ubuntu runners. Upgrade, interrupted recovery and sustained load checks are tracked in the [reliability roadmap](docs/roadmap.md). Review the draft and use the versioned release notes as its body before publishing.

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

See the [architecture](docs/architecture.md), [monitoring decisions](docs/decisions.md) and [v1.3.8 release notes](docs/releases/v1.3.8.md).

</details>
