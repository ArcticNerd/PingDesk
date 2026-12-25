# PingDesk architecture

## Runtime boundaries

The ASP.NET Core host serves an embedded dashboard and the monitoring, history,
configuration, and export APIs. Accounts and sessions govern access. Monitoring runs independently of browser sessions.
[Host](../src/Program.cs), [React dashboard](../frontend/src/main.tsx), [Accounts](../src/Accounts.cs).

The React build embeds its scripts, styles and dependency notices in
[`src/index.html`](../src/index.html). The host reads that resource and
substitutes the application version when it starts. Hash routes stay in
the browser. No frontend process, external assets or server route fallback
are needed. See [decision 036](decisions.md) and the
[frontend build instructions](../frontend/README.md).

A method-and-route inventory declares the required access level for each
endpoint. Startup checks the inventory against mapped routes. Report access
additionally checks session ownership. Sign-in verifies the password outside
the writer gate, then rechecks the stored credentials and role under that gate
before issuing a session. A hosted cleanup removes expired sessions and login
attempt counters. Activity-note writes recheck the role and session under
the writer gate, so a queued request cannot write after revocation.
See [decision 027](decisions.md).

SQLite in WAL mode stores configuration, accounts, readings, incidents, gaps,
policy revisions, and activity. Report jobs generate files on the server.
[Storage](../src/Database.cs), [Export jobs](../src/Reports.cs), [Report graphics](../src/ReportGraphics.cs).

## First administrator

When the account table is empty the dashboard offers first-account setup.
Any client on the configured listener can submit a username and password over
HTTP or HTTPS. No setup code is generated. Limit access until enrollment
finishes. HTTP transmits credentials and session cookies in clear text.
The database transaction checks for existing accounts before inserting the
administrator. Browser setup starts a session on success. The optional
`--setup-admin` command works offline. See [decision 015](decisions.md).

## Scheduling and persistence

The scheduler reconciles active devices and effective intervals with one async
worker per device. A worker uses monotonic deadlines, staggers startup, and runs
at most one probe at a time. It records skipped slots after a delay or overrun.
DNS and ICMP run in the device worker. A shared writer batches observations and
gap records into SQLite transactions. Committed readings feed history, live
status, and incidents. Dependencies affect status and incident correlation.
Every device keeps its own schedule. [Monitoring](../src/Monitoring.cs),
[Storage](../src/Database.cs).

The hosted service supervises the scheduler, writer, watchdog and maintenance
loops together. A single bounded FIFO holds completed observations. Retiring a
worker cancels pending probes. Shutdown drains completed observations, and a
terminal writer failure releases producers waiting for capacity. A per-device
sequence cutoff protects live status, last reading and incidents after resume.
The dashboard's rolling metrics and history still include pre-pause readings.
Resume writes the cutoff with configuration and the sequence ledger. Restart
and backup restore recover it. Stores without this optional metadata have no
exact boundary for past resumes. See [decisions 002 and 017](decisions.md).

Each worker owns its cadence and a reference to the progress counters for
its activation. Pause, removal and effective interval changes retire the old
schedule at publication, even between scheduler polls. A delayed worker can
record missed deadlines strictly before that boundary. It cannot reserve a
new probe on the retired schedule or charge skips to a resumed activation.

## Live dashboard

A state request pins a deferred SQLite read transaction while capturing the
configuration, resume cutoffs and a copy of process counters. The writer gate
is released before the per-device scans. The read transaction ends before
HTTP serialization. Scheduler progress is sampled telemetry. A completed
check can still be waiting in the writer queue.

Live status uses a bounded copy of the latest committed readings in reservation
order, even when UTC moves outside the rolling chart. Freshness uses the
monotonic start tick. Each device retains at most 100 active observations.
Historical bins and the rolling loss percentage remain in UTC. The browser updates current status and scheduler details
even when the selected chart dates are fixed. Warning and critical require
an active acquisition streak under the current effective policy. The bounded
lookback can extend beyond the rolling chart for slow schedules. Offline
uses its own miss count. A restart, removal or pause clears the live streak.
See [decisions 022 and 033](decisions.md). A change of signed-in user or
role reloads the dashboard and user preferences. Detail requests share one
pending refresh and are cancelled on navigation. See [decision 018](decisions.md).

The **Up** timer measures wall-clock time since the first committed reply in
the current reachability run. Network failures reset the timer when the run
reaches the effective offline miss count. The timer state survives service
restart and device pause, including a reset recorded before shutdown. Current
status can remain pending until a fresh check commits. Packet loss and raw
incidents remain independent of the timer. Reachability during pauses and
service gaps is unknown. Existing stores learn timer state from new
readings. See [decision 035](decisions.md).

## Policy sequence and time

Effective limits are resolved field by field from the device, assigned groups in
priority order with parent-group inheritance, and server defaults. Probe start
captures a configuration snapshot, a sequence, and a UTC timestamp. A policy
revision records its first eligible probe sequence and its UTC effective time.
Historical classification looks up the latest revision effective at the probe's
sequence, even when a reading finishes after a configuration edit. UTC time
places readings and policy changes on the timeline. Legacy readings without a
matching revision have unverified thresholds. Current-policy views explicitly
apply the selected configuration's limits. Browser edits preserve the device's
existing cadence representation unless the operator changes the interval.
Server overrides and legacy fallback settings remain distinct. See
[decision 025](decisions.md). [Policy storage](../src/Database.cs),
[Probe and history readers](../src/Monitoring.cs).

## Loss, gaps, and coverage

Loss uses replies and recorded network failures as its denominator. DNS and local
ping errors are counted separately. Skipped deadlines are compressed runs of
scheduled slots. Paused periods, service gaps, and clock adjustments are tracked
separately from readings. The coverage reader associates pauses and skipped
slots with the affected interval. It estimates missing slots by nearest cadence
and allows an extra 999 ms when a timestamp lacks a fraction.
Startup subtracts documented pauses and existing downtime from inferred
service gaps. When reading older overlaps, only the portion of a service gap
outside a pause can mark coverage unknown. Raw rows are kept.
Legacy or unexplained gaps and recorded clock shifts can make coverage unknown.
Known coverage equals 100 × (replies + network failures) / (replies + network
failures + check errors + skipped slots + collisions). Each network failure
contributes its recorded interval to estimated no-reply time, which can exceed
the selected period. New incidents
count network failures and use monotonic elapsed duration. UTC places readings
and incident endpoints in selected periods. A partial incident can be clipped
when its recorded endpoints support it. Legacy or clock-adjusted records can
leave the selected overlap unknown. See [decision 019](decisions.md).
[Statistics](../src/Monitoring.cs), [Gap and incident storage](../src/Database.cs).

Dashboard, PNG and PDF charts use the same continuity rule. Missing or
interrupted buckets break the line. A mixed bucket can show a measured point
with an interruption marker and breaks the line on both sides. See
[decision 026](decisions.md).

## History and CSV

A history view captures its time bounds, configuration revision, and committed
sequence high-water mark. Late commits below the mark are excluded from existing
views. Each page reads from a short SQLite snapshot and orders by timestamp and
sequence. Views expire after at most 30 minutes or earlier when invalidated.
[History API](../src/Program.cs), [View lifecycle](../src/Database.cs).

Direct CSV uses the requested range, filters and threshold basis with its own
read snapshot. It exports formatted timestamps, reading IDs, result labels and policy
provenance. The server writes a temporary file before sending the response so
download speed cannot hold the database snapshot open. A report captures the
submitted selection, UTC bounds, filters and configuration, then opens one
database snapshot when generation starts. Explicit bounds must still fall
within retention at generation. The full-history option resolves the retained
span when generation begins. The snapshot can include late commits whose
timestamps are within the selected range. Comparison CSV aligns readings within
UTC seconds by per-device sequence order. See [decision 020](decisions.md).

The dashboard sends the detected browser time zone by default. The optional
`timeZone` field in `POST /api/reports` and query parameter on `GET /api/export`
accept UTC or a named IANA zone such as `America/Halifax`. Omitted or null
means UTC for compatibility. Invalid or unavailable names return HTTP 400.
The report status includes the resolved ID in `selection.timeZone`.
[ExportTime](../src/ExportTime.cs) formats each instant using the server's
time zone rules. Offsets can change inside a report. Selection, sort order,
comparison buckets and durations are independent of presentation.

`POST /api/reports` accepts `fullHistory: true` for a range resolved when
file generation starts. For fixed ranges, jobs recheck the selected devices
and retention bounds before writing a file. Direct `GET /api/export` requires
unique existing device IDs and a valid fixed range. File generation has a
two-minute budget and a 256 MiB free-space floor. History pages, chart series,
outage queries and file generation share three reader permits. A request can
wait up to five seconds for a permit. Interactive reads have a 30-second
execution budget. SQLite work is interruptible on cancellation. The snapshot
and permit end before file download. See [decision 028](decisions.md).
[CSV and snapshots](../src/Monitoring.cs), [Export jobs](../src/Reports.cs).

An outage read returns recent rows and an exact count from one SQLite snapshot.
The browser retains those rows while paging, using the selected range and
device list from that read. The browser view expires after 15 minutes or a
change in configuration revision. The server limits display rows to 10,000
and computes the longest selected
interruption across all matching incidents when timing is known. An outage
report rejects a selection with more than 10,000 matching incidents.
`GET /api/events` returns the incident array by default, with `X-PingDesk-Total`
and `X-PingDesk-Truncated` response headers. Pass `details=true` for a response
with the range, `items`, `total` and `truncated` fields. See
[decision 021](decisions.md). [Outage API](../src/Program.cs),
[Incident queries](../src/Monitoring.cs).

## Export readiness

Installer preflight draws text and generates PDF and PNG samples in memory.
The packaged `--check-exports` command runs the same graphics check without
opening the database. At runtime, administrator health requests and graphical
report jobs share a cached result from a child process. Restart after repairing
fonts or native libraries. Health requests and report submissions separately
check free space and write access in `Exports`. CSV report jobs skip the graphics
requirement. Direct CSV and report jobs account for in-progress and ready files
from one scratch directory and stop growth at the shared budget or free-space
reserve. A nonempty scratch directory without a valid ownership marker blocks
export readiness and leaves its files in place. Background cleanup retires
expired reports and retries failed removals.
Health exposes scratch usage, cleanup state and reader metrics. [Report jobs](../src/Reports.cs), [command line](../src/Program.cs).

## Schema and recovery

PingDesk validates supported layouts for schemas 0, 121, and 122. Installed
services require an existing store after initial preparation. An existing
database is backed up before migration. Migration to 122 runs
in a SQLite transaction and checks integrity before commit. Legacy schema 0
rebuilds and checks readings and incidents when present. Schema 122 adds policy
history. Backups are written to a temporary file beside the destination. Checks
cover SQLite integrity, required keys, sequence and device counters, settings
and account shape before publication with schema and build metadata. For schema 122,
inspection also checks the optional `resume_boundaries` table and the sequence
cutoffs stored in it. The device timer uses additive storage in schema 122.
Verified restores preserve the resume boundaries and timer state when
present. Backup inspection validates historical threshold policies on
schema 122. An unconfigured legacy copy with missing settings tables can
receive a structural-only result and cannot be used for automatic recovery. Startup and
installer preflight require them.

An administrator can submit `POST /api/backups/manual` with `{}` when
automatic backups are saved as off. The server reserves the copy slot
before responding with HTTP 202 and a job ID. HTTP 409 means the slot is
busy or the automatic schedule is enabled. The job runs independently of
the HTTP connection. `GET /api/backups/manual/{id}` is Admin-only and
reports running, completed with a filename, or failed with a safe message.
The service retains the latest 16 job states in memory. A restart clears
them. The browser holds an active ID per account in tab storage for reloads.

The web worker checks for room for the pinned snapshot plus a 1 GiB reserve.
It shares the scheduled copy's stepped SQLite reader, checks for cancellation
at shutdown and has a 15-minute cancellation budget. Verified manual files
are published separately under `Backups`. No schema change is required.

Maintenance checks two independent backup files about once per minute.
Each period uses server local time, with Monday as the start of the week.
The automatic backup preference lives in configuration and defaults to
enabled if absent. Scheduled copies use cancellable backup steps and
verification while holding a dedicated read snapshot. A previous verified
file stays in place until the staged copy is verified and published. Server
health also shows retention lag and the cleanup cutoff. Offline clock
confirmation requires the instance lock and records an audit entry. See
[decisions 023–024](decisions.md). See [decisions 009–011 and 015](decisions.md) for replacement,
first-account creation and Windows service policy. [Database](../src/Database.cs),
[backup fixtures](../qa/BackupChecks.cs).

The Linux installer defaults fresh services to LAN HTTP. Existing services
keep saved settings, with local HTTPS as the unit fallback. On Ubuntu 22.04,
24.04 and 26.04 the installer checks packages before staging and automatically
installs any missing prerequisites unless `--no-install-deps` was supplied.
Windows and Linux installers stage and preflight the candidate. The readiness
gate holds probes and edits until acceptance. An interrupted update can resume
recovery from its journal. Before acceptance, failed startup can trigger recovery
of the previous installation and verified database. After acceptance, recovery
preserves candidate data. Manual rollback pairs the matching executable with a
copy of the verified pre-upgrade database in a clean data location. Preserve the
current data directory and its SQLite sidecars separately. [Deployment](../src/Deployment.cs),
[Windows installer](../src/Installer.cs), [Windows policy](../src/WindowsPolicy.cs), [Windows guide](../packaging/START%20HERE.txt),
[Linux installer](../packaging/linux/install.sh), [Linux guide](../packaging/linux/README.md).

## Release and verification

The [ordinary-change workflow](../.github/workflows/verify.yml) builds the
server and runs offline regression fixtures on Windows and Linux with read-only
repository permissions. Installation and draft release jobs remain separate.
The build script performs locked restore and produces self-contained Windows x64
ZIP and Linux x64 tar.gz archives with SHA-256 sidecars. Build identity includes
the project version, source revision, and inputs fingerprint. The workflow runs
storage QA, the packaged loopback smoke test, and the platform service start
check. On a pushed matching version tag, it verifies both archive checksums and
creates a draft for maintainer review. The maintainer reviews the draft and
publishes the release separately. [Build](../Build.ps1),
[Project version](../src/PingDesk.csproj), [Release workflow](../.github/workflows/release.yml).

Storage QA covers retention, statistics, incidents, dependency handling,
[probe outcomes and resume](../qa/ProbeTests.cs), [task failure and writer
shutdown](../qa/ServiceChecks.cs), [retired schedules](../qa/ScheduleChecks.cs),
[live consistency](../qa/LiveChecks.cs) and simulated scheduler isolation.
The [React fixtures](../frontend/tests) run separately with Playwright.
The [legacy checks](../qa/dashboard.cjs) target only the preserved recovery page. Package
smoke tests exercise loopback HTTP and HTTPS, roles, readings, exports, restart,
and backup. Hosted service checks exercise fresh installation and startup. The
[roadmap](roadmap.md) tracks interrupted upgrades and sustained load. [Storage QA](../qa/Program.cs),
[Package smoke test](../qa/smoke.py), [Development guide](../README.md#development).

## Scheduling and reporting boundaries

Scheduler reconciliation checks explicit device intervals before resolving
inherited policy. Storage tests enter the device-aware reservation path.
A zero in the legacy live collisions field has no measurement behind it
when `collisionTracking` is false. Stored historical events remain valid.

`Readings.WriteRaw` owns raw CSV headers, traversal, filtering and policy
lookup. Each caller owns its snapshot, cancellation, scratch storage and
download lifetime. Comparison CSV has separate row alignment rules.
