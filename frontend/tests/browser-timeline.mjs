import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, snapshot, checkLayout, checkAccessibility } from './fixtures.mjs'

setupBrowser()

// In Halifax this second follows 01:59:59 ADT with 01:00:00 AST.
const fold = Date.UTC(2026, 10, 1, 5) / 1000
const now = fold + 7200
const fixed = '#/devices/1?from=' + (fold - 299) + '&to=' + fold
const button = (root, name) => root.getByRole('button', { name, exact: true })
const chart = page => page.getByRole('img', { name: /Latency in milliseconds/ })
const cursor = page => page.getByRole('slider', { name: 'Timeline cursor' })
const reads = (requests, path = '/api/series') => requests.filter(r => r.path === path).map(r => r.query)
const bounds = query => [+query.from, +query.to]
const data = (count = 1) => ({ ...snapshot(Array(count).fill('on')), serverTime: now })

async function move(page, action) {
  const [response] = await Promise.all([page.waitForResponse('**/api/series?*'), action()])
  await chart(page).waitFor()
  const query = Object.fromEntries(new URL(response.url()).searchParams)
  assert.equal(await cursor(page).getAttribute('aria-valuenow'), query.to)
  return bounds(query)
}

test('Timeline seconds cross a repeated hour and all device views use the same UTC range', async t => {
  const { page, requests } = await fixture(t, {
    state: data(), hash: fixed, timezoneId: 'America/Halifax',
    respond({ path }) {
      if (path === '/api/history-limit') return { json: { through: 'timeline', from: fold - 3600, to: now } }
      if (path === '/api/history') return { json: [] }
    },
  })
  const slider = cursor(page)
  await chart(page).waitFor()
  assert.match(await slider.getAttribute('aria-valuetext'), /01:00:00.*UTC[-−]04:00/)
  const selected = [fold - 300, fold - 1]
  assert.deepEqual(await move(page, () => slider.press('ArrowLeft')), selected)
  assert.match(await slider.getAttribute('aria-valuetext'), /01:59:59.*UTC[-−]03:00/)
  await checkLayout(page, 'timeline-desktop')
  await checkAccessibility(page)

  await button(page, 'Ping history').click()
  await page.getByText('No matching pings in this period.').waitFor()
  assert.deepEqual(bounds(reads(requests, '/api/history').at(-1)), selected)
  await button(page, 'Outages').click()
  await page.getByText('No outages in this period.').waitFor()
  assert.deepEqual(bounds(reads(requests, '/api/events').at(-1)), selected)
  await button(page, 'Statistics').click()
  await page.getByRole('heading', { name: 'Availability' }).waitFor()
  const stats = reads(requests).at(-1)
  assert.equal(stats.stats, 'true')
  assert.deepEqual(bounds(stats), selected)
  // A recently displayed historical period can be restored from the local cache.
  await button(page, 'Graph').click()
  await chart(page).waitFor()
  assert.equal(+(await slider.getAttribute('aria-valuenow')), selected[1])
  await slider.press('ArrowRight')
  await chart(page).waitFor()
  assert.equal(+(await slider.getAttribute('aria-valuenow')), fold)
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('A historical cursor ignores monitoring polls until live following resumes', async t => {
  const { page, state, requests } = await fixture(t, { state: data(), hash: '#/devices/1', clock: true })
  await chart(page).waitFor()
  const selected = await move(page, () => cursor(page).press('ArrowLeft'))
  assert.deepEqual(selected, [now - 300, now - 1])
  const before = reads(requests).length
  state.serverTime += 15
  Object.assign(state.stats[1], { kind: 'off', why: 'TimedOut' })
  await page.clock.runFor(5500)
  await page.getByText('Offline · TimedOut').waitFor()
  assert.equal(reads(requests).length, before)
  assert.equal(+(await cursor(page).getAttribute('aria-valuenow')), now - 1)
  const live = page.getByRole('button', { name: /^(Go live|Live)$/i })
  const restored = await move(page, () => live.click())
  assert.equal(restored[1], state.serverTime)
  state.serverTime += 10
  const following = await move(page, () => page.clock.runFor(5500))
  assert.deepEqual(following, restored.map(second => second + 10))
})

test('Keyboard bursts coalesce and a retired read cannot replace the latest graph', async t => {
  const release = Promise.withResolvers()
  const arrived = Promise.withResolvers()
  const staleEnd = fold - 12
  const { page, requests } = await fixture(t, {
    state: data(), hash: fixed, clock: true,
    async respond({ path, query, state }) {
      if (path !== '/api/series' || +query.to !== staleEnd) return
      arrived.resolve()
      await release.promise
      const m = state.stats[1]
      return { json: { from: +query.from, to: staleEnd,
        m: { ...m, value: 999, bins: Array(+query.slots).fill(m.bins[0]) }, outageCount: 0, outages: [] } }
    },
  })
  t.after(() => release.resolve())
  await chart(page).waitFor()
  const slider = cursor(page)
  // Observe the transport's AbortSignal without changing the request or response.
  await page.evaluate(() => {
    const original = window.fetch
    window.fetch = (path, options) => {
      if (String(path).startsWith('/api/series?')) window.firstSignal ??= options.signal
      return original(path, options)
    }
  })
  await slider.focus()
  await page.clock.pauseAt(new Date(await page.evaluate(() => Date.now() + 1000)))
  for (let i = 0; i < 12; i++) await slider.press('ArrowLeft')
  assert.equal(+(await slider.getAttribute('aria-valuenow')), staleEnd)
  assert.equal(reads(requests).length, 1)
  await page.clock.runFor(500)
  await arrived.promise
  assert.equal(reads(requests).length, 2)
  await page.clock.resume()
  const latest = await move(page, () => slider.press('ArrowLeft'))
  assert.deepEqual(latest, [staleEnd - 300, staleEnd - 1])
  assert.ok(await page.evaluate(() => window.firstSignal.aborted))
  release.resolve()
  await page.clock.runFor(500)
  assert.equal(+(await slider.getAttribute('aria-valuenow')), staleEnd - 1)
  assert.equal(reads(requests).length, 3)
  const value = page.locator('dl div').filter({ hasText: 'Last in period' }).locator('dd')
  assert.equal(await value.textContent(), '12.25 ms')
})

test('Dragging and wheel panning retain the span, while zoom anchors the selected end', async t => {
  const { page, requests } = await fixture(t, { hash: '#/devices/1', state: data() })
  const slider = cursor(page)
  await chart(page).waitFor()
  await slider.scrollIntoViewIfNeeded()
  const { x, y, width, height } = await slider.boundingBox()
  const dragged = await move(page, async () => {
    await page.mouse.move(x + width * .9, y + height / 2)
    await page.mouse.down()
    await page.mouse.move(x + width * .45, y + height / 2, { steps: 8 })
    await page.mouse.up()
  })
  assert.ok(dragged[1] < now)
  assert.equal(dragged[1] - dragged[0], 299)
  await slider.hover()
  const earlier = await move(page, () => page.mouse.wheel(-120, 0))
  assert.ok(earlier[1] < dragged[1])
  assert.equal(earlier[1] - earlier[0], 299)
  const zoom = await move(page, () => button(page, 'Zoom in').click())
  assert.equal(zoom[1], earlier[1])
  assert.ok(zoom[0] > earlier[0])
  await button(page, 'Zoom out').click()
  await chart(page).waitFor()
  assert.equal(+(await slider.getAttribute('aria-valuenow')), earlier[1])
  const preset = await move(page, () => button(page, '1 h').click())
  assert.deepEqual(preset, [now - 3599, now])
  const home = await move(page, () => slider.press('Home'))
  assert.equal(home[0], now - 30 * 86400)
  const end = await move(page, () => slider.press('End'))
  assert.equal(end[1], now)
  assert.ok(reads(requests).every(r => +r.from <= +r.to && +r.to <= now && +r.slots <= 600))
})

test('Comparison panning reads every selected device in pairs with identical UTC bounds', async t => {
  const firstPair = Promise.withResolvers()
  const release = Promise.withResolvers()
  let gate = false, active = 0, peak = 0
  const { page, requests } = await fixture(t, {
    state: data(4), hash: fixed, width: 390, height: 790,
    async respond({ path }) {
      if (path !== '/api/series' || !gate) return
      peak = Math.max(peak, ++active)
      if (active === 2) firstPair.resolve()
      await release.promise
      active--
    },
  })
  t.after(() => release.resolve())
  await chart(page).waitFor()
  await button(page, 'Compare').click()
  const dialog = page.getByRole('dialog', { name: 'Compare devices' })
  for (const box of await dialog.getByRole('checkbox').all()) await box.check()
  await button(dialog, 'Compare').click()
  await page.getByText('Device 1 · Primary device').waitFor()
  const before = reads(requests).length
  gate = true
  await cursor(page).press('PageDown')
  await firstPair.promise
  assert.equal(reads(requests).length - before, 2)
  assert.equal(await chart(page).count(), 0)
  release.resolve()
  await chart(page).waitFor()
  const batch = reads(requests).slice(before)
  assert.equal(peak, 2)
  assert.deepEqual(batch.map(r => +r.id).sort(), [1, 2, 3, 4])
  for (const query of batch) assert.deepEqual(bounds(query), [fold - 599, fold - 300])
  assert.equal(+(await cursor(page).getAttribute('aria-valuenow')), fold - 300)
  await checkLayout(page, 'timeline-comparison')
  await checkAccessibility(page)
})

test('Timeline distinguishes failures, check errors, pauses and coverage gaps from outage and peak times', async t => {
  const { page } = await fixture(t, {
    hash: fixed, state: data(), width: 320, height: 640, scheme: 'dark',
    respond({ path, query, state }) {
      if (path !== '/api/series') return
      const from = +query.from, to = +query.to
      const bins = Array.from({ length: +query.slots }, () => ({
        n: 0, sum: 0, low: null, peak: null, ts: null, l: 0, p: 0, errors: 0,
      }))
      Object.assign(bins[0], { n: 2, sum: 54, peak: 42, low: 12, ts: from })
      Object.assign(bins[4], { errors: 1, ts: from + 20 })
      Object.assign(bins[10], { l: 1, ts: from + 50 })
      Object.assign(bins.at(-1), { p: 1, unknown: true, skipped: 2 })
      const m = { ...state.stats[1], bins, max: 42, maxAt: from + 4, avg: 27, min: 12,
        last: from + 50, why: 'TimedOut', value: null, lost: 1, loss: 100 / 3, success: 2,
        sent: 3, checkErrors: 1, unknown: true, skip: 2, scheduled: 6, downSecs: 10 }
      return { json: { from, to, m, outageCount: 1, longestMs: 10000, truncated: false,
        outages: [{ a: from + 50, end: from + 60, durationMs: 10000, uncertain: false }] } }
    },
  })
  const timeline = page.getByRole('region', { name: 'Timeline', exact: true })
  const recorded = page.getByRole('region', { name: 'Recorded status' })
  await recorded.waitFor()
  for (const name of ['Network failures', 'Check errors', 'Paused', 'Skipped', 'Unknown coverage']) {
    await timeline.getByText(name, { exact: true }).waitFor()
  }
  await timeline.getByText(/Outages.*1/).waitFor()
  await timeline.getByText(/Peak 42 ms.*01:55:05/).waitFor()
  assert.match(await recorded.innerText(), /No observation at selected second/)
  assert.doesNotMatch(await recorded.innerText(), /outage overlaps/i)
  assert.equal(await recorded.locator('time').first().getAttribute('datetime'), new Date(fold * 1000).toISOString())
  await cursor(page).focus()
  await timeline.getByText(/Bucket .*Paused.*Skipped 2.*Unknown coverage/).waitFor()
  await checkLayout(page, 'timeline-phone')
  await checkAccessibility(page)
})
