# Operations, backups and recovery

[Home](../README.md) · [Installation](installation.md) · [Using PingDesk](user-guide.md)

Use this guide for day-to-day administration and recovery. Keep the versioned package and its verified backup together. Credentials, device addresses, network history and notes are sensitive. Protect the unencrypted data directory and all off-server backup copies. Refer to the matching packaged platform guide before stopping or updating a service.

## Service and database safeguards

- **PDF and PNG checks.** Both installers test rendering before stopping a running service. Administrators can check storage, rendering and CSV in **System → Export readiness**. To test rendering alone, run `.\App\PingDesk.exe --check-exports` on Windows or `./App/PingDesk --check-exports` on Linux from the extracted folder.
- **Database and account safeguards.** Installed services refuse to start if their database is missing. Startup and backup checks catch more invalid settings and storage layouts. Creating an account in the dashboard rejects a duplicate username. Password replacement is a separate action.
- **Offline setup.** The optional `--setup-admin` command creates the first administrator with the service stopped. See the [Linux guide](../packaging/linux/README.md#optional-offline-setup).

- **Automatic backups.** With devices configured, the server keeps one `Backups/Daily.db` and one `Backups/Weekly.db`. Each verified replacement overwrites its own file at the first opportunity from 02:00 server time each day or week starting Monday. Older dated files stay in place. Backups default to on for new and upgraded installations without a saved preference. Administrators can clear **Automatic database backups** under **Settings → Server defaults**, then select **Save changes**. This keeps existing files and allows manual and upgrade backups. Check **System** for both schedules and any errors.
- **Manual Backup.** After disabling automatic backups and saving settings, an administrator can select **Manual Backup** under **Settings → Server defaults**. The server creates a separate, UTC-dated `Manual-…db` file in `Backups` inside its data directory, not a browser download. Allow free space for the database snapshot plus at least 1 GiB; the job checks this before copying. Unsaved edits are excluded. Wait for **Backup verified** and the filename. If status is unavailable, use **Check status** when offered or check the folder before trying again. Manual files stay outside daily and weekly rotation; protect them like the live database and manage their retention separately.
- **Windows upgrades.** Set a disabled service to Manual before upgrading. Setup briefly starts a stopped service to validate it, then leaves it stopped. It checks the installer-managed firewall rule and preserves configured service recovery actions.

## Windows maintenance and upgrades

Keep PingDesk on a trusted internal network. The application is unsigned. The SQLite database and backups contain network addresses, account names, password hashes, device notes, and history in unencrypted files. Restrict access to `%ProgramData%\PingDesk` and protect off-server copies.

- **Back up** by running `Backup.cmd` as administrator. Check **System** for backup status and certificate expiry.
- **Upgrade** by making a manual backup, extracting the new ZIP to a new folder, and running `Install.cmd` as administrator. Confirm the update, choose the protocol and network access, and refresh the dashboard. Keep the previous package and backup for rollback.
- **Remove the service** with `Remove Service.cmd`. Data and program folders remain on disk.

See the [operations guide](../packaging/START%20HERE.txt) for restoring backups, replacing certificates, recovering an administrator account, and sizing storage.

## Retention and scheduled backup health

**System** shows the clock lag and current cleanup cutoff.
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

## Upgrade recovery and rollback

The installers check the staged application before stopping monitoring. During the update, probes and edits wait for local readiness checks. If startup fails before acceptance, setup attempts to restore the previous installation and verified database. If setup is interrupted, rerun the same installer to finish recovery. Check service status after recovery. If the service was running before the update, also check for newly saved readings. After acceptance, automatic rollback is disabled to protect new data.

Run the packaged executable with `--version` to see the application version, source revision, input fingerprint and supported schema. **System → Storage and service → Build identity** displays the same information. On a source archive without Git metadata the revision may read `local`.

Use `--data <directory> --backup-now` for an automatically named backup or `--data <directory> --backup <new-file>` for a specific location. Backups are staged beside the destination and published only after verification. A forced stop may leave a hidden `.partial` file. Never restore it. Use `--backup-info <file>` to check a completed copy and read its schema, source build, creator and creation time. Older copies may lack this metadata. A backup created by a newer tool can still contain an older schema.

To roll back, stop the service and preserve the entire current data directory separately, including SQLite WAL and SHM files. Restore a **copy** of the verified pre-upgrade database as `PingDesk.db` in a clean location with the appropriate service permissions. Restore the matching executable, certificates and service settings before restarting. Never combine the restored copy with WAL or SHM files from another database. Check sign-in, historical readings and newly saved pings. Later readings remain in the preserved data directory. See the [Windows](../packaging/START%20HERE.txt) and [Linux](../packaging/linux/README.md) instructions.
