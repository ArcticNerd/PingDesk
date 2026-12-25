# Using PingDesk

[Home](../README.md) · [Installation](installation.md) · [Operations and recovery](operations.md)

This guide describes the React interface in v1.4.2, including live monitoring, configuration, exports and the meaning of recorded history. Use the in-app information buttons for calculation and threshold details.

## Use the React dashboard

Open **Dashboard** or **Devices** to see live checks in tiles or a table. Select a device to open **Graph**, **Ping history**, **Outages** or **Statistics**. In **Ping history**, select **View graph** on a reading to inspect its surrounding period. To use the optional bottom panel instead of the default full-page device view, enable **Open device details in a bottom panel** in **Settings → Dashboard** and save. Drag the top edge to resize the panel; its height is saved for your account in that browser.

In **Graph**, select **Compare**, search by name or address and select up to seven additional devices. Drag across a time interval to zoom and choose **Go live** to resume the moving range. **Stop comparing** returns to the primary device. The summary below the graph describes the primary device. Use **Custom** to choose a time period, the previous/next period arrows to navigate, or **Go live** to return to recent readings. The device back arrow returns to its originating Dashboard or Devices view.

The live **Up** timer uses the server's reachability history. Short runs of lost replies still affect packet loss and can appear in **Outages**. The timer resets when consecutive network failures reach **Misses before offline**. A new reply starts it again. High latency and local check errors do not reset the timer. It survives pause and service restart and can include periods of unknown reachability. Current status can show **Pending** until a fresh check commits.

### Screenshots

See the [screenshots index](screenshots/README.md). Older screenshots are retained separately and do not depict the current React UI.

## Configure devices and export reports

### Track upstream outages

Open **Device settings**, choose a **Parent device** and select **Save changes**. A device can have one parent and multiple dependants. Parents can be in other groups. A failed device with an offline ancestor appears in purple. Checks continue independently for every device. The outage list shows a possible upstream device when incidents overlap. This uses the current dependency tree, so verify the cause before taking action.

### Tune monitoring

Use **Advanced settings** in **Settings → Server defaults**, the group editor or **Device settings**. Set warning and critical latency and loss, the consecutive alert count, consecutive misses before offline, and timeout. Groups can also set the default interval. Blank fields inherit individually. Device settings take priority, followed by the first assigned group with a value (including its parent group), then server defaults. The device editor shows group priority and effective limits. Editing a device's name or other details preserves its saved cadence. In server **Advanced settings**, the warning and interval overrides take precedence over the basic settings until cleared.

**Consecutive pings before warning or critical** accepts 1–100 and defaults to 3, including on upgrade. With a 50 ms warning threshold and a count of 3, a device warns after three consecutive replies above 50 ms. Critical latency needs three consecutive replies above the critical threshold. A reply at or below the warning threshold clears a latency alert. A loss alert needs the configured number of consecutive network failures and the corresponding rolling loss threshold. A local check error breaks the alert streak and has its own status. **Misses before offline** is evaluated separately and **Offline** takes precedence over a loss alert. Individual checks still appear in history. Gaps can delay alerts. For example, a run of 100 hourly checks spans more than four days, so keep at least five days of history for that setting.

### Reorder groups

Admins and Operators can drag a group onto another group at the same level under the same parent. A top-level group moves with its subgroups. The order is shared across accounts. All devices, Favourites and Ungrouped stay in place.

For keyboard control, focus a group name and press **Alt + Up** or **Alt + Down**. On a touch screen, open the group's pencil menu, choose **Move up** or **Move down**, then **Save group**. Dragging and keyboard moves save immediately. These actions leave each device's memberships and rule priority unchanged.

### Work with several devices

Click **Select** in tile or table view. Click devices individually, Shift-click a range or choose **Select filtered**. Selections carry across groups and filters. The toolbar shows how many selected devices are outside your current filter. Choose **Done** or press Escape to leave selection mode.

- In **Edit selected**, choose an **Operation**. **Edit selected fields** applies only checked fields. Leave a checked number blank to restore inheritance. You can also pause, resume or change group memberships. Choose **Export selected** to report on the selection.
- **Undo bulk changes** restores configuration after the last bulk edit until another configuration save or page reload. Missed checks and closed outages remain as recorded. Administrators can use **Remove devices** to delete devices and their history permanently.

### Keep device information and activity notes

Expand **Device information** when adding or editing devices. Type, location, description, management URL, asset tag and notes are optional and searchable in the current group. Enable **Show device type icons** in Settings to display them in tiles and tables.

Open **Device settings → Notes & activity** to read the device’s activity. Viewers can open **Device information**. Operators and administrators can post timestamped notes alongside automatic change entries. Activity stays with the device until removal. Everyone with dashboard access can see this information. Keep credentials out of URLs and notes.

### Export and preview

1. Open **Reports**, choose **Export** on the dashboard, or select **Export report** from a device graph. The graph export offers **Period shown in dashboard**. You can also choose a preset or **Custom**.
2. Choose **PDF report**, **CSV data**, **PDF + CSV (ZIP)** or **PNG graph**. CSV layouts include combined readings, per-device files, summary statistics, **Side by side · one-second buckets** and outage history.
3. **Export time zone** defaults to **Local**, the time zone detected by your browser. Select **UTC** for the original timestamp format or **Custom** to search for a named zone such as `America/Halifax`. If detection is unavailable, the dialog defaults to UTC.
4. Choose **Preview PDF** to inspect or print the report. Select **Edit options** to change sections. Reopen **View export** to check progress or cancel background work.

**Include device information and notes** is off by default. It adds device details, including management URLs and notes, to the PDF and a separate CSV in a ZIP. Activity entries are excluded.

The time zone controls timestamps in files, previews and download names. Date inputs stay in browser local time. Changing the output zone keeps the same readings and durations. Outside UTC, numeric offsets distinguish repeated times during daylight-saving changes. In New York, for example, `01:30:00 -04:00` and `01:30:00 -05:00` are an hour apart. An edited **Custom** bound within a repeated local hour can select the earlier occurrence. Use bounds outside the repeated hour and export with numeric offsets to distinguish the readings. If a zone is unavailable on the server, select UTC or another supported zone.

Statistics and charts use the full selected period. Graphs retain the peak of each time bucket. Dashboard graphs and PDF and PNG charts break lines across empty or interrupted buckets. Markers distinguish network failures, pauses, skipped checks, check errors and unknown coverage. A bucket with both replies and an interruption can still show its measured point. Comparison charts split after eight devices. Ping filters apply to combined and per-device CSV rows and to the **Individual pings** section of a PDF. Clear the ping filter to export PNG, summary CSV, comparison CSV or outage CSV. PDF ping tables show up to 100 recent matching readings per device. Use combined or per-device CSV for all matching readings.

Comparison CSV pairs readings within each UTC second by reading sequence within each device. If one device has more readings in that second, the other columns are blank on the extra rows. Use a raw CSV layout when you need exact timestamps or reading IDs. Outage reports allow up to 10,000 matching incidents. For a larger result, select a shorter period or fewer devices.

Temporary exports are session-restricted and expire after 15 minutes. Protect the data directory and allow disk space for large exports.

## User roles

| Role | Access |
| --- | --- |
| Viewer | Browse history and activity, select and filter devices, export reports, and save favourites |
| Operator | Viewer permissions plus adding, editing, grouping, and pausing devices individually or in bulk, and writing activity notes |
| Admin | Operator permissions plus removing devices, managing users, and changing server defaults |

## Troubleshooting a connection

Add the gateway and a device beyond it. When an outage appears, open the device graph, select **Compare**, and choose the gateway. Drag across the affected interval to zoom in. Check **Ping history → Network failures** to see individual misses.

All checks originate on the server. A missed reply can also mean a firewall or device filters ICMP. By default, three consecutive misses trigger **Offline**. Pauses and server shutdowns leave gaps in history.

## History and export consistency

Ping history keeps the same set of saved readings as you page back and forth. A ping that finishes late appears in a new view. Its historical thresholds still come from when the check started. Use **Go live** to see new results. If the view expires, choose **Refresh history**. Views last up to 30 minutes and can expire earlier after a restart, configuration change, retention cleanup or heavy use.

Outage pages keep the selected period and incident list fixed as you page. Choose **Refresh** to pick up new incidents or recover an expired view. An outage view lasts up to 15 minutes and can expire earlier if configuration changes. The lists and timeline display up to 10,000 recent incidents and show when more match. Outage counts include all matches. The longest interruption uses all matches. It is marked approximate when the result includes uncertain timing and shown as unknown when an incident cannot be timed within the selected window.

Packet loss divides network failures by replies plus network failures. Check errors, skipped slots and pauses are excluded. Coverage measures valid network outcomes among known slots. Check errors, skips and recorded collisions reduce coverage. A pause is outside the coverage denominator. Missing schedule evidence can make coverage unknown. Estimated no-reply time adds the recorded check interval for each network failure. The estimate can exceed the selected period. Outages show elapsed incident duration. Older records can include approximate durations and legacy failed-check counts.

Each report uses the device selection, UTC range and threshold basis submitted with the job. The PDF, graphs and CSV in one job share the database snapshot taken when generation starts. Select **Full history at export start** to resolve the retained span when generation begins. If a fixed period has aged out by then, choose a new period. A reading committed after the dashboard was loaded can appear in an export. Direct CSV uses its own database snapshot and stages a temporary file so slow downloads do not hold the database open.

CSV report jobs can still run if graphics are unavailable. After repairing fonts or graphics libraries, restart PingDesk to refresh the rendering result. For storage errors, check that the service can write to the `Exports` folder under the data directory.

Report files and direct CSV downloads share temporary space under `Exports/.pingdesk-tmp`. PingDesk accounts for active and ready files together and protects a 256 MiB free-space reserve. File generation has a two-minute budget. History detail and export generation share a limit of three database readers. If history is busy, retry shortly. If a history request times out, select a shorter period. For exports that reach the storage limit, let existing files expire, free disk space, or reduce the period or device selection.

**System → Export readiness** shows temporary space in use, pending or failed file cleanup, active history readers, cancellations and timeouts. If PingDesk reports unrecognized files in `Exports/.pingdesk-tmp`, stop the service and preserve the existing scratch directory in a separate location. Provide an empty, ordinary directory at `Exports/.pingdesk-tmp` with service write access, or let PingDesk create it on restart.
