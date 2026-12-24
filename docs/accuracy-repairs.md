# Development verification · December 2026 core audit

Scope is the local development branch based on v1.3.7, `94f4f52`. The findings
use the December 23 core audit numbering. This is development evidence only.
The production ICMP sender, database schema 122 and historical sample rows
are unchanged. No release or deployment is implied.

## T01 / H01 · Live evidence across clock corrections

The release implementation filtered by UTC before ordering by acquisition.
That could hide a new result, show the wrong latency, or discard an observation
that should have interrupted a run. The reproductions established a problem
in selecting and interpreting evidence. They did not establish that the
network round-trip timer measured the wrong duration.

Regression commit `01473ae` exercises the same dashboard snapshot code used
by `/api/state`. It uses synthetic Unix seconds and elapsed ticks without
changing the machine clock. With the warning level at 50 ms, an explicit
one-reading rule and a newer 900 ms reply dated ahead of the corrected
clock, the baseline returned Online and 2 ms. The repair returns Critical
and 900 ms. The UTC range containing only the 2 ms sample still reports
only that reading. The ordinary three-reading default is unchanged.

The older query also manufactured a warning for 51, 52, 20, 53 ms when
the 20 ms observation was outside the selected UTC window. Substituting
a DNS or local check error had the same effect. An independent reviewer
found another instance in the first candidate `ba7e27b`. In acquisition
order, 51 and 52 ms were followed by a healthy 20 ms reading with an earlier
timestamp. After a restart the first 53 ms reading triggered a false warning.
The candidate tried to continue a streak from a time-sorted prefix.

The accepted repair `02ee7df` starts a new live streak after restart and
resume, uses elapsed ticks for freshness and keeps up to 100 committed
results per active device. Offline remains a separate incident-based count.
Skipped slots do not create failed pings. A check error breaks latency
and loss alert streaks without confirming recovery of an open outage.
Slow schedules may need a full new run after restart. A fresh result can
legitimately be outside the current UTC graph.

Independent QA passed 23 assertions on 44 synthetic inputs, including
both clock directions, stale age, late completion, pause and resume,
status precedence, breakers, loss, skipped slots and historical membership.
The test source also covers the maximum 100-observation rule.

## T02 / M01 · Restart coverage

The original startup logic inferred downtime from the most recent stored
reading through the second before restart. That range could cover a
completed intentional pause while the first resumed result was pending.
Regression `27bb6c9` failed on that overlap. Repair `b5456f0` subtracts known
pauses and existing downtime before inserting new gaps. It also interprets
legacy overlaps at read time while preserving the original rows.

Independent QA passed 72 assertions, including two restarts, seven interval
subtraction cases, clock uncertainty, a known 100% mixed interval, a
pause-only interval with no scheduled slots, and unexplained time on either
side. This correction cannot recover observations that were never recorded.

## Remaining confirmed P1 repairs

| Task | Candidate | Independent evidence |
| --- | --- | --- |
| T03 / M03 | `c8a42dc`, verified at `622b713` | 21 assertions covered damaged policies, old schema 122 policies without a consecutive count, minimal and complete legacy schemas, and preservation of a prior copy. The focused fixture also reopened history and CSV and compared both scheduled copies byte for byte after failed verification. |
| T05 / M09 | `cfeecb2` | A captured session is checked again at the activity write gate. Exactly one permitted note committed. Logout, demotion, viewer access and expiry each returned 403. The ordering was deterministic using in-process request contexts. |
| T06 / M10 | `2e41c89` | The original stalled request lacked a deadline. Nine isolated JavaScript cases passed, covering stalled headers and bodies, confirmed and unchanged saves, conflicting updates, uncertain recovery and a normal save. Each issued one write. No automatic replay occurred. |

The backup verifier deserializes historical limits on the isolated copy.
Structural inspection of a minimal legacy file does not establish restore
compatibility. Recovery refuses structural-only copies. Full recovery after
an interrupted native installation remains a separate check.

## Repeating the focused checks

Integration `38cd059` passed Release builds of the server and QA project
with zero errors and warnings on Windows with .NET SDK 10.0.405. The runs
were serialized at idle priority with one logical CPU, offline locked
dependencies and disposable fixtures. Inside a dedicated checkout, after
locked restore of both projects using a local package cache, run these
commands individually.

```text
dotnet build src/PingDesk.csproj -c Release --no-restore -m:1 -p:UseSharedCompilation=false
dotnet build qa/Storage.csproj -c Release --no-restore -m:1 -p:UseSharedCompilation=false
dotnet qa/bin/Release/net10.0/Storage.dll --accuracy
dotnet qa/bin/Release/net10.0/Storage.dll --backup-policy
dotnet qa/bin/Release/net10.0/Storage.dll --note-authorization
node qa/save_timeout.cjs
```

The combined run passed the focused checks. Reviewers also used separate
small oracles for the clock, gap and backup cases. No live device,
production database or running qualification fixture was used.

## Before release

- Replay the reported Linux cases through the packaged API in isolation.
  The current evidence exercises the same calculation in a Windows fixture.
- Check real ICMP outcomes against independent timing evidence in an
  authorized lab. Synthetic results do not establish timer precision,
  real packet loss or correct classification on every platform.
- Verify native upgrade and rollback with valid and invalid historical
  limits. Test actual browser cancellation during a stalled response.
- Measure polling and startup cost at representative retention sizes,
  including gap-heavy devices and the bounded live snapshot copies.
  Do not count older endurance runs as qualification of this revision.
- T07 / M02 remains open. A 600 ms delay at one-second cadence can still
  yield unknown coverage with all three scheduled observations present.
  Unknown coverage is distinct from recorded packet loss. Edited local
  times in a repeated hour also need the separate T12 / M13 correction.
