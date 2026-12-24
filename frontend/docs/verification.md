# Candidate verification

Windows x64, PowerShell 7, Node 24.24.0, pnpm 11.25.0, .NET SDK 10.0.405,
Python 3.12.16 and installed Edge 159. Browser tests route all requests to
synthetic fixtures and use the server CSP. No service installs or WSL tests.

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

