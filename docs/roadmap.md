# PingDesk reliability roadmap

[PingDesk v1.4.3](releases/v1.4.3.md) keeps database schema 122. Priorities
reflect impact on an unattended monitor.

## PDF and PNG report layout

The development-ui candidate fixes the device chart heading collision from
v1.4.2. Run `python qa/report_layout.py <executable> [new-output-folder]`
and `python qa/export_timezones.py <executable>` with the dependencies listed
in [the timezone test](../qa/export_timezones.py). Both use loopback and
paused, synthetic devices. Inspect the saved PDF pages and PNG legends.

Windows reproduced the overlap on v1.4.2 and the previous UI candidate.
The corrected build passed both checks. Before release, repeat on native
Linux with DejaVu Sans and check the installed packages. See decision 050.

## Group ordering and browser icon

The development-ui candidate builds on v1.4.2 with manual backups. Verify
sibling-only sorting in long lists and nested groups, including concurrent
edits. Check the embedded icon on sign-in and after navigation. See
[decisions 048 and 049](decisions.md).

## Manual backups from Settings

The development-ui candidate adds an Admin-only action for servers with
automatic backups switched off. Keep coverage for role checks, server-side
gating, concurrent copies, lost acknowledgements, disk limits and verification
failures. Include a packaged backup inspection before release. See
[decision 047](decisions.md) and [manual backup tests](../qa/ManualBackupChecks.cs).

## v1.4.1 · Device navigation and chart inspection

The release restores the originating Dashboard or Devices
view from device details. Keep the browser and packaged navigation checks
in the regression suite. See [decision 037](decisions.md).

Trial the optional bottom panel in Dashboard and Devices. Keep full-page
navigation as the default pending product review. Check selection visibility,
keyboard resizing, maximize and restore, small windows and switching devices
with a filtered list. Include a sign-out and sign-in check that the chosen
height follows the same account across Dashboard and Devices in one browser.
See [decisions 045 and 046](decisions.md).

The latency readout also omits threshold details. Cover mouse and keyboard
inspection with recorded and unverified thresholds. See [decision 038](decisions.md).

Device history now distinguishes the earliest retained check from the
retention limit. Keep the comparison, empty-device and bounded lookup
checks in the suite. See [decision 039](decisions.md).

Dashboard cards now place timing with latency and group the rolling
statistics under the trend. Retain the gap, status, alignment and narrow
layout checks described in [decision 040](decisions.md).

Keep Dashboard and Devices headings aligned with Settings at each
breakpoint. Check that the footer shows the configured default as text
while tile graphs respond to incoming readings. See [decision 043](decisions.md).

Keep troubleshooting details available by mouse, keyboard and touch.
Check threshold history, accurate metric hover values, report validation
and drag behaviour when editing help text. See [decision 044](decisions.md).

## v1.4.0 · React dashboard and monitoring parity

[PingDesk v1.4.0](releases/v1.4.0.md) carries forward the v1.3.8 monitoring,
uptime, backup and authorization behavior on schema 122. The client displays
the server's reachability timer separately from packet loss and retains
its own bounded configuration save and reconciliation path.

Release checks cover the embedded dashboard, the packaged API and browser
workflows, backup and restore, and existing v1.3.8 data. The earlier Phase 5
runs apply to their recorded source build. Track native upgrade and interrupted
recovery, independent ICMP outcome and timing comparisons, and sustained load
against the v1.4.0 source separately.

## v1.3.8 · Observed reachability and December 23 core repairs

The **Up** timer starts with a new successful reply, carries across
restarts and pauses, and resets at the offline miss threshold. Validate the
timer independently of live alerts, loss, raw incidents and historical
coverage. See [decision 035](decisions.md).

These identifiers refer to the December 23 core audit. The original phased
audit below uses a separate numbering scheme. See the
[repair evidence and release checks](accuracy-repairs.md).

| Priority | Core audit | Work |
| --- | --- | --- |
| P1 | T01 / H01 | Keep current latency, errors and streaks in acquisition order across clock changes. |
| P1 | T02 / M01 | Preserve paused intervals across restarts and read older overlaps safely. |
| P1 | T03 / M03 | Reject malformed historical policies in backup copies and identify limited legacy inspection. |
| P1 | T05 / M09 | Revalidate activity-note authorization when the write acquires the database gate. |
| P1 | T06 / M10 | Bound a stalled settings save and reconcile its outcome without replaying it. |
| P1 deferred | T04 / H02 | Measure startup and upgrade time with large databases on isolated hardware after endurance qualification. |
| P2 open | T07 / M02 | Reconcile sub-period jitter with independent evidence of scheduled slots. |
| P2 open | T12 / M13 | Disambiguate an edited local time during a repeated daylight-saving hour. |

## v1.3.7 · Export time zones

- Default to the browser zone and support UTC and custom output with unchanged
  UTC range membership. Keep direct and queued API defaults compatible.
- Windows QA verified daylight-saving changes, fractional offsets, identical totals, every
  CSV layout, PDF preview and PNG panels with [export QA](../qa/export_timezones.py).
  Browser selection passed separately in [dashboard QA](../qa/dashboard.cjs).
- The Ubuntu installer checks for `tzdata`. Keep native package and service checks in the release workflow.
- This release is separate from the ongoing Phase 5 endurance study. Use the next available version after qualification.

## v1.3.6 · Phase 4 build evidence and consistency

| Audit task | Change and checks |
| --- | --- |
| T13 · M25, I03 | Lock QA restore, record evaluated inputs and tool versions in each archive, check package notices and compare runtime identity with build and backup evidence. See [build decisions](decisions.md). |
| T14 · L01–L04 | Exercise production scheduling and reservations in [storage QA](../qa/Program.cs), distinguish unsupported live collision telemetry from historical data, share raw CSV traversal and test keyboard navigation in [dashboard fixtures](../qa/dashboard.cjs). |

### Phase 4 checks

- Independent QA on `8adc597` matched 3,645 interval precedence cases.
  At 500 devices with explicit cadence, polling allocated about 0.084 MB
  per pass with 1, 10 and 200 groups each. A slower intermediate version
  resolved every group on every poll. The final code avoids that extra work.
- On `bd98607`, 18 Edge fixtures and three independent keyboard and health
  checks passed. QA confirmed forward and reverse access to PDF actions
  and focus restoration. Historical collision counts remain visible.
- On `7ff6f41`, Windows and Ubuntu WSL package tests verified both HTTP
  and HTTPS, schema 122, runtime and backup identity, and archive checksums.
  Independent QA checked 26 input hashes, 12 resolved packages and eight
  notices per target. A changed nested source file changed the fingerprint.
  The expanded [export fixtures](../qa/smoke.py) also passed against those
  archives, including sparse comparison CSV cells and eight devices in
  one PNG and a comparison PDF.

### Next qualification work

Phase 5 (T15 · I02) still requires controlled probe comparisons and two
72-hour synthetic workloads at 100 and 500 devices. Keep probe evidence
separate from simulated timing and storage measurements.

## v1.3.5 · Phase 3 maintenance and consistency

| Audit task | Change and checks |
| --- | --- |
| T10 · M15, M22 | Preserve legacy and nested interval representations and policy inheritance during edits. Apply consistent latency-chart continuity and markers in the browser and graphical reports. See the [browser fixtures](../qa/dashboard.cjs). |
| T11 · M16, M17 | Expose retention lag and cutoff, require offline confirmation before advancing a delayed clock, and allow scheduled backup copying and verification to stop cooperatively. See the [maintenance](../qa/MaintenanceChecks.cs) and [backup fault fixtures](../qa/BackupFaultChecks.cs). |
| T11 · M18, M19 | Bound history and export generation with cancellable read permits and deadlines. Account for direct CSV and report files together above the reserve, retry owned-file cleanup and report counters. See the [workload fixtures](../qa/WorkloadChecks.cs). |
| T12 · M04, I01 | Inventory route permissions, verify credentials outside the writer gate, revalidate them before session issue, and prune expired authentication state. See the [account fixtures](../qa/AccountChecks.cs). |

### Local Phase 3 evidence

- On Ubuntu WSL with .NET SDK 10.0.405, a synthetic 32 MiB scheduled copy
  stopped at the first staged bytes in 5 ms with cooperative cancellation,
  compared with 88 ms on `f15cf7f`. In a 96 MiB scheduler fault test,
  shutdown and integrity verification took 106 ms and no staged partial
  remained. These were single local observations. Clock-confirmation fixtures
  covered a missing database, held lock, invalid date and the recorded audit
  entry.
- On `aac25b9`, all 14 Edge fixtures passed. Separate offline PNG and PDF
  checks verified chart discontinuities.
- On `71c5c8e`, a synthetic login workload measured writer latency at
  p95 1.79 ms and maximum 2.35 ms across 20 samples. The account fixtures
  exercised route roles, credential races, ownership and expiry. The short
  sample does not establish a sustained service budget.
- Independent `d469e14` checks on Ubuntu WSL passed locked restore, Release
  build and storage QA. A 20-sample login workload measured append latency at
  p95 1.55 ms and maximum 1.70 ms. A `--backup-fault` test completed in 119 ms
  including integrity verification. Clock confirmation took retention lag from
  864,001 seconds to zero. Cancellation during verification preserved both
  existing automatic backups, and a retry completed. All 14 Edge fixtures
  passed. PNG and PDF pixel checks verified that report traces broke at
  interruptions.
- On `9cd7d8e`, the full storage suite passed, including simulated concurrent
  writes near the export reserve, cancellation of in-flight reads, and
  preservation of an unmarked nonempty scratch directory. The Windows and
  Ubuntu WSL x64 archives passed `qa/smoke.py` over HTTP and HTTPS, including
  report ownership across accounts and separate sessions, downloads and
  restart. All 14 Edge fixtures passed. A separate two-tab Edge test against
  the packaged Windows build checked administrator health metrics, saving a
  consecutive alert count of five, and promptly clearing administrator
  controls in the first tab after changing accounts in the second.

Native interrupted-upgrade and reboot tests and sustained-load measurements
remain open.

## v1.3.4 · Phase 2 monitoring and evidence

The v1.3.4 source includes the following changes after v1.3.3.

| Audit task | Change and checks |
| --- | --- |
| Live alert streaks | Verify one or two high replies stay below alert status at the default count, the third raises it, recovery clears it, and larger configured counts work for slow schedules. Cover inheritance, resume, check errors, rolling loss and independent offline status. |
| T05 · M06 | Preserve the resume sequence through restart and verified backup restore. Test continuous devices, same-second pauses and late results in [ProbeTests](../qa/ProbeTests.cs). |
| T05 · M07 | Pin one read snapshot per poll. Force a pause and a writer commit during an open read in [LiveChecks](../qa/LiveChecks.cs). |
| T05 · M08 | Preserve completed probes in FIFO order and count only pre-retirement deadlines. Check blocked writes, activation counters and cadence changes in [ScheduleChecks](../qa/ScheduleChecks.cs). |
| T06 · M10 | On a backward UTC jump, a later reply ends consecutive loss without changing historical bins. Test ties, forward time, check errors and subthreshold rolling loss. |
| T06 · M09, M11, M20, M21 | Associate gaps with nearby slots, tolerate ordinary jitter, clip incidents by the selected period and label uncertainty and legacy evidence. Exercise both directions of UTC change and subsecond overlap. |
| T07 · H08, H09, M05 | Check fixed-date status, delayed replies, navigation, session changes, timeout recovery and uncertain saves with the [browser fixtures](../qa/dashboard.cjs). |
| T08 · H10, M14 | Preserve displayed dates, device selection and threshold basis in exports. Check format-specific filters, repeated timestamps, late commits and invalid selections. |
| T09 · M12, M13 | Compute outage totals over all matches, hold pages stable and reject oversized reports. Check 9,999, 10,000 and 10,001 incidents, an oldest-longest incident, inserts, closure, expiry and refresh. |

### Evidence for the first Phase 2 candidate

On the v1.3.3 baseline, QA saw a mixture of two committed batches in 34 of
38 state polls. After the fix, a run of 500 paired appends had zero mixed
results in 487 polls. A capacity-one queue preserved both completed readings,
reported one missed deadline before pause and charged none to the resumed
device. A synthetic clock trace with 10,000 observations on 100 devices
produced no incorrect live streaks. Long-running capacity testing remains open.

The combined source candidate `1e2617e` passed eight Edge dashboard checks
and Windows and Linux package smoke tests. In a separate Edge test against
the Windows package, loopback monitoring recovered after pause without
moving the selected period. A second tab signed in as a Viewer and the first
tab dropped its Admin controls. These checks used local packages and synthetic accounts.

### v1.3.4 release verification

Independent timing and outage QA on `3064432` used Ubuntu WSL and .NET
SDK 10.0.405. Locked application restore, Release build and
`dotnet run --project qa/Storage.csproj` passed. Targeted fixtures checked
gap association, subsecond incident clipping, legacy timing, endpoint
incident counts at 9,999, 10,000 and 10,001 and oversized CSV and PDF
rejection. Nine Edge tests passed with `node --test qa/dashboard.cjs`,
including outage navigation and expiry. Checks covered exact incident totals
at 9,999, 10,000 and 10,001, stop-time fractions in CSV, legacy timing
estimates, stable pages and rejection of oversized reports.

Independent export QA on `1480291` checked a 59-second delay with the
original dashboard bounds, unsupported filter combinations, CSV under
`en_US` and `fr_FR`, and a 530,000-row fixture that compared queued jobs
with the database snapshot taken when generation began. All 12 Edge
Playwright fixtures passed on `4dba843`. These results apply to the named
interim source builds.

Candidate `6027dbc` passed the storage suite, Linux dependency fixtures and
12 Edge tests. Independent QA checked consecutive alert counts from 1 to 100.
Both x64 archives built locally with .NET runtime 10.0.16. The matching
`qa/smoke.py` runs passed on Windows and Ubuntu WSL.

The release workflow is configured to build and smoke-test Windows x64 and
Ubuntu 24.04 x64 packages and check fresh service startup. Native Windows
Server 2022 and 2025 and native Ubuntu interrupted-upgrade and reboot tests
remain open.

## v1.3.3 · Headless first visit and Ubuntu prerequisites

| Scope | Acceptance criteria |
| --- | --- |
| Ubuntu 22.04, 24.04 and 26.04 x64 | Install missing dependencies unattended, skip APT when complete and stop early with a package list if opted out. Test PDF and PNG rendering as the service account. |
| Fresh Linux service | Listen on LAN HTTP unless overridden. Create the first administrator directly in a browser with credentials only. Check HTTP and HTTPS. |
| Existing installations | Keep accounts and Linux access settings. With a missing configuration, use the service unit's local HTTPS fallback. |
| Integrity | Allow one concurrent winner and refuse repeat setup after restart. Keep offline setup restricted to a stopped service with no accounts. |

Local tests of the v1.3.3 development build (`1419664`) used disposable Ubuntu 22.04, 24.04 and 26.04
WSL2 guests with systemd. Each had a missing package. The opt-out stopped
before staging. Unattended setup restored DejaVu fonts on 22.04 and 24.04
and installed ICU 78 on 26.04. All three passed rendering, account creation
over HTTP and HTTPS in isolated network namespaces, restart, and login
after an in-place reinstall that kept local HTTPS. The tests used synthetic
accounts. Windows and Linux archive smoke tests passed. Edge on loopback
checked password confirmation, automatic sign-in, sign-out and return login.

The earlier [v1.3.2 setup policy](releases/v1.3.2.md) applies only to v1.3.2.
Recheck the new workflow on native Ubuntu and Windows Server
2022 and 2025 before expanding the platform verification claims.

## v1.3.1 installation and export checks

| Scope | Acceptance checks |
| --- | --- |
| Ubuntu 24.04 packages | List missing prerequisites before installation. Verify no APT activity when complete, declined or unattended without opt-in. Exercise consent, `--install-deps`, failed APT and post-install recheck. |
| Windows and Linux rendering | Test `--check-exports` on extracted archives with working and missing graphics dependencies. A failed staged check must leave a running service online. |
| Export readiness | Compare administrator health with real downloads. With broken graphics, allow CSV when storage works. With unwritable storage, report a storage error. Repair, restart and repeat on both platforms. |

Local v1.3.1 testing used synthetic data and loopback connections. On a
disposable Ubuntu 24.04 WSL2 systemd guest, removing `fonts-dejavu-core`
caused unattended setup to stop before creating the service data directory.
With `--install-deps`, APT restored the font and the service started. Both
that guest and a network-disabled Windows 11 Sandbox reported working
storage and graphics from the installed service. Removing the native SkiaSharp
library from the candidate package blocked an upgrade on each platform.
The previous process stayed online with its original PID.

The current [Linux harness](../qa/linux_dependencies.sh) exercises automatic installation, opt-out,
failed package installation and recovery without modifying host packages.
The [archive tests](../qa/smoke.py) cover disabled graphics, blocked storage,
CSV fallback, role checks and normal PDF and PNG output. Edge also displayed
the correct readiness status on desktop and narrow layouts. These checks
do not cover every distribution or Windows Server configuration.

## Fixes included in v1.3.0

| Priority | Reproduced finding | Acceptance check | Owner |
| --- | --- | --- | --- |
| P0 | A scheduler fault could leave a live host with no checks. The host could also exit successfully after a fatal fault. | An injected worker exception reaches the service task within five seconds. An isolated packaged server logs the fault and exits nonzero within 15 seconds. Normal shutdown remains clean. | Backend, Reliability |
| P0 | Late results could open or close incidents after a rapid pause and resume. | Same-second reservations preserve history, the latest active status, current incident and fresh progress. A threshold edit leaves in-flight readings valid. | Backend, QA |
| P0 | A completed result could wait indefinitely in the overflow queue. A failed shutdown write could be silent. | A capacity-one writer saves a blocked recovery without more traffic. A recovered database accepts a final retry. Combined storage and scheduler failure releases blocked producers and reports pending records. | Backend, Reliability |
| P1 | An unreadable configuration could pass backup verification. | Invalid current backups fail before publication, source data stays unchanged, valid unconfigured and legacy fixtures still verify. | Backend, QA |
| P1 | Mixed measurement outcomes lacked repeatable coverage tests. | Two replies, two network failures, two check errors and four skipped slots yield 50% loss, 40% coverage and six raw CSV rows. | QA |
| P2 | A pending device could display an older graph value under an ambiguous label. | A synthetic pending snapshot with an 8 ms prior reply labels the graph value as belonging to the selected period. | Frontend |

Checks live in [service tests](../qa/ServiceChecks.cs), [probe tests](../qa/ProbeTests.cs),
[backup tests](../qa/BackupChecks.cs) and [package smoke tests](../qa/smoke.py).
See the [decision record](decisions.md) for the tradeoffs.

## Local verification before v1.3.1

The following results apply to local builds through `81999d8`, which still
reported v1.3.0 and used schema 122. They cover the database, backup, upgrade
and account changes included in v1.3.1.

| Task | Implemented and exercised locally | Remaining verification |
| --- | --- | --- |
| T00 | Locked restore, Release, storage and packaged HTTP/HTTPS smoke suites on both platforms. Regression checks cover writer recovery, history, restart, roles and export. | Hosted CI runs. |
| T01 | Required installed database, schemas 0/121/122, 5M and 20M migration fixtures, installed Ubuntu startup and restore from each automatic copy. | Physical cold disks and representative production hardware. |
| T02 | Default-on daily and weekly replacement, administrator switch, older files preserved. QA reproduced then verified fixes for stale health, future periods, damaged stores and a Linux named pipe. | Prolonged lock and slow-storage endurance. |
| T03 | Interruptions, rollback, post-acceptance recovery, firewall reconciliation and service failure recovery in disposable guests. | Windows Server 2022 and 2025, physical reboot and storage faults. |
| T04 | Explicit account actions, role checks, setup and recovery under exclusive lock. Fresh interactive Linux install, browser sign-in, Linux signal handling, native Windows console entry and reset, and Windows service-lock refusal passed. | Interactive checks on supported Windows Server consoles and a real SSH client session. |

### Upgrade and recovery checks

Windows tests used network-disabled Windows 11 Sandbox with the real
Service Control Manager and firewall API. The Linux test used isolated
Ubuntu 24.04 WSL2 guests running systemd. All accounts and readings were
synthetic. The only active target was loopback. The v1.2.0 package was a
test starting point. Never run that executable on a schema 122 database.

- On Windows, upgraded v1.2.0 to the service candidate `b3f9ae0`. Checked
  the prior TLS certificate, account, device settings and a new reading.
  Checked legacy LAN rule replacement, removal on return to local mode,
  stopped-service preservation and rollback on firewall marker failure.
  With `81999d8`, interrupted the installer after journal creation and
  after switching the service command. Rerunning restored the previous
  command and a working service. Blocking journal cleanup after acceptance
  kept the accepted candidate on recovery. Both scheduled files appeared.
  A clean sandbox also passed fresh install, login and service restart.
- On Linux, instrumented disposable copies of the installer at `50544d6`
  to stop immediately before preparation, after migration and before the
  acceptance check. Recovery returned to schema 0, preserving the original
  reading and allowing the old service to save a new one. Restarted the
  guest before recovering the third interruption. A second guest restart
  after acceptance retained schema 122 and a new reading. With `81999d8`,
  preflight rejected a 64 MiB volume, unwritable backup directory and
  missing or damaged certificate key file. After repair the source database
  hash was unchanged.
- On each OS, forced a fatal scheduler error using a disposable ledger,
  restored healthy fixture data before the restart timer elapsed, and
  verified automatic recovery and fresh readings. An intentional stop
  stayed stopped. Recovery does not repair a corrupt database on its own.
- Verified first-account setup in the combined Edge dashboard, including
  the remote guidance view using a simulated nonlocal identity response.
  Confirmed the backup setting and health after reload on narrow and desktop
  layouts. Independent QA also checked role restrictions, missing settings,
  disablement through upgrade, manual backup and re-enablement.

### Large-store measurements

Run the [opt-in benchmark](../qa/large_store.py) with Python 3.12+, an
existing local scratch directory with several GiB free and an extracted
PingDesk executable. Choose a new output file. For example, on Linux

```sh
python3 qa/large_store.py --work-dir /tmp --rows 5000000 20000000 --json results.json -- ./PingDesk/App/PingDesk
```

Seconds for a single run per condition with 128 paused devices. Each pair
shows first run / after a sequential read. Linux requested cache eviction
for its own fixture. Windows first-run caching was uncontrolled. Memory
residency was not measured. Treat these timings as observations on the test hardware.

| Build and platform | Rows | Prepare with recovery copy | Gated startup | Current preflight | Manual copy |
| --- | ---: | ---: | ---: | ---: | ---: |
| `e193c64` Ubuntu WSL2 | 5M | 9.98 / 10.13 | 0.64 / 0.60 | 0.50 | 1.51 |
| `e193c64` Ubuntu WSL2 | 20M | 38.86 / 39.73 | 1.82 / 1.61 | 2.12 | 6.10 |
| `b3f9ae0` Windows 11 x64 | 5M | 10.94 / 10.89 | 0.70 / 0.72 | 0.41 | 1.47 |
| `b3f9ae0` Windows 11 x64 | 20M | 42.72 / 43.77 | 1.64 / 1.66 | 1.06 | 5.98 |

The 45-second readiness gate applies to startup alone. Monitoring also
pauses during preparation. Both sizes passed integrity and logical checks
on the migration, original snapshot and manual copy. Sampled named files
peaked near 0.73 and 2.94 GB including the manual copy. Allow additional
space for transient files, other recovery points and normal operation.
The benchmark seeds storage directly and reuses a loopback address. It
does not exercise adding devices through the dashboard or live probe load.

In a separate installed `81999d8` Ubuntu service test with 128 distinct
paused loopback addresses, a schema 0 fixture containing 20M readings took
40.97 seconds through the full installer. A subsequent service start reached
HTTPS in 2.21 seconds. Verified SQLite integrity, all readings, incidents,
configuration, account presence and schema-appropriate sequences on the
upgrade snapshot, live database and both scheduled copies. Copies of
`Daily.db` and `Weekly.db` started from separate clean directories with the
fixture TLS files and retained all 20M readings.

On a separate copy, killed the preparation process after the active database
grew from about 512 MiB to over 600 MiB. The recovery command restored
schema 0. Integrity, all 20M readings, incidents and configuration matched
the fixture. This was a process interruption on working storage.

## Next work in priority order

1. **P1 · Recovery and upgrades — Reliability and Release.** Repeat v1.2.0 upgrades
   on disposable Windows Server 2022 and 2025 and Ubuntu 24.04 service hosts. Interrupt
   preparation, migration, startup and acceptance separately. Verify old data,
   accounts and certificate identity after rollback. Verify accepted writes survive
   restart, SQLite integrity checks pass, and a fatal monitoring fault triggers the
   configured service recovery. Verify backups by restoring copies to clean paths.
2. **P1 · Scheduler capacity and endurance — Backend and QA.** Exercise 100 and
   500 simulated devices at one-second cadence for 72 hours on documented hosts.
   Mix quick responses, stalls, DNS failures and writer outages. Reconcile each
   scheduled slot against a result, explicit skip, cancellation or documented
   interruption. Require zero overlapping probes per device, no invented loss,
   no stranded backlog after recovery and a clean integrity check. Sample CPU,
   memory, handles, WAL size, throughput and start-delay percentiles hourly.
   Investigate sustained growth or lateness before claiming capacity.
3. **P1 · Time, coverage and historical evidence — Backend and QA.** Exercise
   activation and read boundaries under sustained load, writer pressure and
   both directions of UTC adjustment.
4. **P1 · Real probe outcomes — Backend and Reliability.** Use an authorized
   isolated lab for IPv4 and IPv6, DNS timeout, permissions failure, dropped
   replies, unreachable responses and cancellation. Reconcile recorded samples
   with the fixture trace. Only network failures may increase loss or open an
   incident. Document platform-dependent outcomes and timing overhead.
5. **P2 · History and exports — Frontend and QA.** Compare two devices with
   repeated timestamps and different policies across paged history, direct CSV,
   and individual report files. Require correct membership, UTC fractions,
   sequence IDs, round-trip latency, quoting and labels under two locales. Test
   late commits, cancellation and low space. A failed export must release the
   read transaction and temporary file.
6. **P2 · Dashboard and test automation — Frontend and Release.** Extend
   the browser checks to keyboard traversal, additional browser engines
   and automated multi-tab tests against the packaged server. Run the
   offline suite for proposed changes on both platforms. Keep service tests and
   publishing separate from routine validation.

## Test boundaries

The short scheduler regression uses 100 simulated devices with 20 stalls.
Package smoke tests use a fresh loopback server, temporary storage and a
generated administrator. On manual dispatch and version tags, the release
workflow runs those checks and separately tests fresh service installation
and startup on hosted Windows and Ubuntu runners.

A separate Ubuntu WSL test upgraded a synthetic v1.2.0 database to schema 122
and restored the pre-upgrade copy. Five readings, two incidents, account data,
configuration, activity and audit records survived the round trip. The old
executable successfully backed up the restored database. The local checks above extend this coverage. The supported-server reboot
matrix and multi-day capacity tests remain open.
