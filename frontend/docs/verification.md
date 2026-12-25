# Candidate verification

Windows x64, PowerShell 7, Node 24.24.0, pnpm 11.25.0, .NET SDK 10.0.405,
Python 3.12.16 and installed Edge 159. Frontend unit and browser suites use
synthetic fixtures with the server CSP in browser tests. No service installs or WSL tests.

## Baseline

- Initial locked restore failed with NU1100 because the SDK had no enabled
  package source. Used the existing local NuGet cache as a read-only source
  with `dotnet restore qa/Storage.csproj --locked-mode --source <cache>` and
  the same command for src/PingDesk.csproj. Both passed.
- `dotnet run --project qa/Storage.csproj --no-restore` passed. The synthetic
  scheduler test completed 400 checks for 80 responsive devices with 20 stalled.
  Median interval 1007.03 ms, maximum 1012.33 ms in this run.
- `dotnet build src/PingDesk.csproj -c Release --no-restore` passed, zero warnings.
- With NODE_PATH set to frontend/node_modules and BROWSER_CHANNEL set to msedge,
  `node --test qa/dashboard.cjs` passed 23 tests on the original dashboard only.
- `node frontend/scripts/baseline.mjs` compares raw hashes then Git blobs when
  line endings differ. All 51 inputs including the original page matched exactly.

## Foundation

- `pnpm install --frozen-lockfile`, `pnpm audit`, `pnpm typecheck` and
  `pnpm build` passed. The audit returned zero known vulnerabilities.
- `node --test tests/api.test.mjs` passed 14 checks. Independent review and
  `node --test tests/browser.mjs` passed seven cases after correcting mobile
  Escape focus restoration. Desktop and mobile screenshots and axe reviewed.
  These results cover the shell, session, access boundaries, polling, read
  errors, API and configuration reconciliation. They do not certify release readiness.

## Sign-in and monitoring

- `node --test tests/browser-auth.mjs` passed four tests including setup
  races, rejection, cookie forwarding, logout and 401. Fixed dashboard card
  accessible names after axe identified hidden visible text. UI review checked
  inventory layouts between 320 and 1920 CSS pixels, including incomplete data.

## Editing, evidence and integration

- Independent QA reran the combined suite in Edge after each major workflow
  landed. Coverage includes role restrictions, edits, bulk selection, stale
  revisions, settings, users, pinned history, outages, comparison bins and
  report jobs. QA found small mobile selection targets, interruption colours
  lost in chart rendering and keyboard focus escaping the preview dialog.
  Each was corrected and retested.
- Final `pnpm test` on Windows passed 63 of 63 in Edge (independent QA),
  63 of 63 with BROWSER_ENGINE=firefox and 63 of 63 with BROWSER_ENGINE=webkit
  (integration runs). These repeat the same suite. It includes keyboard,
  accessibility, synthetic data and request assertions. Edge downloads and
  sign-in cookie checks use loopback fixtures to exercise browser behaviour.
  WebKit exposed a difference in Tab navigation. Dialog traversal now uses
  the visible, enabled controls. Rechecked the original Edge cases.
- Reviewed screenshots in both themes and desktop and mobile layouts.
  The dedicated device route replaces the docked detail drawer. It supports
  an expanded graph and return to the inventory. Simultaneous viewing of the
  grid and docked detail remains a product review item.

## Package candidate

Built from 978c72f with `./frontend/scripts/package-candidate.ps1` on Windows.
Both archives passed checksum checks, both manifests match the inline document
and the Linux archive preserves executable modes on install.sh and App/PingDesk.
Repeated builds including after whitespace cleanup emitted the same 446459 bytes.
HTML SHA-256 is `56E3B527BD51EE9915CBB31A4EE045F1A89C95853E090738E6DCD8F220A942A9`.

- `node frontend/scripts/loopback.mjs <exe>` passed against the published
  Windows executable. Checked embedded version, first admin, a revisioned
  loopback device, observation, graph and route reload, history, report CSV,
  PDF preview response, health and logout with a disposable data directory.
- `python qa/smoke.py <Windows ZIP>` passed HTTP and HTTPS, roles, report
  ownership, native graphics, report formats, loopback ICMP, backup, restart,
  failure handling and recovery. HTTP was confined to the test host.
- `python qa/export_timezones.py <exe>` passed UTC, America/New_York and
  Asia/Kathmandu, including direct CSV, server report jobs, graphics, split
  files, invalid inputs and isolation.
- Archive SHA-256 for Windows x64
  `77BC1A59D1EC158106238E515066B513556B435094AF87F0A4B51B6168E3295A`.
  Linux x64
  `826C42810C7D60289638ABBFED5853319D1FE73CDD79EA83D68420E370A31227`.

## Dashboard header follow-up

The original 978c72f artifact failed the three new tests for the combined
header and status toggle. The revised HTML (SHA-256 starting 4FD093B1)
passed `pnpm build` and all 66 `pnpm test` cases on Windows Edge.
`node --test tests/browser-header.mjs` passed all three on both Firefox and
WebKit on Windows. Independent Edge QA confirmed both label modes at 21 widths
from 320 through 1920 px, including a single row at 1280 px. Tests cover
keyboard filtering, group counts, permission boundaries, cancelled edit
dialogs and a fresh context with saved browser storage. Native Linux and
the full cross-engine suite were not repeated for this follow-up.

## Shared inventory header and bottom bar

Before the update, f3751b8 placed Reset below the devices and the Devices
page had a second action row. With the revised single-file UI (SHA-256 prefix
08215A3C), `pnpm build` and `pnpm test` passed on Windows Edge (72/72).
`node --test tests/browser-header.mjs` passed nine tests each on Windows
Firefox and WebKit. Coverage includes the 320 and 1366 px layouts, a 32-device
list and a single search result, the last device clearing the bar, changing
interval and retention, reset, selection shortcuts and device detail navigation.
The expanded and compact status layouts remain unchanged.

## Status filters in the bottom bar

On d2714f0 the separate strip showed seven zero counts for a two-status
fixture. The new footer hides zero counts and retains all nine status
choices in All. WebKit initially moved focus to the main area before a
menu click was delivered. Explicit focus on button press fixed the
reproduced lost click without changing tab order.

For HTML SHA-256 prefix C970864F, `pnpm build` and `pnpm test` passed
on Windows Edge (73/73). Independent Edge QA and integration runs with
BROWSER_ENGINE=firefox and BROWSER_ENGINE=webkit passed all ten
`node --test tests/browser-header.mjs` cases each. These include a selected
status dropping to zero, retaining group and search, keyboard dismissal,
label preferences and last-device visibility. Synthetic layout checks on
the same CSS covered compact and expanded modes, including scrolling through
nine nonzero statuses on narrow screens. Physical touch devices remain untested.

## Inventory toolbar spacing

The header gap on both lists changed from 24/16/12 px to 12/10/8 px at
desktop, tablet and phone widths. Windows Edge, Firefox and WebKit fixture
measurements covered 320, 390, 640, 641, 768, 940, 941 and 1366 px. An initial
360×740 Edge accessibility check caught a partly covered favourite button.
Tightening compact footer spacing kept eight single-digit counts on one row
in that fixture. Coarse pointers retain the 44 px minimum. For HTML SHA-256
prefix DE34760E, `pnpm build` and the targeted Edge run
`node --test --test-concurrency=1 tests/browser-header.mjs tests/browser.mjs`
passed (17/17). No physical mobile devices were tested.

The next build (E598C6EC) uses the same 12/10/8 px spacing below the toolbar
and along both sides of Dashboard and Devices. Windows Edge, Firefox and
WebKit measurements at the same eight widths confirmed matching gaps and no
horizontal page overflow. Independent Edge review at 12 widths confirmed
the 12 px grid gaps and clearance above the footer. After `pnpm build`,
`node --test --test-concurrency=1 --test-timeout=30000 tests/browser-header.mjs tests/browser.mjs tests/browser-monitor.mjs`
passed all 25 checks in Edge.

For HTML 7FEC6424 the matching gaps are 10 px above 940 px and 8 px on
smaller screens. A 6 px phone trial failed the 320 px accessibility check
with the status menu open, so phone spacing stays at 8 px. The same 25 Edge
tests and eight-width measurements on Edge, Firefox and WebKit passed.
Card-to-card spacing remains 12 px.

The 9557F62E frontend uses 8 px for both outer margins and card gaps,
including the custom column calculation. Edge QA verified 2–7 columns and
last-device clearance. The initial phone layout left a partially covered
device link under the open All popup. Docking the narrow menu to the footer
and tightening its internal spacing resolved the 320 px check in Edge,
Firefox and WebKit on Windows. The same 25 affected Edge tests passed.
Touch targets retain their 44 px minimum on coarse pointers.

## Dashboard group navigation

For DD5CAD30 on Windows, `pnpm build` and `pnpm test` passed all 75 frontend
tests. Independent QA ran five focused header and group tests in each of
Edge, Firefox and WebKit against synthetic devices. All 15 passed, including
keyboard navigation, automated accessibility checks, role restrictions,
group selection across the 940 px breakpoint and counts for nested groups.
The Firefox run used the local browser cache outside the sandbox after a
sandbox launch failure. An additional Edge fixture verified Operator drag
and drop with an intercepted write.

The first single-line style let long labels overlap counts. Restoring that
style in a fixture reproduced the failure. Parent and subgroup regression
checks now require an ellipsis, a complete accessible name and title, and
space for the count and edit control.

## Desktop side margin preview

The 1015C7AE build changes only the desktop inventory side margins to 2 px.
At 940 px and below they remain 8 px. Windows Edge passed the 20
browser-header and browser-monitor tests plus eight-width measurements
on Dashboard and Devices. Independent Firefox and WebKit checks found that
the table and grouped heading focus outlines extended beyond the new edge.
Moving the desktop focus outline inward resolved both. Final checks on all
three engines confirmed 8 px vertical and card gaps and no page overflow.

## Sticky inventory controls

In 1015C7AE the header and toolbar both scrolled away. The first sticky
candidate left part of two device actions covered when opening All at
320 × 640. Letting both top rows scroll together on short screens fixed
the target-size failure. For 092B5043 on Windows, `pnpm build` and
`pnpm test` passed with 77 tests. Independent Firefox and WebKit runs
passed nine focused browser-header tests each, including the phone menu,
48-device scrolling, wrapped headers, selection and last-device clearance.
Edge also passed six viewport sizes with 63 synthetic devices and forward
and reverse keyboard traversal on Dashboard and Devices.

## React as the default embedded page

The approved demo used frontend revision 0432800. Its source tree matches
ed90803. The HTML produced by `pnpm embed` and the Git checkout of
`src/index.html` both have SHA-256
`092B5043CA9506D0F706750C97EF1769A65C56FC329623BF2CFA01981AEE0144`.
The page served by the demo matched after version substitution. Independent
review confirmed the same staged bytes and the original dashboard Git blob
in `frontend/recovery/index.html`. All 50 protected inputs are unchanged.

On Windows, a fresh export of the Git index with no frontend build step passed
locked restore, `dotnet build src/PingDesk.csproj -c Release --no-restore` and
`./Build.ps1`. Both Windows and Linux x64 manifests list the HTML hash above.
The extracted Windows ZIP passed `node frontend/scripts/loopback.mjs <exe>`
with the packaged React interface and `python qa/smoke.py <archive>` over
HTTP and HTTPS. The unchanged offline Storage suite passed. Linux was
cross-built only.

All 77 React checks passed with `pnpm test`. In a second disposable export,
copying the recovery page to `src/index.html` restored the original checksum.
The .NET Release build and all 23 legacy checks in `qa/dashboard.cjs` passed
with installed Edge and synthetic fixtures.

## PingDesk home link

On Windows, `pnpm build` and all 78 checks in `pnpm test` passed.
Independent WebKit and Firefox runs each passed all eight tests in
`tests/browser.mjs`, including the expanded sidebar, keyboard activation
of the collapsed icon, clearing a filtered selection and closing the
mobile menu. Navigation issued only GET requests against synthetic data.
A separate device-detail check covered Admin, Operator and Viewer at
1366, 940 and 320 px respectively, including Back without a page reload.

## Device order and group notifications

The original inline confirmation moved cards down 44 px and remained for
over four seconds in a synthetic WebKit session. On Windows, `pnpm build`
and all 81 checks in `pnpm test` passed after moving it above the footer.
Independent Firefox and WebKit runs each passed the three notification
tests in `tests/browser-header.mjs`. These cover repeated saves, placement,
timing, reduced motion, stable card positions and immediate dismissal.
Additional Edge checks covered drag and drop, a persistent revision conflict,
the 200 ms fade, keyboard dismissal and automated accessibility at 320 and
1260 px. No native mobile device or installer was tested for this change.

## React uptime and packet loss

Independent Windows QA reproduced an isolated loss resetting the displayed
timer at `bde0cae`. The next reply showed 5 seconds instead of 15. On server
revision `2816554`, the focused storage checks passed with
`dotnet qa/bin/Debug/net10.0/Storage.dll --uptime` and
the corresponding `--accuracy` fixtures. A disposable v1.3.7 schema 122
fixture retained four readings, two incidents and 50% loss, passed SQLite
integrity checks and established a timer on the first new reply.

Independent Edge tests intercepted the dashboard root and API routes with
the server content security policy and version substitution. They compared
33 serialized server snapshots with badges, loss, latency and elapsed time,
including the default and inherited thresholds, errors, pauses, restarts
while online and offline, high latency on recovery and UTC changes. The
browser clock was deliberately set to 2010. The same review covered the
table and device details, failed refresh, phone width, both themes and the
floating save confirmations. This exercised the generated page without
contacting a live monitor. Use `pnpm build`, `pnpm test` and
`node scripts/baseline.mjs --candidate` in the frontend directory to
repeat the repository checks after embedding. All 86 frontend checks passed
with Node 24 and Edge on Windows. The embedded HTML matched the independently
tested bundle byte for byte. The baseline check matched 52 protected inputs
and the original recovery page.

## v1.4.0 release candidate

On Windows with Node 24, pnpm 11.25.0 and .NET 10.0.405, the frozen
offline restore, `pnpm build`, `pnpm embed`, the candidate baseline check
and all 89 checks in `pnpm test` passed. Edge reproduced stale reachability
labels after a failed poll before the correction. Independent retests passed
for the corrected bundle, including failed state reads, storage errors,
recovery, saved uptime and fixed-period history. Stalled response headers
and bodies each resulted in one write and one reconciliation read.

With the Release executable running from a disposable data directory,
`node frontend/scripts/loopback.mjs <executable>` passed first-account
creation, adding loopback, real ICMP, graph, reload, history, CSV, PDF
preview, health and sign-out. `python qa/export_timezones.py <executable>`
passed UTC, America/New_York and Asia/Kathmandu across direct and queued
CSV, PDF, preview, bundled exports, PNG and split PNG. The application
upgrade fixture used v1.3.8 data on schema 122, including three accounts,
devices, historical settings, uptime, losses and monitoring gaps.

## Device return navigation on the v1.4.0 baseline

The release tag and local base both resolved to `015a808`. The initial
`pnpm build` matched the embedded release HTML byte for byte. Edge and
WebKit reproduced the fixed All devices destination and loss of filters
on that build. The candidate passed the following checks on Windows.

- `pnpm build` and `pnpm test` passed all 95 tests using Edge for browser
  checks. Independent WebKit and Firefox runs of
  `node --test --test-concurrency=1 tests/browser-device-return.mjs`
  passed all six cases each. The 360 px and desktop tests retained the
  selected group, search and vertical position within two pixels.
- Additional synthetic Edge checks covered the status filter, a fresh
  Dashboard, missing readings, unavailable devices, malformed history
  state, detail reload, keyboard activation and browser Back and Forward.
- `frontend/scripts/package-candidate.ps1 -Target win-x64` and
  `node frontend/scripts/loopback.mjs <extracted-exe>` verified the
  embedded page, device navigation from both lists, graph, reload,
  history, CSV, PDF preview and sign-out using disposable data.
- No Linux, native mobile or service installation tests were run for this
  frontend change. Existing demos were left running without updates.

## Latency tooltip

On Windows, `pnpm build` and all 96 checks in `pnpm test` passed. Independent
WebKit and Firefox runs each passed three focused checks in
`tests/browser-monitor.mjs` covering the exact pointer and keyboard readouts,
mixed readings and threshold controls. Synthetic Edge checks covered
comparison mode and a 360 px layout with missing and interrupted readings.
No installer or running demo was changed for this check.

## Recorded history availability

Reproduced the retention cutoff on `8b9bc8c` with three days of records
and 180 days of retention. On Windows, `pnpm build` and all 103 checks
in `pnpm test` passed. Independent Firefox and WebKit runs each passed
all four cases in `tests/browser-availability.mjs`. They cover a timeout
behind a full page, an earlier comparison device, an empty overlay,
no records, lookup failure and the exact start-only label.

Additional Edge fixtures verified caching, retry and exact comparison
bounds in the second occurrence of a repeated Halifax hour. The initial
test expected explicit zero seconds. Edge omitted them. The corrected
assertion accepted either spelling and verified both UTC requests.
`node frontend/scripts/loopback.mjs <extracted-exe>` matched the packaged
Windows picker to actual disposable loopback records. The decade-long
history test was synthetic. No Linux installation or running demo was used.

## Dashboard device cards

On Windows, `pnpm build` and all 106 checks in `pnpm test` passed.
Independent WebKit and Firefox runs of `tests/browser-tiles.mjs` passed
three tests each. The desktop and mobile checks covered long names,
addresses, missing readings, keyboard controls and navigation. A separate
case checked line breaks around interrupted and mixed intervals.

An early preview wrapped a five-digit latency and misaligned rows with
different descriptions. The final Edge checks at 320, 360, 767, 944,
1280, 1440 and 1800 px found no clipped cards or wrapped metric values.
Firefox and WebKit measured equal latency positions across each desktop
row. Automated accessibility checks passed on synthetic light, dark and
phone-sized dashboards. No physical phone or running demo was tested.

## Inventory headings and refresh indicator

On Windows, the original desktop headings were 24 px left of Settings
and tablet headings were 6 px left. After `pnpm build`, all 108 checks
in `pnpm test` passed. Independent WebKit and Firefox runs each passed
nine checks using `node --test --test-name-pattern="headings align|Footer countdown|bottom bar|Phone footer|keeps the header" tests/browser-header.mjs`.
Dashboard, Lab, Devices and Settings had identical heading positions at
320, 768, 940, 941, 1024 and 1366 px.

Synthetic state requests verified automatic and manual resets and a
two-second device override. Separate Edge checks covered each 20% step,
a delayed HTTP 503 and recovery, plus automated accessibility checks
at 320, 1280 and 1440 px across light and dark themes. No running demo,
physical device or service installation was used.

## Server default countdown

WebKit reproduced a one-second ring beside the five-second default on
`176f560`. After decision 042, `pnpm build` and all 108 checks in
`pnpm test` passed on Windows. Independent WebKit and Firefox runs of
`node --test --test-name-pattern="Footer countdown|bottom bar" tests/browser-header.mjs`
passed five cases each. One-second polls and a manual refresh left the
five-second cycle intact. Changing the default to 17 seconds started a
new cycle with no extra reads. Synthetic Edge checks covered 1, 5 and
3600 seconds, ring progress and automated accessibility at phone and
desktop widths.

## Static interval and graph updates

On Windows, `pnpm build` and all 108 checks in `pnpm test` passed.
Independent WebKit and Firefox runs each passed nine checks with
`node --test --test-name-pattern="One-second device polls|bottom bar|Phone footer|Tile trends|Dashboard tiles" tests/browser-header.mjs tests/browser-tiles.mjs`.
Both lists displayed the default interval without a timer. Synthetic
one-second reads changed the tile latency and graph from 12.25 to 25 to
8 ms. Each step used one state request. Edge also drew a new peak after
a stable period on both builds. The original graph issue could not be
reproduced with these fixtures. Automated accessibility checks passed
at 320 and 1440 px.

## Shorter wording and information buttons

On Windows, `pnpm build` and all 121 tests in `pnpm test` passed.
WebKit and Firefox each passed 10 independent cases with
`node --test --test-concurrency=1 tests/browser-copy.mjs tests/browser-tiles.mjs`.
The first design stretched the device link over metric hover targets.
A new pointer test reproduced the wrong Min value. Restoring the original
link and placing the coverage button with the card controls fixed it.

The checks covered the short drag hint and Ctrl-drop, unknown coverage,
exact ping history IDs and unverified flags, separate live diagnostics,
threshold sources, graph and timeline navigation, conditional report
guidance, validation, roles and editing. Additional Edge checks with
synthetic data covered hover, keyboard and automated accessibility at
360 and 1366 px. A 320 px emulated touch screen verified tapping, outside
dismissal, long threshold lists and keyboard scrolling. Native mobile
devices and manual screen-reader behaviour remain unverified.

## v1.4.1 release preparation

A new isolated Windows checkout from the complete reviewed frontend candidate
23e00da passed TypeScript type checking and all 121 frontend checks
(121 passed, zero failed, skipped or cancelled) using Node 24.24.0 and Edge.
The prepared embedded page and the previously reviewed generated React bundle
were byte-identical (SHA-256
F92219852776F105F6538F4AB3DF6320A209C5002A8AD3AA6720067EA7691DB7).
The v1.4.0-to-candidate protected-input diff contained only the embedded HTML;
the version and packaging guide updates for v1.4.1 do not change executable
backend source, dependency locks, database schema or workflow logic.
The baseline check now points at the release metadata commit, and preserves
the original recovery page. The earlier WebKit/Firefox and accessibility
verification applies to the identical reviewed frontend source and bundle.
No running demo, monitoring service or WSL endurance process was accessed.

## Device panel trial on development-ui

Windows x64, synthetic fixtures, candidate HTML SHA-256
`706C9B5C6916DCDD1CC9F9E97835A612F1A88A64210616CB8C29E2BD31402392`.
Before the change, even the opt-in fixture navigated to a device page.
Early builds could obscure the selected tile or leave the maximized
panel below the header. Both cases have regression tests.

- `pnpm build` passed. `pnpm test` passed 138/138 with Edge and Node.
  Settings tests covered Admin, Operator and Viewer, preference isolation
  and zero writes to the server.
- Independent runs of `node --test --test-concurrency=1 --test-timeout=26000 tests/browser-panel.mjs`
  passed 14/14 each with BROWSER_ENGINE set to firefox and webkit.
- Additional Edge fixtures checked 621, 768, 1024, 1366 and 1440 px widths,
  scroll position, cancellation on switch and close, comparison, export
  dialog and bulk selection. Automated accessibility checks reported no
  violations for the docked and maximized graph at 1440 px.
- An isolated offline Viewer preview opened the panel and history and
  switched to the full page after saving and reloading. No network requests
  were made. At 621 × 540 the graph needs scrolling inside the panel.
  No live server, package or native mobile checks for this frontend change.

## Remembering device panel height

Windows x64, candidate HTML SHA-256
`70FA5F5B9B5619132FB503F6D20D9D7C3AA79309E5EE89097B52656E8D6A2D92`. On
df1091a, resizing from 374 to 422 px and signing in again reverted to
374 px. The revised Edge session fixture returned to 422 px on Devices
after resizing on Dashboard. A separate fixture confirmed a single write
to local storage on drag completion, no writes on an interrupted drag
and fallback from an invalid preference.

- `pnpm build` passed. `pnpm test` passed 138/138 using Edge and Node.
- Independent Firefox and WebKit runs passed 6/6 each with
  `node --test --test-concurrency=1 --test-timeout=26000 --test-name-pattern='Panel height|per-user Dashboard|Opening details' tests/browser-panel.mjs`.
  Both verified keyboard and drag persistence, temporary height limits,
  reopening, reload and account isolation with no server writes.
- Synthetic browser tests exercised browser storage. They do not test
  native mobile devices or synchronization across browser profiles.

## Manual backup integration

The software architect verified the two locked restores, Release and QA
builds, full Storage suite and independent manual backup checks on Windows
for `99ccae6`. The checks include revoked sessions, copy contention,
insufficient space calculations, failed verification, cleanup and rotation.

`pnpm build` and `pnpm test` passed 145/145 on candidate HTML
`970626498CACCE3862E35C10945A0D49D8067DCFF9C150803CA5E69AEF56ECA7`.
Independent Firefox and WebKit runs each passed the seven cases in
`node --test tests/browser-manual-backup.mjs`. The first build sent two
POST requests on synchronous double activation. The corrected button
guards the request before the disabled state renders. Edge fixtures also
verified recovery after reload, conflict handling and invalid filenames.

A staged Windows package served the built UI on an ephemeral loopback
port with an empty disposable data directory. Edge created the first
administrator, turned automatic backups off and started one job. The
resulting file passed `--backup-info` with manual kind, matching build and
schema 122. Unsaved form changes stayed local. Re-enabling the schedule
preserved the copy. Anonymous requests, missing CSRF headers, destination
overrides, Viewer and Operator access were rejected. Linux execution,
physical disk exhaustion and a shutdown mid-copy were not tested here.

## Shared group order and favicon, v1.4.2 integration

Windows x64 on `35022a6`, HTML SHA-256
`B4DC83D04A8D99A8E2903B7038532B2A17CE17BD96DA26529DEDA66E0F8841FC`.
`pnpm build` and `pnpm test` passed 152/152. Independent Firefox and
WebKit tests covered root and nested moves, reload, roles, conflict
handling, invalid drops and grouped lists. Additional Edge checks at
360 and 1380 px exercised an empty list, creating groups, moving a
subgroup in the editor, changing parent, cancelling, deleting a group
and automated accessibility. Edge, Firefox and WebKit matched the icon
path to the sidebar and verified contrast pixels at 16 and 32 px.

An initial disposable Windows harness stopped on a duplicate JavaScript
variable before the browser test. The corrected harness verified a fresh
Windows package with an isolated Edge profile. Tab metadata matched the
inline SVG at sign-in, Settings, Dashboard and Devices. With a loopback
target, a root drag and subgroup keyboard move survived reload. Membership
IDs, policy rows and an existing history sample were preserved. The same
package passed manual backup inspection and role checks.

## Open acceptance checks

Native installer upgrade and rollback, off-host ICMP comparisons, manual
screen-reader assessment and extended load testing remain separate from
these checks. Browser engines on Windows do not establish native Safari or
mobile OS behaviour. Automated checks cover representative workflows and
do not certify every combination in the [parity checklist](migration.md).
The original dashboard remains available in `frontend/recovery/index.html`.
