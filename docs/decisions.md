# Monitoring decisions

These decisions cover released versions and the current development build. See the
[architecture](architecture.md) and [follow-up checks](roadmap.md).

## 001 · Keep measurement outcomes separate

**Existing contract, covered by regression tests.** Received replies and network
failures form the packet-loss denominator. Local and DNS failures count as check
errors. Missed deadlines count as skipped slots. Both reduce known coverage.
Only network failures increase the incident loss count. A successful response
closes an incident. A control-plane interruption can end one without evidence
of recovery. Raw CSV has one row per recorded check, including check errors.

## 002 · Order live observations by probe reservation across resume

**Accepted.** A pre-pause timeout may finish after a later success. Multiple
operations can also share a UTC second. At resume, capture the sequence already
reserved under the same lock as policy publication. Preserve older samples in
history, rolling aggregate metrics and exports. Exclude them from live status
classification, last value, per-device completion and save progress, and
incident transitions. Ordinary threshold changes preserve in-flight checks.

The original implementation through v1.3.3 kept the cutoff in memory. Decision
017 extends its lifetime through restart. Startup still clears status and
interrupts open incidents. A new network outcome restores reachability status.
A recent DNS or local check error can remain visible until it ages out or
another result arrives.

## 003 · Drain completed results through one bounded queue

**Accepted.** A second queue for interrupted writes could be starved by an
empty open primary queue, or deliver an old failure after a newer reply.
Each worker now waits for space in a single FIFO once it has a result. A
retiring worker can remain pending until storage recovers. This applies
backpressure and keeps writes ordered per device.

During normal shutdown, the scheduler joins producers, closes the channel and
lets the writer drain. During a storage outage the writer retries. Stopping
wakes a pending retry. A failed final append logs the unsaved record count,
faults the writer and releases blocked producers. A compressed gap counts as
one record. A forced stop or persistent storage failure can still lose data.

## 004 · Supervise all required monitoring loops

**Accepted.** A single failed task could leave the dashboard serving stale
results indefinitely. An unexpected exit of the scheduler, writer, watchdog or
maintenance loop triggers sibling cancellation and propagates failure to the
host. Scheduler faults signal cancellation before joining blocked producers.
Recoverable storage and backup errors retain their existing retry behavior.
The installer readiness gate still delays maintenance and probes until approval.
A faulted monitoring task produces a nonzero process exit even when the host
returns normally. Service-manager restart behavior needs platform tests.

## 005 · Verify settings in the backup copy

**Original v1.3.0 decision, extended by 006.** SQLite integrity can pass for a malformed configuration. Inspect
the staged database before publication, including unmarked copies passed to
the inspection command. For schema 122 check the account columns, read the
configuration and validate its policies. Fresh databases may have empty tables.
Older layouts may lack settings tables. Decision 006 now checks any stored
legacy configuration against the policy rules needed after migration. These
checks cannot certify every stored value or replace a restore drill. Keep
the original data when a backup is rejected.

## 006 · Distinguish provisioning, opening and restoring

The installer provisions a fresh database during preparation. Installed commands
then pass `--existing` so a missing volume or database stops startup. Previously
installed launch commands gain this flag when the installer updates them. Standalone
first launch still permits a new path. An existing empty file is never treated
as permission to provision. Startup, preflight and backup verification share a
schema-aware validator. Only inspection permits an unconfigured legacy layout
without settings tables. Restore rehearsals operate on disposable copies.

The current sample key begins with device and time. Verifying the sequence
bound against the ledger therefore requires a scan. Measure startup against
service timeouts on large, cold stores before release. Do not infer capacity
from the small offline fixtures.

## 007 · Retain only backups known to be automatic

**Dated rotation, superseded by 009.** A daily name is insufficient evidence of ownership. Match the calendar date
against verified daily metadata in server local time. Preserve manual, upgrade,
unmarked, inconsistent and future files. A collision at today's destination
reports a backup error. Health rechecks metadata on cached files. Rotation uses
full inspection even when size and modification time match a cached entry.
Changing the host time zone can cause an old copy to be conservatively retained.

## 008 · Separate account operations

The dashboard sends an explicit `action` to `POST /api/users`. Use `create`
to reject a duplicate, `change-role` to preserve credentials, `replace-password`
to rotate them and `remove` to delete. The server rechecks the acting session
and administrator role at mutation time. Concurrent demotions must leave an
administrator. An offline reset requires a stopped service, exclusive access
and a valid password entered interactively.

For compatibility, a legacy password-bearing request without an action still
edits an exact existing username. A case-only mismatch returns a conflict.
Refresh older dashboards after upgrading. Clients creating accounts should
always specify `create` to prevent accidental replacement.

## 009 · Replace only the daily and weekly automatic copies

Keep one recovery point per day and one per week in fixed files `Daily.db`
and `Weekly.db`. This bounds automatic storage while keeping a second
recovery interval. Both can contain the same data on Monday. Leave older
dated files and manual and upgrade backups untouched.

With devices configured, each period becomes eligible from 02:00 local
time. Weeks start Monday. Verify the existing file and its kind before
replacement. Reject future periods, mismatched metadata and SQLite sidecars.
Stage and verify the new copy beside the destination. Recheck the destination
and configuration before switching files. A conflict in one file does not
prevent the other schedule from running.

Only administrators can change the shared switch. A missing preference
defaults to enabled. A client omitting it on save preserves the previous
choice. Disabling it leaves existing files and manual and upgrade operations
intact. The configuration change requires no schema migration.

## 010 · Create the first administrator from an interactive terminal

**v1.3.1 installer behavior, superseded by 014.**
A headless server can establish its first account without a browser on the
host. The Linux installer prompts only for an interactive new installation
with no accounts, bound to the pending installation ID. Unattended setup
defers creation. The separate `--setup-admin` command requires a stopped
instance, an existing store and no pending update. Passwords are entered
twice with echo disabled. Browser setup still requires loopback. Both paths
check for an empty account table inside the creation transaction. Account
recovery remains a separate operation.

## 011 · Preserve Windows service intent during upgrades

Validate a stopped service behind the readiness gate, then stop it before
acceptance. Preserve Manual or Automatic startup and require an administrator
to enable a disabled service before updating. Supply default restart actions
only when missing. After monitoring shutdown and writer drain, a fatal Windows
service fault exits the process so the service manager can apply recovery.

Check firewall ownership and scope before changing a rule. Windows removes
rules by name, so ambiguous duplicates can affect unrelated access. Stop on
ownership conflicts. Record the prior valid rule for rollback and the chosen
access mode for recovery after acceptance. Native service, reboot and firewall
tests remain necessary.

## 012 · Ask before installing system packages (superseded by 016)

On Ubuntu 24.04, compare installed packages with the explicit prerequisite
list before staging a new installation or upgrade. Run APT only when packages
are missing and the operator confirms or passes `--install-deps`. An empty
answer declines. Without approval, print the missing packages and stop.
Recheck after installation. Package changes persist independently of PingDesk
rollback. Other distributions use manual provisioning because package names
and versions vary. See the [Linux guide](../packaging/linux/README.md#prerequisites).

## 013 · Test graphics separately from export storage

A package list cannot establish that Skia can find a font and draw text.
Require a real PDF and PNG rendering check in both installers before stopping
a running service. Offer `--check-exports` for the same test without a database.
The running server isolates this native check in a child process and caches
the result until restart. This limits repeated work and exposure to native
failures. Storage availability can change at any time, so check it separately
for each report request and administrator health check. A graphics failure
blocks graphical reports while leaving CSV available when storage permits.

## 014 · Create the first administrator in the browser (revised by 015)

Decouple Linux installation from account creation so interactive and unattended
installs both start the service without requesting PingDesk credentials. Retain
the Ubuntu package consent prompt and optional offline `--setup-admin` command.
Keep local HTTPS as the Linux default.

A remote client reaching an empty installation must demonstrate access to the
server before claiming it. Direct LAN setup requires HTTPS and a one-time code
read from `first-admin.code` in the server data directory. Opening the remote
setup page generates the code. Its lifetime is limited to ten minutes in one
server process. A restart or successful account creation invalidates it.
The code cannot recover an existing account.

Loopback remains trusted for first setup. An SSH tunnel to loopback therefore
works without a code. Complete setup before exposing any local proxy that
would let remote users appear to connect from loopback. Keep the empty-table
check in the creation transaction so only one request can claim the account.

## 015 · Let the first browser create the administrator

Headless setup should work without console access. Accept the credentials on
any configured HTTP or HTTPS listener while there are no accounts. Keep the
transactional empty-table check, password validation, sign-in and throttling.
This replaces the proof of server access in 014. The first valid submission
wins, so restrict network access before the service starts.

Default new Linux service installations to LAN HTTP. This exposes credentials
and sessions to anyone who can observe the traffic. Keep HTTPS and loopback
available explicitly. Retain saved settings on upgrades and the service unit's
local HTTPS fallback for missing settings. Standalone and Windows listener
choices are unchanged.

## 016 · Install missing Ubuntu runtime packages automatically

Replace the prompt in 012 with a noninteractive APT step on Ubuntu 22.04,
24.04 and 26.04. Match ICU and OpenSSL packages to the release. Skip APT
when all packages are present. Support `--no-install-deps` for managed hosts
and keep `--install-deps` compatible. Stop before staging if a dependency
is missing after installation. Service rollback cannot undo APT changes.

## 017 · Preserve activation and schedule boundaries

Record the reservation high watermark on resume in the optional
`resume_boundaries` table. The same SQLite transaction publishes configuration,
policy and ledger changes. Validate the stored sequence against the ledger
during startup and backup checks. Delete the row on device removal. Existing
schema 122 databases remain readable. Older releases never recorded the
cutoff, so the first upgrade cannot reconstruct past resumes from UTC times.

A schedule owns deadlines up to, but excluding, its monotonic retirement
timestamp. Pause, removal or a change of effective interval ends that
schedule. A threshold-only change leaves the schedule in place. A completed
reading still enters the same FIFO, even under backpressure. A paused or
resumed device cannot inherit its old worker's progress. Per-device incident
transitions rely on ordered delivery from a single worker per device.

## 018 · Keep current status separate from the selected period

Read the dashboard's samples, gaps, status and incidents through one WAL
snapshot. Capture control state at the same boundary and release the write
gate before scanning history. The ordinary time-ordered scan also tracks the
latest successful sequence. If sequence order diverges from UTC, recount only
network failures acquired after that reply for the live streak. DNS and
local failures remain check errors. Rolling loss still uses the configured threshold and the active readings in
the current window. Decision 022 adds a consecutive-check requirement to live
warning and critical status.

Let a slow detail read finish for an unchanged selection, with at most one
refresh queued. Discard superseded views and time out detail reads after
120 seconds. A live poll times out after 30 seconds, marks the detail stale
and permits a retry. Poll intervals use a monotonic browser clock. A failed
read after an ambiguous configuration save must leave editing disabled
until reload. On an identity or role change, reload even at the same
configuration revision to discard dialogs, requests and cached preferences.

## 019 · Distinguish schedule coverage and outage timing

Associate each possible missing slot with pause intervals and skipped runs
that overlap its own cadence. Infer missing slots by nearest cadence, with
an extra 999 ms tolerance when either timestamp lacks a fraction.
Mark remaining gaps and clock discontinuities as unknown. Check errors, skips
and collisions reduce known coverage. Replies and network failures alone
determine loss. Summing each failure's recorded interval estimates no-reply
time, which can exceed the selected period.

Use the acquisition sequence for live streaks, UTC for range membership and
monotonic time for new incident durations. Keep elapsed duration for an
incident fully within a selection. Clip a partial incident when precise
endpoints support the overlap. Return unknown for an ambiguous partial
duration. Preserve available legacy evidence and label approximate durations
and legacy failed-check counts.

## 020 · Carry the submitted export selection through generation

Capture displayed UTC bounds when opening an export from a displayed
period. Send the selected device IDs, bounds, threshold basis, ping filter
and any numeric cutoff with the request. Reject invalid dates, missing or
duplicate devices and unsupported filter combinations before generation.
A ping filter applies to raw CSV rows and PDF individual ping tables. Summary
statistics and charts in the same PDF describe the full period.

A queued report captures configuration at submission and shares one database
snapshot taken when generation starts. Resolve the full-history option from
the retained span at generation and reject explicit ranges that age out before
that snapshot. Separate jobs, direct CSV and an
already paged browser view can therefore contain different late commits.
Combined, per-device and direct CSV preserve reading identity, available UTC
fractions and policy provenance. Comparison CSV groups by UTC second and
pairs repeated readings by per-device sequence within each second. Missing
counterparts produce empty cells. Raw layouts preserve evidence for
cross-device analysis that needs the original timestamps and reading IDs.

## 021 · Keep outage totals and browsing independent of the row cap

Read the exact count and the longest selected interruption across the whole
matching set. Mark the longest duration approximate when an estimate enters
the result. Show unknown when a required duration cannot be determined.
Return up to 10,000 recent rows, ordered by start and incident ID, with a
truncation indication. Hold that response and its scope while paging in the
browser for up to 15 minutes or until the configuration revision changes.
Refresh opens a new snapshot with current
closures, new incidents and updated upstream context.

An outage report reuses the selected period and devices and reads its own
snapshot at generation. Reject more than 10,000 matches with a request for
a shorter period or fewer devices so the resulting file can be complete.
Possible upstream attribution uses the configured dependency tree and
overlapping intervals.

## 022 · Require consecutive results for live alerts

Resolve the consecutive count as a regular policy field through device,
group and server settings. The supported range is 1–100. When absent,
including on upgrade, the effective default is three. Existing warning and
critical thresholds still determine severity. Apply them to the latest active
readings in reservation order, after the resume cutoff. A bounded lookback
can reach beyond the rolling chart to collect results at slow cadences.

Warning and critical latency each require the full number of consecutive
replies strictly above their respective threshold. A loss alert requires a
separate run of consecutive network failures plus the corresponding rolling
loss level. Replies break the network-failure run. Local and DNS check
errors break both alert streaks. Offline uses its independent miss count
and takes precedence over loss alerts. Individual historical classifications
and network incident recording continue to use their existing rules.

## 023 · Make retention reconciliation explicit

The last persisted safe time can be days behind UTC after downtime. The same
evidence also fits an incorrect forward clock change. Keep automatic cleanup
conservative and expose both the lag and the current cutoff. An offline operator
can confirm UTC using the service lock and the current schema. The next cleanup
then applies the existing retention policy. Confirmation writes a ledger update
and an audit row in the same transaction.

## 024 · Cancel scheduled backups cooperatively

Pin a deferred read snapshot across scheduled SQLite backup steps of 128 pages
so writer commits cannot force repeated restarts. Check cancellation between
steps and during SQLite verification. A short busy timeout applies to the
dedicated source reader. Keep the previous verified file until publication.
Failed or interrupted staging never marks a new file ready. A pinned reader
can increase WAL usage during a large copy. A blocked kernel I/O call can still
delay cancellation. Manual and pre-upgrade copies retain their synchronous path.

## 025 · Preserve policy overrides during edits

Read both accepted device interval representations and preserve the existing
form when a metadata edit leaves the effective interval unchanged. Explicit
changes, including bulk edits, use the same rules. Clearing a device override
restores inherited cadence. Existing top-level precedence is preserved. Keep
the server warning and interval overrides separate from their fallback values.

## 026 · Mark interruptions and break chart lines

Use the same continuity rule in the browser, PNG and PDF. An empty bucket
ends the trace. A bucket with network failures, pauses, skipped slots,
check errors or unknown coverage ends the trace and marks each observed
interruption type. If it also contains a measurement, show the point without
connecting it to either neighbor. Retain the original readings and statistics.

## 027 · Declare route roles and revalidate login before issuing sessions

Classify mapped route methods by public access or minimum role and validate
the inventory at startup. Keep the loopback upgrade readiness check separate.
Report status, cancellation and download still require the owning session.

Capture the credential and role, derive the password hash outside the writer
gate, and compare with the current account under the gate before issuing the
session. Keep the existing hash cost. First setup verifies the empty account
table in its write transaction. A periodic task removes expired tickets and
attempt counters. Logout and account changes revoke affected tickets promptly.

## 028 · Bound history work and account for temporary exports together

Use three reader permits for series, history, outages and export generation.
Wait for a permit for at most five seconds. Allow 30 seconds for an
interactive read and two minutes for export generation. Cancel SQLite work
on request cancellation or budget expiry and release the permit and snapshot.
Download from the staged file after the reader has closed.

Account for direct CSV and report files together in the server-owned
`Exports/.pingdesk-tmp` directory. Charge bytes until the file is removed and
check the shared budget and 256 MiB free-space reserve while growing files.
Keep active downloads valid during retirement. Reconcile owned orphan files on
startup and retry pending deletions. Validate the scratch ownership marker
before adopting existing files. Preserve unmarked nonempty directories and
report that export storage is unavailable. Health exposes current use, cleanup
failures and read counters.

## 029 · Record release inputs and keep licensing scopes distinct

Keep each target's build manifest with its archive. Record source input
hashes and the resolved tool and dependency versions so operators can
compare the package with runtime and backup identities. Archive checksums
cover the distributed bytes. The input fingerprint alone cannot establish
the authenticity of a download.

The owner chose to retain PingDesk's existing terms. Third-party notices
describe bundled components and do not assign a license to PingDesk.

## 030 · Test production paths and preserve historical evidence

Exercise real schedule activation and device-aware reservations with
synthetic probes. Keep the legacy numeric collisions field for API clients
and signal that live collision tracking is unavailable. Continue reading
historical collision records. Share raw CSV traversal across transports
while retaining their separate resource lifetimes and comparison layout.

## 031 · Match interactive comparison to a single report panel

Keep the original device as the primary series and include up to seven
additional devices. This matches the number of traces in one PNG or PDF
comparison panel. Use the same time bounds and bins for each series.
Limit simultaneous reads to two so one dashboard does not take all three
shared history permits. Export selection can still include more devices.

## 032 · Choose the output time zone at export submission

The dashboard defaults to browser local time and offers UTC and a custom
IANA zone. Resolve the name once per job or direct CSV request. Convert each
timestamp separately so both occurrences of a repeated hour remain distinct.
The same choice applies to preview, graphics and CSV. Use numeric offsets
for non-UTC timestamps and filesystem-safe names for downloads.

Keep range inputs in the browser's local time and persist instants as before.
This preserves the selected readings across formats and avoids changing
existing clients that omit the time zone and expect UTC.

## 033 · Separate live evidence from the chart window

The sequence assigned at probe reservation orders results. Publish the
last 100 committed outcomes per device after the database transaction and
copy them under the same gate as the pinned dashboard snapshot. This
matches the maximum alert count and avoids sorting the retention period.
Check freshness against the monotonic start tick. An older completion may
interrupt a streak but cannot rewind the last committed reading or status.

A UTC window cannot reliably reconstruct the current sequence after a clock
step. A fresh service run starts pending, with a new alert streak. This
supersedes cross-restart lookback in decision 022. Slow devices may take
longer to alert after a restart. The rolling loss denominator still comes
from eligible readings in the selected UTC window. If a qualifying loss
streak cannot be evaluated against that window, prefer pending to a wrong
rate classification. Offline still has its independent incident threshold.

## 034 · Keep intentional pauses separate from inferred downtime

Use inclusive second ranges. On restart fill only the portions between the
last sample and startup that lack a recorded pause or service gap. At read
time subtract pauses from overlapping service gaps produced by earlier
versions. Preserve separate clock adjustments, uncertainty and loss records.
No database migration or historical rewrite is required.

## 035 · Persist the monitored reachability timer

Record the first eligible committed reply as the device's **Up** timer
anchor. Keep it across service restarts and monitoring pauses. The duration
uses wall-clock time since the anchor and can include gaps of unknown
reachability. Current status follows its own freshness rules and starts
pending for a new service run.

Reset the timer when a committed network failure reaches the effective
offline miss count. Policy edits alone leave the timer intact. Local check
errors interrupt a pending miss run. Once offline is confirmed, retain
the reset until a new reply starts another timer. A new loss after restart
can show the confirmed offline status again. Individual failures and raw
incidents can predate a reset. Keep the persisted state additive within
schema 122. The first timer after upgrade starts from new readings.

## 036 · Ship the React dashboard as an embedded resource

Keep the same host, origin, authentication and API contracts. The locked
frontend build produces one page with notices, verified against the embedded
resource. An upgrade requires no Node installation on the monitoring server.
The original page remains in the source tree for recovery testing.

The dashboard uses server status, timestamps and totals. A failed state
refresh makes current readings stale. It does not create a timeout sample
or rewrite history. A configuration save has a 30-second deadline. If the
outcome is ambiguous, read the configuration once and compare the revision
and submitted fields. Never retry a write automatically.

## 037 · Return device details to the originating list

The device arrow links to Dashboard or Devices. The route that opened
the device determines the destination, even when Dashboard shows a table.
Direct links and unknown origins use Devices. The arrow never follows
a supplied URL or assumes that the previous browser page belongs to PingDesk.

Keep up to 20 recent list views in memory per signed-in user. Store only
the source identifier and history entry key in router state. Restore filters,
group, expanded sections, sort direction and vertical position against the
latest readings. Reloading clears this temporary context. Saved display
preferences retain their existing behavior.

## 038 · Keep latency readouts focused on observations

Hover and keyboard inspection show local time, device and measured ping.
Keep mean and peak for grouped readings and identify interrupted checks.
Threshold values, their source and the policy change date stay out of the
readout. The graph retains its threshold lines and visibility control.

## 039 · Base history availability on recorded checks

The device range picker uses the first retained sample across selected
devices for Available from and Full history. Failures and local check errors
are samples. Empty devices contribute no date. A failed search offers Retry
and never presents a partial comparison as complete.

The retention limit is only a lower bound. Read the indexed first page of
All pings over bounded time intervals, one request at a time. A policy date
can guide the first lookup but cannot establish availability. Bisect full
pages by timestamp and stop at the earliest possible second. The picker
cancels outstanding reads on close and limits lookup time to 30 seconds.
Reuse a confirmed date for up to 30 seconds within the same selection,
configuration revision and retention window.

## 040 · Organize device cards around the current reading

Keep the dashboard grid and existing control positions. Show each address
once, alongside the name when distinct. Put status beside latency and
timing directly below. Separate the three latency statistics from jitter
and packet loss. Round values to fit and retain the detailed timing in
the title. The three-dot button opens device settings or information
according to the existing permissions.

The filled line plots recorded peaks. Stop the line and fill at any
interruption. Preserve a mixed interval's measured point in isolation
and keep failure, check error and gap markers distinct.

## 041 · Align inventory headings and show the next refresh

Use the same title inset on Dashboard, group views, Devices and Settings.
Keep the existing compact margins on cards, toolbar and wrapped quick actions.

Show the configured default interval beside a countdown to the next status
refresh. The dashboard can refresh faster than the default probe interval.
Use the existing polling delay and the last completed query, including a
failed read. A pending request shows an ellipsis. Pause the indicator
during configuration saves and when edits are locked. The timer makes no
requests and leaves retention and monitoring settings unchanged.

## 042 · Count the server default interval independently of reads

This supersedes the timing rule in decision 041. The footer label and
ring both use the effective global ping interval. Start a cycle when
the view opens or the default changes. Use a monotonic browser clock
so delayed ticks catch up. Device overrides, manual refreshes and status
polls leave the cycle alone. The ring illustrates the configured duration.
The server schedules individual probes independently.

## 043 · Keep the footer interval static

This supersedes the countdown in decisions 041 and 042. Display the
effective server default as text on Dashboard and Devices. Remove the
ring and its timer. Keep device polling and graph rendering unchanged.
Verify that a new reading updates the tile trend while the label stays
steady.

## 044 · Show optional explanations on demand

Keep readings, timestamps, unknown and unverified states, irreversible
effects, privacy notices and recovery instructions visible. Use shared
information buttons for the calculations and rule history in Statistics,
threshold context for each ping, and supporting examples in editors and
exports. Keep live check diagnostics in an expandable section. Open help
on hover, keyboard focus or tap. Escape dismisses the help first.

Keep the card link around the graph and its original metric titles. Put
coverage help outside that link alongside the card actions. Shorten the
drag hint to “Drag to move.” and retain Ctrl-drag for adding a group.

## 045 · Offer device details below the inventory

Keep full-page navigation as the default. Store the optional bottom panel
preference per account and browser alongside other dashboard preferences.
Dashboard and Devices can open one resizable viewer without a route change,
leaving filters, groups and the underlying inventory in place. Share the
device page's viewer, permissions, queries, cancellation and export controls.
A switch replaces the previous viewer. Maximizing preserves its state.

Direct links and new tabs still open the device page. Use the page for new
selections below 621 px wide or 540 px high. If the window shrinks while
the panel is open, expand the existing view until space returns.

## 046 · Remember the chosen panel height

Store the height in CSS pixels with the account's browser preferences.
Dashboard and Devices share it. Save a completed drag or a keyboard change.
Before the first resize, use the responsive default. Limit the visible
height to fit smaller windows and restore the saved height when space
returns. Maximizing, automatic window adjustments and interrupted drags
leave the saved preference intact.

## 047 · Create verified manual backups from Settings

Administrators can start a background backup when the server has automatic
backups disabled. Keep this action separate from saving settings. The
browser sends an empty object under the existing session and CSRF checks.
The server chooses the destination and reports success only after verifying
and publishing the copy. Never expose a path picker or database download.

Use one copy slot for scheduled and web backups. A busy request returns a
conflict without queuing work. Manual files stay outside automatic rotation.
The browser can repeat a status read and must never replay a start request.
Keep CLI backups available independently.

## 048 · Share sibling order without changing group priority

Use the existing group array in the revision-checked configuration.
Admin and Operator moves change only slots belonging to one parent.
Device membership arrays keep their priority order. Display parents with
their children in navigation, group selectors and grouped dashboards.
Leave fixed filters outside the reorderable list. Support drag, Alt with
Up or Down, and explicit position controls in the group editor.

## 049 · Embed the existing pulse mark as the browser icon

Use the same Lucide Activity stroke on the sidebar's navy background.
Keep one inline SVG data URL in the document head for all hash routes
and sign-in. The bundle check continues to reject other resource links.

## 050 · Reserve separate space for chart titles and legends

The device report placed the first graph heading four points below the
table note, causing their glyphs to overlap. Reserve distinct rows for the
note, chart heading and key. Measure text with the rendering font. Keep
device names and addresses on separate legend lines, shorten long labels
in the middle and preserve complete numeric cells and timestamps. Keep
the existing PDF page size, PNG resolution and eight-device panel limit.
The server still renders from the original report data with SkiaSharp.
