# Develop and verify PingDesk

[Home](../README.md) · [Architecture](architecture.md) · [Decisions](decisions.md) · [Reliability roadmap](roadmap.md)

The released React UI is bundled into a self-contained .NET application. Keep changes in isolated worktrees and run the relevant regression checks before integrating. Read the [engineering guidance](../AGENTS.md) first.

## Building on Windows or Linux x64

Use PowerShell 7.4+, the x64 .NET 10 SDK (tested with 10.0.405), and access to NuGet. Python 3.12+ is needed for the packaged smoke test.

    pwsh -File ./Build.ps1
    dotnet restore qa/Storage.csproj --locked-mode
    dotnet run --project qa/Storage.csproj --no-restore

The normal build embeds the committed React dashboard. To rebuild the UI, use Node 24 and pnpm 11.25.0 in `frontend/`. Run `pnpm install --frozen-lockfile`, `pnpm build` and `pnpm test`. The current embed and candidate packaging scripts intentionally require the dedicated `development-ui` branch; follow the [frontend guide](../frontend/README.md) for embedding reviewed changes and validating the resulting bundle against the packaged server.

Keep the archive's `BuildManifest.json` with your release records. It lists source input hashes, target platform, dependency versions, SDK, runtimes and build identity. Compare that identity with `--version`, **System → Storage and service → Build identity** and `createdBy` from `--backup-info FILE` on a new backup. The separate `sourceBuild` field describes the source database and may identify an older build. The bundled third-party license files apply to those components. PingDesk's own terms remain unchanged.

The build uses locked restore and creates self-contained archives and SHA-256 files in `dist/`. Use `-Target linux-x64` or `-Target win-x64` to build one package. Use `-DotNetRoot` to specify a portable SDK. Each publish uses a new staging folder under `work/build/`.

Test the archive matching your current OS. The test starts a temporary loopback server, checks HTTP and HTTPS, creates a test account, pings loopback, checks role permissions, device metadata, activity notes and PDF, PNG and CSV exports, restarts the server and checks a database backup. It leaves services and firewall rules alone.

    python qa/smoke.py dist/PingDesk-v1.4.1-Windows-x64.zip
    python3 qa/smoke.py dist/PingDesk-v1.4.1-Linux-x64.tar.gz

Run `python qa/export_timezones.py <published-executable>` for the dedicated
export checks. Supply the extracted `App/PingDesk.exe` or `App/PingDesk` path.
The test uses Python 3.12+, Pillow, pypdfium2 and IANA time zone data
(`tzdata` on Windows). These are test dependencies only.

The **Verify changes** workflow runs locked .NET restore/build, storage regressions and the React type-check/build, embedded-bundle comparison and API/browser checks on Windows and Ubuntu. Run **Build and test PingDesk** in GitHub Actions for packaged build artifacts. A pushed version tag matching the project version (for example `v1.4.1`) creates a draft release after both platform jobs pass. The workflow checks fresh service installation and startup on disposable Windows and Ubuntu runners. Upgrade, interrupted recovery and sustained load checks are tracked in the [reliability roadmap](roadmap.md). Review the draft and use the versioned release notes as its body before publishing.

## Code guide

- src/Program.cs runs the HTTP or HTTPS server, endpoints, CSV downloads and command line.
- src/Monitoring.cs schedules server-side ICMP probes and calculates statistics.
- src/Database.cs owns the SQLite schema, configuration, history and backups.
- src/Accounts.cs handles salted password hashes, sessions and user administration.
- src/Reports.cs manages export jobs and CSV layouts. src/ReportGraphics.cs draws PDFs and PNGs.
- src/Installer.cs handles the Windows service, network access and file permissions.
- src/Deployment.cs handles update checks, recovery snapshots, startup verification and rollback on both platforms.
- frontend/src contains the React dashboard, charts and browser controls.
  Run `pnpm embed` in frontend to regenerate the embedded src/index.html.
- packaging contains the setup scripts, user guide and third-party notices.

See the [architecture](architecture.md), [monitoring decisions](decisions.md) and [v1.4.1 release notes](releases/v1.4.1.md).
