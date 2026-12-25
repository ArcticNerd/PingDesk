import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, checkLayout, snapshot } from './fixtures.mjs'

setupBrowser()

function tileState(phone) {
  const state = snapshot(['on', 'warn', 'hold', 'off', 'stale', 'upstream', 'error', 'critical'])
  if (phone) state.role = 'Viewer'
  const [, named, pending] = state.config.devices
  named.name = 'Branch-' + 'W'.repeat(80)
  pending.name = pending.ip = '192.0.2.33'
  pending.paused = false
  delete state.stats[3]
  const metric = state.stats[1]
  metric.bins.forEach((bin, i) => {
    bin.sum = bin.low = bin.peak = [8, 10, 17, 12.25][i % 4]
  })
  Object.assign(metric, { min: 8, avg: 11.8125, max: 17, jitter: 3.5 })
  return state
}

const text = (tile, name) => tile.getByText(name, { exact: true })
const button = (tile, name) => tile.getByRole('button', { name, exact: true })
const sameRow = (a, b) => a.x + a.width <= b.x && Math.max(a.y, b.y) < Math.min(a.y + a.height, b.y + b.height)

for (const [width, scheme] of [[1366, 'dark'], [320, 'light']]) {
  test('Dashboard tiles at ' + width + 'px in ' + scheme + ' mode', async t => {
    const phone = width === 320
    const state = tileState(phone)
    const { page, requests } = await fixture(t, {
      state, width, height: phone ? 740 : 850, scheme,
      respond: ({ path }) => path === '/api/activity' ? { json: [] } : undefined,
    })
    const tiles = page.getByRole('article')
    const tile = tiles.first()
    await text(tile, 'Online').waitFor()
    await checkLayout(page, 'dashboard-tiles-' + scheme)
    assert.equal(await page.locator('html').getAttribute('data-theme'), scheme)
    const latency = tile.locator('.inv-reading strong')
    assert.match(await latency.textContent(), /12\.25\s*ms/)
    const spark = tile.locator('svg.inv-spark')
    const [name, address, value, status, uptime, chart, min, avg, max, jitter, loss] = await Promise.all([
      text(tile, 'Device 1'), text(tile, 'device1.invalid'), latency, text(tile, 'Online'), text(tile, 'Up 5m'),
      spark, ...['Min', 'Avg', 'Max', 'Jitter', 'Loss'].map(label => tile.getByText(new RegExp('^' + label))),
    ].map(el => el.boundingBox()))
    assert.ok(name.y < address.y && address.y < value.y)
    assert.ok(sameRow(value, status) && value.height > status.height)
    assert.ok(value.y < uptime.y && uptime.y + uptime.height <= chart.y)
    assert.ok(await spark.locator('path').evaluateAll(paths =>
      paths.some(p => getComputedStyle(p).fill !== 'none' && p.getBBox().height > 0) &&
      paths.some(p => getComputedStyle(p).stroke !== 'none' && p.getBBox().width > 0)))
    assert.ok(chart.y + chart.height <= min.y && sameRow(min, avg) && sameRow(avg, max))
    assert.ok(jitter.y > max.y && sameRow(jitter, loss))

    const long = tiles.nth(1)
    const longName = state.config.devices[1].name
    const label = await text(long, longName).boundingBox()
    const star = await button(long, 'Favourite ' + longName).boundingBox()
    assert.ok(label.x + label.width <= star.x, 'Long names must stay clear of controls')
    assert.ok(await tiles.evaluateAll(cards => cards.every(c => c.scrollWidth <= c.clientWidth + 1)))
    const pending = tiles.nth(2)
    assert.equal(await text(pending, '192.0.2.33').count(), 1)
    assert.ok(await text(pending, 'Pending').isVisible())
    if (!phone) {
      for (const i of [2, 5]) {
        const pair = await Promise.all([tiles.nth(i), tiles.nth(i < 4 ? 0 : 4)].map(card =>
          card.locator('.inv-reading').boundingBox()))
        assert.ok(Math.abs(pair[0].y - pair[1].y) < 2, 'Different name and status lengths must not move latency')
      }
    }
    assert.match(await pending.locator('.inv-reading').innerText(), /—/)

    const favourite = button(tile, 'Favourite Device 1')
    await favourite.click()
    assert.equal(await favourite.getAttribute('aria-pressed'), 'true')
    await button(tile, (phone ? 'View' : 'Edit') + ' Device 1').press('Enter')
    await page.getByRole('dialog').waitFor()
    await page.keyboard.press('Escape')
    await tile.getByRole('link').click()
    await page.waitForURL('**/#/devices/1')
    await page.getByRole('main').getByRole('link', { name: 'Dashboard', exact: true }).click()
    await text(tile, 'Online').waitFor()
    assert.ok(requests.every(r => r.method === 'GET'))
  })
}

test('Tile trends separate interrupted readings and retain isolated peaks without inventing latency', async t => {
  const state = snapshot(['on'])
  const m = state.stats[1]
  const ok = m.bins[0]
  const empty = { ...ok, n: 0, sum: 0, peak: null, low: null }
  m.bins = [ok, ok, { ...empty, l: 1 }, ok, { ...ok, skipped: 1 }, ok,
    { ...empty, p: 1 }, ok, { ...empty, errors: 1 }, ok, { ...empty, unknown: true }, ok, ok]
  const { page } = await fixture(t, {state})
  const spark = page.getByRole('article').locator('.inv-spark')
  const trace = await spark.locator('path[fill="none"]').getAttribute('d')
  // Only the first and last pairs should connect. A mixed bucket stands alone.
  assert.equal(trace.match(/L/g)?.length, 2)
  assert.equal(trace.match(/M/g)?.length, 7)
  assert.equal(await spark.locator('path[data-kind="off"]').count(), 1)
  assert.equal(await spark.locator('path[data-kind="error"]').count(), 1)
  assert.equal(await spark.locator('path[data-kind="hold"]').count(), 1)
})
