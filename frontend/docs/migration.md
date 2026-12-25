# PingDesk UI migration and acceptance checklist

The original React migration began at 94f4f52 on development-ui, v1.3.7,
schema 122. The uptime integration advances the server and QA baseline to
2816554. Only Database.cs, Monitoring.cs, the QA entry point, accuracy and
uptime fixtures and the packaged smoke check changed in that baseline.
The v1.4.0 baseline at `ab7e3d2` also covers the restored authorization and
backup checks, versioned project and package guides, and release fixtures.
The approved manual backup API at `99ccae6` updates Accounts.cs, Database.cs,
Program.cs and the corresponding QA checks. Schema 122, the monitoring
engine, dependencies, service and installer configuration are unchanged.
The file baseline.sha256 records raw Windows
checkout hashes, including the recovery HTML, server, tests, packaging and CI. On
other platforms compare Git blobs for line-ending independence. Recovery source is
`frontend/recovery/index.html`, identical in Git to `94f4f52:src/index.html`.
The React dashboard shipped in v1.4.0 and is now the default on main. The
development-ui branch remains the dedicated embed/candidate workflow. The
protected-input baseline was advanced for reviewed v1.4.1 CI maintenance at
`332dbce`; see the current baseline guard for exact provenance. Normal .NET builds
embed the tracked `src/index.html`. See [delivery and recovery](../README.md#delivery-and-recovery).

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

## Group ordering and browser tab icon

The stable v1.4.2 integration at `e00d6cf` includes the reviewed backup
API. Verify only group slots within one sibling set change on save,
including interleaved lists. Check device membership and rule priority,
Viewer restrictions, keyboard moves, drag, new and removed groups, stale
revisions and the group editor. Check the existing pulse mark in the tab
on sign-in and hash navigation with no separate asset request.

## Optional device panel

In Settings → Dashboard, enable **Open device details in a bottom panel**
and save. Check the preference survives a reload for the same account and
browser without a server write. Verify the default full page, direct links
and windows narrower than 621 px or shorter than 540 px.

On Dashboard cards, Dashboard table and Devices, choose a device and switch
to another while keeping the list filtered. Check Graph, Ping history,
Outages, Statistics, Compare and report actions. Drag the top edge or focus
the separator and use Up, Down, Home or End. Maximize and restore without
resetting the view. Close with × or Escape and check keyboard focus returns.
Escape in a dialog dismisses that dialog first.

Resize and reopen the panel on the other inventory page. Confirm that
the height survives reload and sign-in for the same account. Check that
a shorter window temporarily limits the panel, then restore the original
window size. Other accounts should retain their own preferences.

## Dashboard header and status labels

Dashboard and the Devices list show the active group, visible count and quick
actions in the application header. On narrow screens actions wrap below the
heading. The title aligns with Settings even after selecting a group.
Device detail retains its own title. The bottom bar keeps Reset dashboard
view and the default probe interval visible on both lists. The interval
is plain text and changes only when the server default changes.
Retention stays in Settings. The last device scrolls clear of the bar.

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

## Contextual help

Hover over an information button or focus it with Tab. Click or tap to
keep the explanation open. Press Escape or tap outside to close it. With
the button focused, use the arrow keys to scroll longer explanations.

In Statistics, Availability explains loss, coverage and no-reply time.
The icon beside Thresholds shows the dates, warning and critical limits,
and their sources. Live check details expands separately. Ping history
keeps the reading ID and outcome in each row, including any Unverified
flag. Use the information button beside the result for its thresholds.

Device and group settings show examples, inherited values and the
saved limits separately from unsaved edits. Reports show the selected
threshold and CSV rules on demand. Keep warnings and actionable errors
visible without opening help. Ctrl-drag still adds group membership
even though the drag hint is shorter.

## Dashboard groups

Click the PingDesk name or icon to return to All devices from the sidebar
or mobile menu. This also clears the current group, filters, search and
selection when already on Dashboard. Saved preferences are preserved.

The expanded desktop sidebar shows All devices, Favourites, named groups and
Ungrouped directly below Dashboard. Names use an ellipsis when space runs out.
Hover to read the full name. Group counts and offline counts stay visible.
The same group controls move to the Groups button when the sidebar is
collapsed or the viewport is 940 px wide or narrower. Devices keeps its
Groups button. Both presentations use the same selection, permissions and
group actions.

Device order and group save confirmations float above the bottom bar on
Dashboard and Devices. Each save starts a fresh three-second display.
Use the × to dismiss immediately. Reduced motion skips the fade. A save
error stays visible for review.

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
   With automatic backups saved off, verify Admin-only POST backups/manual
   with an empty object and GET backups/manual/{id}. Check one start on
   double activation, reload during a copy, status-only retry, failed jobs,
   server-generated filenames and preservation of unsaved settings.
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
5. **Acceptance**. Run React browser fixtures and compare with the original
   dashboard in a recovery checkout using qa/dashboard.cjs. Run qa/first_admin.py,
   qa/export_timezones.py, offline .NET tests, browser checks and package smoke
   on matching Windows and Linux. Check notices, built HTML, hashes and installer
   inputs. No merge, release, deployment, service installation or WSL changes.
   Record platform gaps separately. Keep backend issues in backend-observations.md.
