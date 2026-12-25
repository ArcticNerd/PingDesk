import { createServer } from 'node:http'
import { once } from 'node:events'
import { readFile } from 'node:fs/promises'
import { strict as assert } from 'node:assert'
import { after, before } from 'node:test'
import { chromium, firefox, webkit } from 'playwright'
import { AxeBuilder } from '@axe-core/playwright'

const project = await readFile(new URL('../../src/PingDesk.csproj', import.meta.url), 'utf8')
const version = project.match(/<Version>([^<]+)<\/Version>/)?.[1]
assert.ok(version, 'Missing server version')
let browser
const policy = "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'"

export function setupBrowser() {
  before(async () => {
    const channel = process.env.BROWSER_CHANNEL || (process.platform === 'win32' ? 'msedge' : undefined)
    const engine = process.env.BROWSER_ENGINE || 'chromium'
    const driver = {chromium, firefox, webkit}[engine]
    assert.ok(driver, 'Select chromium, firefox or webkit')
    browser = await driver.launch(driver === chromium ? { channel } : {})
  })
  after(async () => browser?.close())
}

export function snapshot(kinds = ['on', 'off', 'hold', 'error', 'stale', 'warn', 'critical', 'upstream']) {
  const now = Math.floor(Date.now() / 1000)
  const devices = kinds.map((kind, i) => ({
    id: i + 1, ip: 'device' + (i + 1) + '.invalid', name: 'Device ' + (i + 1),
    paused: kind === 'hold', groups: i % 2 ? [] : [100], parent: kind === 'upstream' ? 2 : 0,
    interval: 0, limits: null, info: null,
  }))
  const groups = [{ id: 100, name: 'Lab', parent: 0, limits: null }]
  const stats = kinds.map((kind, i) => {
    const sent = ['on', 'warn', 'critical', 'off', 'upstream'].includes(kind) ? 60 : 0
    const lost = ['off', 'upstream'].includes(kind) ? sent : 0
    const value = sent && !lost ? ({ warn: 105, critical: 350 }[kind] ?? 12.25) : null
    const checkErrors = kind === 'error' ? 5 : 0
    const unknown = kind === 'stale'
    const skip = unknown ? 2 : 0
    return [i + 1, {
      kind, value, min: value, max: value, avg: value, jitter: value == null ? null : 0,
      loss: sent ? 100 * lost / sent : null, lost, sent, success: sent - lost,
      upstream: kind === 'upstream' ? 'Device 2' : null,
      why: checkErrors ? 'DNS error' : lost ? 'TimedOut' : '',
      coverage: sent ? 100 : checkErrors ? 0 : null, unknown, skip, checkErrors,
      scheduled: sent + skip + checkErrors, collisions: 0, since: now - 300, last: sent || checkErrors ? now : 0,
      bins: Array.from({length: 60}, (_, j) => ({
        n: value == null ? 0 : 1, sum: value || 0, low: value, peak: value, l: lost ? 1 : 0,
        p: kind === 'hold' ? 1 : 0, errors: j < checkErrors ? 1 : 0, skipped: j < skip ? 1 : 0, unknown,
      })),
      high: 0, criticalCount: 0, unverified: 0, thresholds: [], adjustments: [], downSecs: lost * 5,
    }]
  })
  return {
    stats: Object.fromEntries(stats), serverTime: now, user: 'tester', role: 'Admin', error: '',
    config: { revision: 7, nextId: 101, devices, groups, interval: 5, keep: 30, limit: 100,
      limits: null, automaticBackups: true },
  }
}

// Every request, including the document, must be fulfilled locally by the fixture.
// Supplying CSP on the document exercises the packaged host's inline asset constraints.
export async function fixture(t, {
  state = snapshot(), width = 1366, height = 850, hash = '', logged = true, setup = false,
  scheme = 'light', downloadFile, session, respond, clock = false, timezoneId = 'America/Halifax',
} = {}) {
  let origin = 'http://dashboard.invalid'
  // Edge may bypass request interception for <a download>. In those tests,
  // bind an ephemeral loopback listener that serves exactly one synthetic file.
  if (downloadFile || session) {
    const listener = createServer((req,res) => {
      if (session && req.url === '/api/state' && req.method === 'GET') {
        session.cookie = req.headers.cookie
        res.writeHead(200, {'Content-Type':'application/json'})
        return res.end(JSON.stringify(state))
      }
      if (session && req.method === 'POST' && ['/api/login','/api/logout'].includes(req.url)) {
        req.resume()
        const value = req.url === '/api/login' ? 'mock' : '; Max-Age=0'
        res.writeHead(200, {'Set-Cookie':'testSession='+value+'; HttpOnly; SameSite=Strict; Path=/', 'Content-Type':'application/json'})
        return res.end('{"ok":true}')
      }
      if (req.method !== 'GET' || req.url !== downloadFile?.path) return res.writeHead(404).end()
      res.writeHead(200, { 'Content-Type': 'application/pdf',
        'Content-Disposition': 'attachment; filename=Fixture.pdf' })
      res.end(downloadFile.body)
    })
    listener.listen(0,'127.0.0.1')
    await once(listener,'listening')
    origin = 'http://127.0.0.1:' + listener.address().port
    t.after(() => {
      listener.close()
      listener.closeAllConnections()
    })
  }
  const body = (await readFile(new URL('../dist/index.html', import.meta.url), 'utf8'))
    .replaceAll('__PINGDESK_VERSION__', version)
  const context = await browser.newContext({
    viewport: { width, height }, colorScheme: scheme, timezoneId, serviceWorkers: 'block',
  })
  const page = await context.newPage()
  const errors = [], requests = []
  page.setDefaultTimeout(5000)
  if (clock) await page.clock.install()
  context.on('weberror', e => errors.push(e.error().message))
  page.on('console', e => {
    if (e.type() === 'error' && !e.text().startsWith('Failed to load resource')) errors.push(e.text())
  })
  t.after(async () => {
    await context.close()
    assert.deepEqual(errors, [])
  })
  await context.route('**/*', async route => {
    const req = route.request(), url = new URL(req.url())
    const path = url.pathname, method = req.method()
    if (url.origin !== origin) {
      errors.push('External request to ' + url.origin)
      return route.abort()
    }
    if (path === '/') return route.fulfill({
      contentType: 'text/html; charset=utf-8', body, headers: { 'Content-Security-Policy': policy },
    })
    if (path === '/favicon.ico') return route.fulfill({status: 204})
    if (method !== 'GET') {
      const headers = req.headers()
      if (method !== 'POST' || headers['x-pingdesk'] !== '1' ||
          !headers['content-type']?.startsWith('application/json')) errors.push('Unsafe request to ' + path)
    }
    const hit = { path, method, query: Object.fromEntries(url.searchParams), req, state }
    requests.push(hit)
    const reply = await respond?.(hit)
    if (session && (reply === 'session' || path === '/api/state')) return route.continue()
    if (reply === 'abort') return route.abort()
    if (reply) return route.fulfill(reply)
    if (method === 'GET') switch (path) {
      case '/api/who': return route.fulfill({ json: { logged, setup, local: false } })
      case '/api/state': return route.fulfill({ json: state })
      case '/api/series': {
        const { id, from, to, slots } = hit.query
        const metric = state.stats[id]
        const bins = Array.from({ length: +slots }, (_, i) => metric.bins[i % metric.bins.length])
        return route.fulfill({ json: { m: { ...metric, bins }, from: +from, to: +to, outageCount: 0,
          longestMs: null, estimated: false, truncated: false, outages: [] } })
      }
      case '/api/events': return route.fulfill({ json: {
        from: +hit.query.from, to: +hit.query.to, items: [], total: 0, truncated: false,
      } })
      case '/api/health':
        if (state.role !== 'Admin') break
        return route.fulfill({ json: {
          version, build: 'Synthetic build', schema: 122, size: 1048576, scheme: 'http',
          scheduler: { attempts: 10, completed: 9, persisted: 8, skipped: 0, cancelled: 0,
            discarded: 0, backlog: 1, stale: 0, collisionTracking: false },
          exports: { storageReady: true, graphicsReady: true }, automaticBackups: true,
          folder: 'test directory', last: state.serverTime,
        } })
      case '/api/users':
        if (state.role !== 'Admin') break
        return route.fulfill({ json: [{ name: state.user, role: state.role }] })
    }
    errors.push('Unexpected ' + method + ' ' + path)
    return route.fulfill({status: 403})
  })
  await page.goto(origin + '/' + hash)
  return { page, requests, state }
}

export async function checkLayout(page, name) {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)
  assert.ok(overflow <= 1, name + ' overflows by ' + overflow + 'px')
  if (process.env.PINGDESK_SCREENSHOTS === '1') {
    await page.screenshot({ path: 'test-results/' + name + '.png', animations: 'disabled' })
  }
}

export async function checkAccessibility(page) {
  const { violations } = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa']).analyze()
  assert.deepEqual(violations.map(v => ({
    id: v.id, count: v.nodes.length, examples: v.nodes.slice(0, 3).map(n => [n.target, n.failureSummary]),
  })), [])
}
