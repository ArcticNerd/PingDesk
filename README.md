# PingDesk

Monitor network devices from one Windows or Linux server and review the results in a browser. PingDesk keeps checking devices when everyone closes the dashboard. When a connection drops, you can see when it happened, how long it lasted, and whether other devices dropped at the same time.

## Download PingDesk v1.1.0

| Platform | Download | Verify | Install |
| --- | --- | --- | --- |
| Windows Server x64 | **[Windows ZIP](https://github.com/ArcticNerd/PingDesk/releases/download/v1.1.0/PingDesk-v1.1.0-Windows-x64.zip)** | [SHA-256](https://github.com/ArcticNerd/PingDesk/releases/download/v1.1.0/PingDesk-v1.1.0-Windows-x64.zip.sha256) | [Windows guide](packaging/START%20HERE.txt) |
| Linux x64 with systemd | **[Linux tar.gz](https://github.com/ArcticNerd/PingDesk/releases/download/v1.1.0/PingDesk-v1.1.0-Linux-x64.tar.gz)** | [SHA-256](https://github.com/ArcticNerd/PingDesk/releases/download/v1.1.0/PingDesk-v1.1.0-Linux-x64.tar.gz.sha256) | [Linux guide](packaging/linux/README.md) |

Both packages include .NET and SQLite. Download the archive for your server and extract it in full. GitHub’s **Source code** archives are for developers.

**[Release notes](https://github.com/ArcticNerd/PingDesk/releases/tag/v1.1.0)** · [Upgrading from Windows v1.0.x](#windows-maintenance-and-upgrades) · [Moving to Linux](packaging/linux/README.md#maintain-and-upgrade)

## Screenshots

These screenshots show PingDesk v1.0.1 with fictional devices, example addresses, and simulated readings.

### Dashboard

Spot problems across 16 devices at a glance. Guest Wi-Fi shows a latency warning, while Patio Wi-Fi has stopped replying.

![PingDesk dashboard with 13 healthy devices, two warnings, and one offline device](docs/screenshots/dashboard.png)

### Compare two devices

Guest Wi-Fi peaks above 90 ms while the edge router stays below 10 ms. Drag across a spike to zoom in.

![Five-minute graph comparing Guest Wi-Fi in teal with the edge router in purple](docs/screenshots/comparison.png)

### Ping history

Check each response around the spike. Select **View graph** to jump back to that moment.

![Individual Guest Wi-Fi readings with high latency highlighted and a View graph link on each row](docs/screenshots/history.png)


## What you can do

- **Watch live status.** See latency, packet loss, and minimum, average, and maximum response times on device tiles. Filter by group or pin favourites.
- **Investigate an outage.** Zoom into a time range, compare two devices, and filter individual checks by failed replies or a latency threshold.
- **Share results.** Export device history, comparisons, or outages as named CSV files. Individual ping exports use UTC timestamps.
- **Monitor on separate schedules.** Checks run independently for each device. The default interval is five seconds, with per-device settings from 1 to 3,600 seconds.
- **Keep history locally.** PingDesk retains 90 days of readings by default and keeps three daily database backups once devices are configured.

## Choose HTTP or HTTPS

HTTPS is the default. You can opt into HTTP for an internal server. Both use port 8843, and only the selected protocol listens. **HTTP sends passwords, session cookies, and monitoring data in clear text.** Use HTTPS if anyone else can observe traffic on the network.

## Install on Linux

On Ubuntu 24.04 x64 with systemd, install the [Linux prerequisites](packaging/linux/README.md). Download both the archive and checksum above, then run these commands from the download folder.

```sh
sha256sum -c PingDesk-v1.1.0-Linux-x64.tar.gz.sha256
tar xzf PingDesk-v1.1.0-Linux-x64.tar.gz
cd PingDesk
sudo ./install.sh --local --https
```

Open `https://127.0.0.1:8843/` on the server, verify the certificate fingerprint printed by setup, and create an administrator. On a headless server, use the [SSH tunnel instructions](packaging/linux/README.md#first-login).

Use `--lan` to listen on all interfaces and `--http` for unencrypted HTTP. Restrict port 8843 to trusted clients yourself. The Linux installer leaves firewall rules unchanged. See the [Linux guide](packaging/linux/README.md) for first login over SSH, backups, upgrades and Windows migration.

## Install on Windows Server

Use Windows Server 2022 or 2025 (x64) with a local disk, administrator access, an available TCP port 8843, and permission to send ICMP echo requests to your devices. Users only need a browser.

1. Download the Windows ZIP. Compare `Get-FileHash .\PingDesk-v1.1.0-Windows-x64.zip -Algorithm SHA256` in PowerShell with the linked checksum, then extract the entire archive on the server. Keep the `App` folder next to `Install.cmd`.
2. Right-click **Install.cmd** and choose **Run as administrator**. Enter **Y** to install the Windows service.
3. Press Enter to keep HTTPS or answer **Y** to use HTTP. At the network prompt, choose **N** for server-only access or **Y** for local subnet access on Domain and Private firewall profiles.
4. On the server, open the address printed by setup, either `https://127.0.0.1:8843/` or `http://127.0.0.1:8843/`. If the browser warns about the generated certificate, compare its SHA-256 fingerprint with the one printed by setup. Stop if they differ.
5. Create the first administrator locally with a password of at least 12 characters. Select **Add**, enter `127.0.0.1`, and choose **Start monitoring**. The first readings should appear within a few seconds.

For shared access, create accounts under **Settings → User accounts** and share the server address printed by setup. The loopback address above works only on the server.

## User roles

| Role | Access |
| --- | --- |
| Viewer | Browse history, filter devices, export CSV files, and save favourites |
| Operator | Viewer permissions plus adding, editing, grouping, and pausing devices |
| Admin | Operator permissions plus removing devices, managing users, and changing server defaults |

## Troubleshooting a connection

Add the gateway and a device beyond it. When an outage appears, open the device graph, select **Compare**, and choose the gateway. Drag across the affected interval to zoom in. Check **Ping history → Failures only** to see individual misses.

All checks originate on the server. A missed reply can also mean a firewall or device filters ICMP. Three consecutive misses trigger **Offline**. Pauses and server shutdowns leave gaps in history.

## Windows maintenance and upgrades

Keep PingDesk on a trusted internal network. The application is unsigned. The SQLite database and backups contain network addresses, account names, password hashes, and history in unencrypted files. Restrict access to `%ProgramData%\PingDesk` and protect off-server copies.

- **Back up** by running `Backup.cmd` as administrator. Check **Settings → Server health** for daily backup status and certificate expiry.
- **Upgrade from v1.0.x** by making a manual backup, extracting the new ZIP to a new folder, and running `Install.cmd` as administrator. Confirm the update, choose the protocol and network access, and refresh the dashboard. Accounts, devices, and history are retained.
- **Remove the service** with `Remove Service.cmd`. Data and program folders remain on disk.

See the [operations guide](packaging/START%20HERE.txt) for restoring backups, replacing certificates, recovering an administrator account, and sizing storage.

## Development

<details>
<summary>Build, test, and navigate the source</summary>

### Building on Windows or Linux x64

Use PowerShell 7.4+, the x64 .NET 10 SDK (tested with 10.0.405), and access to NuGet. Python 3.12+ is needed for the packaged smoke test.

    pwsh -File ./Build.ps1
    dotnet run --project qa/Storage.csproj

The build uses locked restore and creates self-contained archives and SHA-256 files in `dist/`. Use `-Target linux-x64` or `-Target win-x64` to build one package. Use `-DotNetRoot` to specify a portable SDK. Each publish uses a new staging folder under `work/build/`.

Test the archive matching your current OS. The test starts a temporary loopback server, checks HTTP and HTTPS, creates a test account, pings loopback, verifies CSV export, restarts the server and checks a database backup. It leaves services and firewall rules alone.

    python qa/smoke.py dist/PingDesk-v1.1.0-Windows-x64.zip
    python3 qa/smoke.py dist/PingDesk-v1.1.0-Linux-x64.tar.gz

Run **Build and test PingDesk** in GitHub Actions for build artifacts. A pushed version tag matching the project version (for example `v1.1.0`) creates a draft release after both platform jobs pass. The workflow also checks service installation on disposable GitHub-hosted runners. Review the draft before publishing.

### Code guide

- src/Program.cs runs the HTTP or HTTPS server, endpoints, CSV streaming and command line.
- src/Monitoring.cs schedules server-side ICMP probes and calculates statistics.
- src/Database.cs owns the SQLite schema, configuration, history and backups.
- src/Accounts.cs handles salted password hashes, sessions and user administration.
- src/Installer.cs handles the Windows service, network access and file permissions.
- src/index.html contains the dashboard, charts and browser controls. Rebuild
  after editing it because it is embedded into the application.
- packaging contains the setup scripts, user guide and third-party notices.

</details>
