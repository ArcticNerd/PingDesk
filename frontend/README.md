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
