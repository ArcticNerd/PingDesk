# Install or upgrade PingDesk

[Home](../README.md) · [Using PingDesk](user-guide.md) · [Operations and recovery](operations.md)

Install on one server with a local data disk and access to the devices being monitored. Clients need only a browser. Choose a trusted network and restrict access before creating the first account. These instructions are for v1.4.2; for a different release, use the installer guide shipped with its package.

## Download PingDesk v1.4.2

**Upgrading from v1.4.1, v1.4.0 or v1.3.8?** Schema 122, saved devices, accounts, retained history and the device reachability timer carry forward. Keep the previous package and a verified pre-upgrade backup together. Refresh open dashboards to load the updated React interface. Upgrades from v1.3.0 through v1.3.7 also keep schema 122. Their timers start from new replies.

**Upgrading from v1.2.0?** PingDesk v1.4.2 migrates the database to schema 122. Never run v1.2.0 against schema 122. It can modify some tables even though it cannot save new readings. To roll back, restore the matching pre-upgrade database before starting the older service.

| Platform | Download | Verify | Install |
| --- | --- | --- | --- |
| Windows Server x64 | **[Windows ZIP](https://github.com/ArcticNerd/PingDesk/releases/download/v1.4.2/PingDesk-v1.4.2-Windows-x64.zip)** | [SHA-256](https://github.com/ArcticNerd/PingDesk/releases/download/v1.4.2/PingDesk-v1.4.2-Windows-x64.zip.sha256) | [Windows guide](https://github.com/ArcticNerd/PingDesk/blob/v1.4.2/packaging/START%20HERE.txt) |
| Linux x64 with systemd | **[Linux tar.gz](https://github.com/ArcticNerd/PingDesk/releases/download/v1.4.2/PingDesk-v1.4.2-Linux-x64.tar.gz)** | [SHA-256](https://github.com/ArcticNerd/PingDesk/releases/download/v1.4.2/PingDesk-v1.4.2-Linux-x64.tar.gz.sha256) | [Linux guide](https://github.com/ArcticNerd/PingDesk/blob/v1.4.2/packaging/linux/README.md) |

Both packages include .NET and SQLite. Third-party license and notice files are in `App`. The embedded React page includes browser dependency notices in the HTML source under `third-party-notices`. Download the archive for your server and extract it in full. GitHub’s **Source code** archives are for developers.

**[Release notes](https://github.com/ArcticNerd/PingDesk/releases/tag/v1.4.2)** · [Windows upgrade guide](https://github.com/ArcticNerd/PingDesk/blob/v1.4.2/packaging/START%20HERE.txt) · [Linux upgrade guide](https://github.com/ArcticNerd/PingDesk/blob/v1.4.2/packaging/linux/README.md#maintain-and-upgrade)

## Upgrade an existing installation

1. Read the version-specific schema guidance above and save a verified manual backup off the server. Keep the previous package and service/TLS settings.
2. Extract the new archive into a separate folder. On Windows, run `Install.cmd` as administrator. If the service is Disabled, set it to Manual before updating. On Linux, rerun `sudo ./install.sh`; omission of access flags preserves saved access settings. A successful Linux upgrade starts and enables the service; plan for monitoring to resume.
3. Refresh any open dashboards, verify the build identity, sign in, inspect retained history, and confirm a new reading if monitoring should be running.

See the [Windows upgrade guide](https://github.com/ArcticNerd/PingDesk/blob/v1.4.2/packaging/START%20HERE.txt), [Linux maintenance and upgrade instructions](https://github.com/ArcticNerd/PingDesk/blob/v1.4.2/packaging/linux/README.md#maintain-and-upgrade) and [recovery guide](operations.md#upgrade-recovery-and-rollback) before proceeding.

## First browser sign-in

Open the address printed by setup. On a fresh installation, enter an administrator username, choose a password of 12–256 characters and confirm it. PingDesk signs you in immediately. The same form works over HTTP or HTTPS, without a setup token or SSH. Existing accounts sign in as usual after an upgrade.

The first person to submit valid credentials becomes administrator. Restrict access to the intended clients before starting a shared installation. **HTTP sends passwords, session cookies and monitoring data in clear text.** For shared access, choose HTTPS and verify the server certificate before entering credentials.

## Install on Windows Server

Use Windows Server 2022 or 2025 (x64) with a local disk, administrator access, an available TCP port 8843, and permission to send ICMP echo requests to your devices. Users only need a browser.

1. Download or build the Windows ZIP and its matching `.sha256` file. Run `Get-FileHash .\PingDesk-v1.4.2-Windows-x64.zip -Algorithm SHA256` in PowerShell. Compare the result with the checksum before extracting the entire archive on the server. Keep the `App` folder next to `Install.cmd`.
2. Right-click **Install.cmd** and choose **Run as administrator**. Enter **Y** to install the Windows service.
3. Press Enter to keep HTTPS or answer **Y** to use HTTP. At the network prompt, press Enter for server-only access or **Y** for local subnet access on Domain and Private firewall profiles.
4. On the server, open the address printed by setup, either `https://127.0.0.1:8843/` or `http://127.0.0.1:8843/`. If the browser warns about the generated certificate, compare its SHA-256 fingerprint with the one printed by setup. Stop if they differ.
5. Complete the [first browser sign-in](#first-browser-sign-in). On **Dashboard**, enter `127.0.0.1` in **IP address or hostname**, select **Add devices**, then choose **Start monitoring**. The first readings should appear within a few seconds.

For shared access, create accounts under **Settings → User accounts** and share the server address printed by setup. The loopback address above works only on the server.

## Install on Linux

A fresh Linux service listens on all interfaces over HTTP. Restrict inbound TCP 8843 to trusted clients at the firewall before running the installer. From the directory containing the archive and its matching checksum, run the following commands on the server.

```sh
sha256sum -c PingDesk-v1.4.2-Linux-x64.tar.gz.sha256
tar xzf PingDesk-v1.4.2-Linux-x64.tar.gz
cd PingDesk
sudo ./install.sh
```

Open `http://SERVER:8843/` from your browser, substituting the server's hostname or IP address. For HTTPS from the first visit, install with `--https`. Add `--local` for server-only access. On upgrade, omitted flags keep the saved Linux access settings. To change an existing local-only installation to LAN HTTP, run `sudo ./install.sh --lan --http`.

On Ubuntu 22.04, 24.04 and 26.04 x64 with systemd, the installer uses APT only when prerequisites are missing. Use `--no-install-deps` to manage packages yourself. If any are missing, install the listed packages and rerun setup. See the [Linux guide](../packaging/linux/README.md#prerequisites) for prerequisites on other distributions.
