# PingDesk reliability roadmap

This roadmap covers PingDesk v1.3.0 and its follow-up reliability work. The
release uses database schema 122. Priorities reflect impact on an unattended
monitor.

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

## Phase 1 audit work after v1.3.0

| Task | Current implementation | Remaining verification |
| --- | --- | --- |
| T00 | Ordinary-change workflow, exact writer log, real child callback, frozen history, two-device comparison and a new post-restart reading checked in the backup | Hosted Windows and Linux jobs |
| T01 | Existing-only installed startup, shared checks for storage and backups, populated restore tests for schemas 0, 121 and 122 | Cold large-store startup and migration time on installed hosts |
| T02 | Validate ownership and date before rotation, preserve ambiguous files and report destination conflicts | External file contention and slow storage |
| T03 | Corrected downgrade warnings, disable automatic startup before restoring data, one reusable staging path per update and accepted-write protection | Full reboot matrix below, service recovery actions and Windows firewall reconciliation remain open |
| T04 | Explicit account actions, stale-session rejection, atomic administrator changes and exclusive interactive recovery | Native Windows console and service-lock behavior |

### Local Phase 1 evidence

Candidate `ae426b3` passed a locked offline restore and Release build under
Ubuntu WSL with .NET SDK 10.0.405. The storage suite and both packaged
loopback smoke tests passed on their matching platforms. Windows ran the
self-contained win-x64 QA executable and ZIP with Python 3.12.16. Ubuntu
ran the storage project and Linux tarball with Python 3.12.3. The interactive
reset test used a Linux pseudo-terminal. Windows covered noninteractive
rejection and account transactions. No host services were installed.

Independent QA verified rejection of eleven damaged-store fixtures during
inspection, preflight, backup publication and reopening. The Linux recovery
script was also exercised with simulated service controls. These checks do
not establish behavior during a real reboot. Keep T03 open for the host
matrix below, including low space, permissions, certificates, firewall rules
and restart policy. Retest before release on a cold, large store because the
sequence check reads the retained sample table.

## Next work in priority order

1. **P1 · Recovery and upgrades — Reliability and Release.** Run v1.2.0 upgrades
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
3. **P1 · Resume, restart and clock boundaries — Backend and QA.** Reproduce a
   snapshot overlapping a configuration save, a retired worker reporting skipped
   slots after resume, and a restart within the rolling window. Require one
   coherent device state per poll. Keep prior sessions out of current progress
   and preserve historical rows. Exercise UTC jumps in both directions and
   same-second replies. Compare latest sequence, gap bins, incident duration and
   threshold basis against a deterministic trace.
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
6. **P2 · Dashboard and test automation — Frontend and Release.** Verify
   immediate pause and resume feedback with delayed polling, keyboard controls
   and narrow layouts. Keep status and historical labels distinct. Run the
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
executable successfully backed up the restored database. Interrupted service
upgrades, Windows recovery and multi-day capacity tests remain follow-up work.
