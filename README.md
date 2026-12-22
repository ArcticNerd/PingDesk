# PingDesk 1.0.1

Use the ready-made Windows x64 ZIP for a normal installation. See
[START HERE](packaging/START%20HERE.txt) for setup, daily use and recovery.

## Building on Windows x64

Use the x64 .NET 10 SDK. The original build used SDK 10.0.405 and runtime
10.0.16. PowerShell and access to the NuGet packages in src/packages.lock.json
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

## Local smoke test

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

## Code guide

- src/Program.cs runs the HTTPS server, endpoints, CSV streaming and command line.
- src/Monitoring.cs schedules server-side ICMP probes and calculates statistics.
- src/Database.cs owns the SQLite schema, configuration, history and backups.
- src/Accounts.cs handles salted password hashes, sessions and user administration.
- src/Installer.cs handles the Windows service, network access and file permissions.
- src/index.html contains the dashboard, charts and browser controls. Rebuild
  after editing it because it is embedded into the application.
- packaging contains the setup scripts, user guide and third-party notices.
