# Backend observations

The host embeds only src/index.html and replaces a version token. No extra asset
routes or history fallback are required for a self-contained hash-routed client.
The server authorizes each route and owns report files per session. The browser
cannot resume a list of past jobs via a discovery endpoint. Preserve the existing
in-page job lifetime. No confirmed backend defect or required change at intake.

## Uptime integration

The original server moved the timer on each lost ping and again on the next
reply. The React branch now uses the v1.3.8 server fix. For each device in
`/api/state`, `since` is a Unix timestamp in seconds. Subtract it from the
same response's `serverTime` only when the current status allows a duration.
An online, warning or critical device can have an established Up timer.
Offline and upstream states use the first loss of the confirmed run. A zero
timestamp supplies no duration. Suppress elapsed time when UTC moves behind
the timestamp. Keep history filters and browser time out of this calculation.

An optional `device_uptime` table on schema 122 stores the timer alongside
the reading in the same transaction. Older files start their first timer at
the next successful reply. An unconfirmed streak clears at a restart or
pause. A confirmed outage survives until a reply. Elapsed time can include
unobserved gaps. Coverage and the raw incident list retain their own meaning.
