# PingDesk web client

See [migration and acceptance](docs/migration.md) and [local guidance](AGENTS.md).
The React dashboard shipped in v1.4.0 and is now on main. Standard .NET builds
and `Build.ps1` embed the checked-in React bundle at [src/index.html](../src/index.html). No Node or pnpm step is
needed to build or run the application. Use the tools below when changing the UI.

## Build and test

From this directory use Node 24 and pnpm 11.25.0 on Windows or Linux.

```sh
pnpm install --frozen-lockfile
pnpm audit
pnpm licenses list
pnpm build
pnpm test
```

The tests intercept requests and use synthetic accounts and devices. Windows
defaults to installed Edge. On Linux install the matching Chromium with
`pnpm exec playwright install chromium` if needed. Set `BROWSER_CHANNEL` to
choose a supported installed browser channel. Rebuild after changing source.
`pnpm dev` serves UI assets on loopback, with no proxy to a live server.
API workflows require fixtures or an approved disposable environment.

## Delivery and recovery

The build type-checks the React client, compiles with Vite and writes a
single `dist/index.html`. It rejects unexpected chunks, missing license
text and unreviewed runtime license identifiers. View the bundled notices
in the HTML source under `third-party-notices`. Runtime dependencies use
MIT and ISC, including the Feather attribution inside Lucide's notice.
Development packages also use BSD-3-Clause, Apache-2.0 and MPL-2.0.
Recheck all notices, lockfile changes and audit results on updates.

After verifying a frontend change in the dedicated `development-ui` checkout,
run `pnpm embed` from this directory. The embed and candidate packaging scripts
intentionally require that branch. Coordinate source changes with the lead;
base new UI work on the latest reviewed stable source so backend and frontend
changes are not lost. The embed script refuses local edits to the embedded page.
Run
`node scripts/baseline.mjs --candidate` and commit the generated
`../src/index.html` with its sources. The server substitutes `__PINGDESK_VERSION__`
at startup. No Node runtime, web server or asset directory is added to either
package. The existing build manifest fingerprints the embedded HTML.

The **Verify changes** workflow runs the locked frontend install,
type-check/build, exact bundled HTML check and API/browser fixtures on Windows
and Ubuntu. Run `node scripts/verify-embedded.mjs` after building a committed
candidate to check the bundle locally.

Follow the [development guide](../docs/development.md) from the repository root on
each platform. Run the unchanged storage checks and verify the corresponding
Windows x64 ZIP and Linux x64 tarball with the loopback smoke and export
tests. Check sign-in, hash navigation after refresh and downloads against the
packaged app. Cross-building does not verify native execution. Reserve service
and rollback tests for approved disposable machines.

### Recover the original dashboard

[recovery/index.html](recovery/index.html) is the original dashboard from
`ed90803:src/index.html`. It is outside the server project. In a clean,
disposable checkout of this backend revision, run these commands from the repository root.

```powershell
Copy-Item -LiteralPath frontend/recovery/index.html -Destination src/index.html
./Build.ps1
```

The legacy `qa/dashboard.cjs` browser checks target that original page.
Use `pnpm test` for React. To return the disposable checkout to the committed
React UI, run `git restore --source=HEAD --worktree -- src/index.html`
and rebuild. Neither operation requires a database change.

## Reviewing a new bundle before embedding it

Run `pnpm exec playwright install firefox webkit` to add the other test engines.
Set `BROWSER_ENGINE` to `firefox` or `webkit` and repeat `pnpm test` for each.
The default is `chromium`. The installed channel applies only to Chromium.
Use the same `PLAYWRIGHT_BROWSERS_PATH` for installation and tests if overridden.

After building the frontend, run the following at the repository root in
PowerShell 7.4+ with the normal packaging prerequisites.

```powershell
node frontend/scripts/baseline.mjs
./frontend/scripts/package-candidate.ps1
```

The script copies tracked packaging and server inputs to a fresh ignored
`work/ui-*/` directory, substitutes the candidate HTML there, invokes the
original Build.ps1 and checks the HTML hash in each manifest. The default
builds both archives. Use `-Target win-x64` or `-Target linux-x64` for one.
This leaves the recovery page and existing distribution directories intact.

On the matching host run `python qa/smoke.py <archive>` and
`python qa/export_timezones.py <published-executable>` with the repository
test dependencies. On Windows run
`node frontend/scripts/loopback.mjs <published-executable>` for a browser
check against an isolated local instance. Use only the disposable build.
See [verification results and remaining checks](docs/verification.md).
