# Backend observations

The host embeds only src/index.html and replaces a version token. No extra asset
routes or history fallback are required for a self-contained hash-routed client.
The server authorizes each route and owns report files per session. The browser
cannot resume a list of past jobs via a discovery endpoint. Preserve the existing
in-page job lifetime. No confirmed backend defect or required change at intake.

## Timeline evidence limits

The timeline works with the existing endpoints. Readings.Read builds window
metrics. The live monitor separately resolves stale checks, dependencies and
alert transitions. A historical summary's kind cannot reconstruct those
decisions. The first timestamp in a bucket does not identify each spike.
Only the overall maximum has a dedicated timestamp. Outage summaries use
seconds and may be clipped, estimated or truncated at 10,000 rows. The
browser displays those limits. It never infers an outage from an empty bin.
History pages retain their existing 50-row cursor and frozen view.

For exact replay of historical engine classifications, the lead software
architect would need to evaluate recording transitions with the effective
policy, dependency and clock context. A possible read contract is
`GET /api/status-at?id=42&at=1780000000`, with the same authentication,
device validation and retention checks as series. Return device ID, requested
UTC second, nullable recorded status and effective UTC instant, nullable
policy revision and upstream device ID, and a coverage reason when there is
no reliable state. Old periods without this evidence must remain unknown.
This is a proposal only. The frontend never calls this route.

Series aggregates bound response points but the server still scans the
selected samples within its history reader deadline. If sustained multi-year
review exceeds that limit, evaluate server-side rollups separately. Use the
same series contract and preserve event boundaries, coverage and exact peaks.
No backend or schema changes are part of this candidate.
