# PingDesk

**Self-hosted network monitoring for Windows and Linux.**

Monitor ICMP reachability, latency and packet loss from one server. See live status, investigate when devices dropped offline, compare their histories and export evidence for troubleshooting. The monitoring service keeps running even when you close your browser.

**[Download v1.4.3](https://github.com/ArcticNerd/PingDesk/releases/tag/v1.4.3)** · [What changed](docs/releases/v1.4.3.md) · [Documentation](#documentation)

![PingDesk v1.4.1 React dashboard showing eight simulated devices](docs/screenshots/v1.4.1-dashboard.png)

*Default dashboard, captured in v1.4.1 using simulated devices and readings. See [screenshots](docs/screenshots/README.md).*

## Features

- **Live dashboard:** device cards or compact tables, latency trends, status, jitter, loss, groups and favourites.
- **Historical analysis:** review individual readings and outages, select a time range, zoom graphs, or compare up to eight devices.
- **Independent schedules:** configure per-device intervals from 1 to 3,600 seconds, latency and loss thresholds, and consecutive misses before offline; the default interval is five seconds.
- **Reports:** preview and download PDF, CSV and PNG; export timestamps in local time, UTC or a named time zone.
- **Local storage:** SQLite history with a default 90-day retention period, automatic daily and weekly backup files, and role-based accounts.
- **Parent devices:** flag a possible upstream outage while monitoring each device independently.

## Download

| Platform | v1.4.3 package | Checksum | Versioned instructions |
| --- | --- | --- | --- |
| Windows Server x64 | [Windows ZIP](https://github.com/ArcticNerd/PingDesk/releases/download/v1.4.3/PingDesk-v1.4.3-Windows-x64.zip) | [SHA-256](https://github.com/ArcticNerd/PingDesk/releases/download/v1.4.3/PingDesk-v1.4.3-Windows-x64.zip.sha256) | [Windows guide](https://github.com/ArcticNerd/PingDesk/blob/v1.4.3/packaging/START%20HERE.txt) |
| Linux x64 (systemd) | [Linux tar.gz](https://github.com/ArcticNerd/PingDesk/releases/download/v1.4.3/PingDesk-v1.4.3-Linux-x64.tar.gz) | [SHA-256](https://github.com/ArcticNerd/PingDesk/releases/download/v1.4.3/PingDesk-v1.4.3-Linux-x64.tar.gz.sha256) | [Linux guide](https://github.com/ArcticNerd/PingDesk/blob/v1.4.3/packaging/linux/README.md) |

Runtime and SQLite are included; Node.js is not required. Linux needs system prerequisites. Download the platform package, not GitHub's source code archive. Extract it in full. Keep the checksum and `BuildManifest.json` with the package.

## Quick start

**Before installing:** restrict TCP 8843 to trusted clients. The first person to submit valid credentials becomes administrator. Use HTTPS for shared access and verify the server certificate before entering credentials.

### Windows Server

For Windows Server 2022 or 2025 (x64), with a local disk and administrator access:

1. Verify the ZIP with `Get-FileHash .\PingDesk-v1.4.3-Windows-x64.zip -Algorithm SHA256` and compare it to the downloaded checksum.
2. Extract the archive. Run `Install.cmd` as administrator, accept installation and choose HTTPS and server-only or local-subnet access.
3. Open the address printed by setup (default local HTTPS: `https://127.0.0.1:8843/`). Verify the certificate fingerprint, create the administrator account, and sign in.

### Linux

For glibc x64 with systemd; automated prerequisite installation is available on Ubuntu 22.04, 24.04 and 26.04. From the directory with the archive and its checksum:

```sh
sha256sum -c PingDesk-v1.4.3-Linux-x64.tar.gz.sha256
tar xzf PingDesk-v1.4.3-Linux-x64.tar.gz
cd PingDesk
sudo ./install.sh --local --https
```

Open `https://127.0.0.1:8843/` on the server, verify the certificate and create the administrator account. For shared access use `--lan --https` instead with inbound access restricted at the firewall. Linux setup does not change firewall rules. The unqualified installer defaults to LAN HTTP on a fresh install; [see protocol and access options](docs/installation.md#install-on-linux).

### Add your first target

On **Dashboard**, enter `127.0.0.1` in **IP address or hostname**, select **Add devices** and confirm **Start monitoring**. Select a device to open its Graph, Ping history, Outages or Statistics.

## Upgrading?

Back up your database, keep the previous package, extract the new package separately and run the installer. Refresh open browser dashboards after upgrading. v1.4.3 retains schema 122; upgrades from v1.2.0 migrate to schema 122. **Never start v1.2.0 against an upgraded database.** Restoring a matching pre-upgrade backup is required for rollback. Read the [upgrade instructions](docs/installation.md#upgrade-an-existing-installation) and [recovery guide](docs/operations.md#upgrade-recovery-and-rollback) before starting.

## Documentation

| Guide | What it covers |
| --- | --- |
| [Install and upgrade](docs/installation.md) | Windows/Linux setup, first account and platform requirements |
| [User guide](docs/user-guide.md) | Dashboard, comparisons, thresholds, device management, account roles and exports |
| [Operations and recovery](docs/operations.md) | Backups, retention, service maintenance, recovery and rollback |
| [Release notes](https://github.com/ArcticNerd/PingDesk/releases) | Releases, changes and limitations |
| [Development](docs/development.md) | Build, tests, packaging and source layout |

## Important to know

- Checks originate from the PingDesk server, not your browser. A missed ICMP reply can also mean filtering; it is not proof that a device or service failed.
- The **Up** timer measures elapsed reachability from the first confirmed reply or the last confirmed recovery. It can include pauses and periods of unknown coverage. Individual missed replies still affect packet loss. See [history and export semantics](docs/user-guide.md#history-and-export-consistency).
- The database and backups are not encrypted at rest. Restrict their filesystem permissions, protect off-server backups and avoid storing credentials in device notes or URLs. HTTP exposes credentials and session data.
- The application is unsigned. Use the official release checksums and keep the service on a trusted internal network.

## Development

PingDesk uses .NET 10, SQLite and an embedded React/TypeScript frontend. Start with the [development guide](docs/development.md), [architecture](docs/architecture.md), [frontend guide](frontend/README.md) and [reliability roadmap](docs/roadmap.md). GitHub Actions runs Windows and Linux regression checks, including frontend bundle consistency and browser/API fixtures.

## How AI was used

**PingDesk was created largely with AI.** The project maintainer chose the features and guided development. AI wrote much of the application code, tests, packaging scripts and documentation.

Please [report issues](https://github.com/ArcticNerd/PingDesk/issues) with your PingDesk version, operating system, reproduction steps and expected result. Remove private network details and sensitive data from examples.
