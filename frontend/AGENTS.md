# PingDesk frontend

The repository guidance also applies. Work in the dedicated development-ui checkout.
Contributors share this one candidate by explicit, disjoint file ownership. Sequence
changes to shared interfaces through the lead. Keep the non-HTML inputs in
docs/baseline.sha256 unchanged. The original HTML is in recovery/index.html.
After independent acceptance, run `pnpm embed` followed by
`node scripts/baseline.mjs --candidate` from frontend.
Commit the generated `../src/index.html` with the React source.
No service tests on this host.

Use pnpm with the pinned lock, strict TypeScript, user-scoped local preferences and
react-router hash locations. Use the shared transport. A retry is a new user action.
Route reads must stop on navigation. Keep comparison concurrency at two or less.
Use synthetic Playwright routes with all external traffic blocked. Verify role
changes, stale data, loading, failures, keyboard access, both themes and narrow
screens. Record commands and gaps in docs. See docs/migration.md.
