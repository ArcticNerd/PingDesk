# PingDesk

Monitor network devices from one Windows server and review the results in a browser. PingDesk keeps checking devices when everyone closes the dashboard. When a connection drops, you can see when it happened, how long it lasted, and whether other devices dropped at the same time.

**[Download PingDesk v1.0.1 for Windows x64](https://github.com/ArcticNerd/PingDesk/releases/download/v1.0.1/PingDesk-v1.0.1-Windows-x64.zip)** · [Release notes and SHA-256](https://github.com/ArcticNerd/PingDesk/releases/tag/v1.0.1) · [Setup and recovery guide](packaging/START%20HERE.txt)

The Windows ZIP includes the installer, .NET runtime, and SQLite. Choose **PingDesk-v1.0.1-Windows-x64.zip** under Assets. GitHub’s automatic **Source code** archives are for developers.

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

## Install on Windows Server

Use Windows Server 2022 or 2025 (x64) with a local disk, administrator access, an available TCP port 8843, and permission to send ICMP echo requests to your devices. Users only need a browser.

1. Download the Windows ZIP above and extract the entire archive on the server. Keep the `App` folder next to `Install.cmd`.
2. Right-click **Install.cmd** and choose **Run as administrator**. Enter **Y** to install the Windows service.
3. Choose **N** for server-only access or **Y** to allow local subnet access through Windows Firewall on Domain and Private profiles.
4. On the server, open [https://127.0.0.1:8843/](https://127.0.0.1:8843/). If the browser warns about the generated certificate, compare its SHA-256 fingerprint with the one printed by setup. Stop if they differ.
5. Create the first administrator locally with a password of at least 12 characters. Select **Add**, enter `127.0.0.1`, and choose **Start monitoring**. The first readings should appear within a few seconds.

For shared access, create accounts under **Settings → User accounts** and share the server address printed by setup. The loopback link above works only on the server.

| Role | Access |
| --- | --- |
| Viewer | Browse history, filter devices, export CSV files, and save favourites |
| Operator | Viewer permissions plus adding, editing, grouping, and pausing devices |
| Admin | Operator permissions plus removing devices, managing users, and changing server defaults |

## Troubleshooting a connection

Add the gateway and a device beyond it. When an outage appears, open the device graph, select **Compare**, and choose the gateway. Drag across the affected interval to zoom in. Check **Ping history → Failures only** to see individual misses.

All checks originate on the server. A missed reply can also mean a firewall or device filters ICMP. Three consecutive misses trigger **Offline**. Pauses and server shutdowns leave gaps in history.

## Maintenance and upgrades

Keep PingDesk on a trusted internal network. The application is unsigned. The SQLite database and backups contain network addresses, account names, password hashes, and history in unencrypted files. Restrict access to `%ProgramData%\PingDesk` and protect off-server copies.

- **Back up** by running `Backup.cmd` as administrator. Check **Settings → Server health** for daily backup status and certificate expiry.
- **Upgrade from v1.0** by making a manual backup, extracting v1.0.1 to a new folder, and running `Install.cmd` as administrator. Confirm the update, reselect network access, and refresh the dashboard. Accounts, devices, and history are retained.
- **Remove the service** with `Remove Service.cmd`. Data and program folders remain on disk.

See the [operations guide](packaging/START%20HERE.txt) for restoring backups, replacing certificates, recovering an administrator account, and sizing storage.

## Development

<details>
<summary>Build, test, and navigate the source</summary>

### Building on Windows x64

Use the x64 .NET 10 SDK. The original build used SDK 10.0.405 and runtime
10.0.16. Use matching .NET and ASP.NET Core runtimes at 10.0.16 or newer within 10.0.x. PowerShell and access to the NuGet packages in src/packages.lock.json
are required. From the extracted source folder, run these commands in PowerShell.

    .\Build.ps1
    dotnet run --project .\qa\Storage.csproj

For a custom SDK location use .\Build.ps1 -DotNetRoot C:\path\to\dotnet.
The build uses locked restore, publishes the application, then copies the newest
matching 10.0.x runtime components from that installation. Keep the bundled
runtime current when distributing updates. Preserve the license and notice files.
Move any earlier dist\PingDesk folder aside before rebuilding.

The storage test creates a new test directory under work\qa with simulated
readings. It checks statistics, missed replies, recovery, retention, name
fallback and fractional milliseconds. It also simulates 100 independently
scheduled devices for about five seconds, including 20 stalled probes.

### Local smoke test

Use an unused folder for test data. This command runs the service in the
foreground for local access. It leaves Windows Services and firewall rules alone.

    .\dist\PingDesk\App\Runtime\dotnet.exe .\dist\PingDesk\App\PingDesk.dll --data "$PWD\test-data" --local --port 18843

Check the SHA-256 fingerprint of the generated certificate in another console.

    Get-FileHash .\test-data\server.cer -Algorithm SHA256

Open https://127.0.0.1:18843/ on that PC. Verify the fingerprint at the browser
warning, create a test administrator and add 127.0.0.1 without a group.
Wait for readings. Close and reopen the browser and check the history and CSV.
Press Ctrl+C to stop. Restart with the same folder to check persistence.
Only distribute the dist\PingDesk folder. Exclude test data and private keys.

### Code guide

- src/Program.cs runs the HTTPS server, endpoints, CSV streaming and command line.
- src/Monitoring.cs schedules server-side ICMP probes and calculates statistics.
- src/Database.cs owns the SQLite schema, configuration, history and backups.
- src/Accounts.cs handles salted password hashes, sessions and user administration.
- src/Installer.cs handles the Windows service, network access and file permissions.
- src/index.html contains the dashboard, charts and browser controls. Rebuild
  after editing it because it is embedded into the application.
- packaging contains the setup scripts, user guide and third-party notices.

</details>
