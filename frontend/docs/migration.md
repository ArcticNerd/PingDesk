# PingDesk UI migration and acceptance checklist

Baseline 94f4f52b50b2281b06a1dd0e7a4e78ea22d8a5e2 on development-ui, v1.3.7,
schema 122. Started with clean index and files. baseline.sha256 records raw Windows
checkout hashes, including the recovery HTML, server, tests, packaging and CI. On
other platforms compare Git blobs for line-ending independence. Recovery source is
`git show 94f4f52:src/index.html`. Retain the current resource until approval.

## Design decisions

- [Sonarr](https://sonarr.tv/) and [Radarr](https://radarr.video/) expose multiple
  views over one inventory. [Bazarr](https://www.bazarr.media/) keeps manual tools
  close to automated monitoring. Use a fixed navigation rail, contextual toolbar,
  alternate compact table and card views, then a deep-linked device workspace.
  Put service diagnostics under System, device policy under Settings and keep
  monitoring separate from account management. A menu replaces the rail on phones.
- [Mantine AppShell](https://mantine.dev/core/app-shell/) offers responsive fixed
  regions. The six destinations, native dialog and compact table fit CSS grid and
  native controls with fewer packaged dependencies. Share CSS tokens, visible
  focus, labelled statuses, buttons, fields, feedback and responsive patterns.
- React and strict TypeScript, React Router hash paths and a single inline Vite
  document match the only page route GET /. Preserve __PINGDESK_VERSION__, the
  existing CSP and same-origin cookies. No production Node, CDN, proxy or service
  worker. Keep server state separate from local display settings and draft edits.
  TanStack Query reads use explicit lifetimes and cancellation. Disable automatic
  retries. Never queue offline mutations. All JSON writes require X-PingDesk: 1.
- Each numbered gate requires independent QA evidence before promotion. A passing
  build alone does not certify parity. Test on synthetic targets and disposable data.

## Dashboard header and status labels

Dashboard and the Devices list show the active group, visible count and quick
actions in the application header. On narrow screens actions wrap below the
heading. Device detail retains its own title. A sticky bottom bar keeps Reset
dashboard view, the effective interval and configured retention visible on both
lists. The last device scrolls clear of it.

The header, toolbar and any selection actions stay together at the top during
scrolling. A ResizeObserver measures wrapping, including the footer. If pinning
would leave less than 240 px or 40% of the viewport for the devices, the top
rows scroll with the page. The footer stays pinned. Keyboard scrolling accounts
for both bars.

Selection still supports Shift-click
ranges, Ctrl+A or Command+A for filtered devices and Escape to exit.

The bottom bar on both lists displays only nonzero status counts for the
current group, before search and status filtering. Select a count to filter
devices or select it again to clear the status. Open All for every status,
including zeros. If the selected count falls to zero, its shortcut disappears
and the selection remains active in All. All devices clears just the status,
preserving the group and search. Escape closes the dropdown.

Hover or focus a compact icon to read its name. All also provides Show status
names and Hide status names. This reuses the existing per-user preference in
this browser for this origin. It never writes server configuration. Clearing
site data restores the compact default.

## Dashboard groups

The expanded desktop sidebar shows All devices, Favourites, named groups and
Ungrouped directly below Dashboard. Names use an ellipsis when space runs out.
Hover to read the full name. Group counts and offline counts stay visible.
The same group controls move to the Groups button when the sidebar is
collapsed or the viewport is 940 px wide or narrower. Devices keeps its
Groups button. Both presentations use the same selection, permissions and
group actions.

## Historical timeline

Open a device from Dashboard or Devices and select Graph. The playhead is the
inclusive end of the displayed UTC window. Click or drag to seek, scroll
horizontally or Shift+scroll to pan, or use the arrows for single seconds.
Page Up moves forward a window and Page Down moves back. Home and End choose
the retention edges. Zoom in or out to change the span around a fixed end.
The named duration presets follow the latest readings. Live returns to the
five-minute rolling view. The local end stamp includes its UTC offset so the
two instances of a repeated hour can be distinguished.

Only the primary device supplies the overview. Its bars show bucket peaks,
with the window maximum at its recorded time. A bucket can contain both
observations and interruptions. Blank intervals, unqueried time, pauses,
skipped checks, local errors, losses and outage intervals remain distinct.
The historical readout describes the selected second and separately labels
any earlier observation. Status now and the live scheduler continue to
describe the present. See [evidence limits](backend-observations.md).

The overview reuses the graph response. Pointer changes update the selection
immediately, retire the active read and wait 180 ms before fetching. The
window uses at most 600 buckets for one track or 700 per comparison track,
with at most two readers at once. The comparison is published as a unit.
A device-local cache holds at most eight historical series for 30 seconds,
excluding the most recent minute and large outage or policy lists. It keys
on revision, device order, threshold basis, period and resolution. Leaving
the device releases the cache. Ping history, outages, statistics and reports
use the same selected bounds through their existing request paths.

## Priority and parity gates

1. **Foundation**. Build one offline document with notices and a frozen dependency
   graph. Exercise keyboard navigation, collapse, mobile menu, route reload, dark
   and light themes. Test failed reads, same-revision identity changes, aborts,
   response ordering and no repeated write on conflict or lost acknowledgement.
2. **Sign-in and monitoring**. Public GET who, POST setup/login/logout, HTTP warning,
   first-account race, throttling, 401 and 403. GET state controls Admin, Operator,
   Viewer and live server time. Verify preferences, quick search including metadata,
   status and group filters, favourites, nesting, fold, grouped cards, table, sorting,
   columns, compact/standard/large sizes, type icons, refresh time, live faults.
   Device detail GET series needs current status independent of fixed period,
   latency, loss, skipped checks, unknown coverage, pauses, errors, upstream,
   scheduler, previous reply, thresholds, stats and chart interruptions. Test
   presets from one minute to 30 days, custom local times, retention, live,
   zoom, previous/next, keyboard alternatives, resize and full view.
3. **Editing and administration**. Operator+ POST config with complete revision,
   never replay. Verify quick add, bulk paste/import validation, metadata, safe
   links, notes, copy address, parent dependencies, ordered group membership,
   inherited thresholds and cadence representation, group CRUD, drag order,
   pause/resume one/all, select visible/range, bulk changes and revision-bound undo.
   GET activity and Operator+ POST activity. Admin-only removal and server defaults,
   retention confirmation, automatic copies, GET/POST users explicit account
   actions and GET health including backup, storage, scheduler, cleanup, export
   readiness and certificate. Verify Viewer can browse, customize and export.
4. **Evidence**. GET history-limit then history with through, high-water snapshot,
   50+1, timestamp and string sequence cursors, fractions, all six filters,
   historical/current basis, provenance, expiry and refresh. GET events details,
   pinned device/group membership, exact totals vs 10k cap, timeline, 15-minute
   expiry and inspect links. Compare 2–8 aligned series with two active readers,
   duplicate names, keyboard inspection and interrupted bins. POST reports with
   exact IDs, bounds, filters, basis, sections, notes, local/UTC/custom IANA,
   full history, PNG, PDF, combined ZIP and CSV combined/individual/summary/
   comparison/outages. GET reports/{id}, POST cancel and GET file with preview,
   print, background, edit, failure, expiry and session ownership. GET export
   is the direct CSV API. The original dashboard uses jobs for CSV. Exercise
   direct CSV separately in package tests. Never reconstruct exports in JS.
5. **Acceptance**. Compare against qa/dashboard.cjs, qa/first_admin.py,
   qa/export_timezones.py, offline .NET tests, browser checks and package smoke
   on matching Windows and Linux. Check notices, built HTML, hashes and installer
   inputs. No merge, release, deployment, service installation or WSL changes.
   Record platform gaps separately. Keep backend issues in backend-observations.md.
