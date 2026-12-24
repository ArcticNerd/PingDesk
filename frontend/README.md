# PingDesk web client

See [migration and acceptance](docs/migration.md) and [local guidance](AGENTS.md).
The packaged app continues to embed `../src/index.html` until explicit approval.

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

After independent acceptance and product-owner approval, `pnpm embed`
rebuilds and copies the file to the existing HTML resource on development-ui.
It refuses local edits to that resource. Review the diff and keep the prior
Git revision for recovery. The server substitutes `__PINGDESK_VERSION__`
at startup. No Node runtime, web server or asset directory is added to either
package. The existing build manifest fingerprints the embedded HTML.

Follow [Development](../README.md#development) from the repository root on
each platform. Run the unchanged storage checks and verify the corresponding
Windows x64 ZIP and Linux x64 tarball with the loopback smoke and export
tests. Check sign-in, hash navigation after refresh and downloads against the
packaged app. Cross-building does not verify native execution. Reserve service
and rollback tests for approved disposable machines. For recovery rebuild
with the saved HTML from the same backend revision and repeat these checks.

## Reproducing the review build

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
