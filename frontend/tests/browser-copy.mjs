import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, snapshot, checkLayout } from './fixtures.mjs'

setupBrowser()

const button = (root, name) => root.getByRole('button', { name, exact: true })
const exact = (root, text) => root.getByText(text, { exact: true })

test('The short drag hint still allows Ctrl-drop to retain existing groups', async t => {
  const state = snapshot(['on', 'stale'])
  state.config.groups.push({ id: 101, name: 'Branch', parent: 0, limits: null })
  state.config.nextId++
  const { page } = await fixture(t, { state, respond({ path, req }) {
    if (path !== '/api/config') return
    const config = req.postDataJSON()
    state.config = { ...config, revision: config.revision + 1 }
    return { json: state.config }
  } })
  const groups = page.getByRole('region', { name: 'Device groups' })
  const target = groups.getByRole('button', { name: /^Branch/ })
  const source = page.getByRole('article').first()
  const dataTransfer = await page.evaluateHandle(() => new DataTransfer())
  await source.dispatchEvent('dragstart', { dataTransfer })
  await target.dispatchEvent('dragover', { dataTransfer, ctrlKey: true })
  const hint = exact(groups, 'Drag to move.')
  await hint.waitFor()
  assert.doesNotMatch(await groups.innerText(), /Ctrl|membership/i)
  await target.dispatchEvent('drop', { dataTransfer, ctrlKey: true })
  await source.dispatchEvent('dragend', { dataTransfer })
  await page.getByRole('status').filter({ hasText: 'Device groups saved' }).waitFor()
  assert.deepEqual(state.config.devices[0].groups, [100, 101])
  await hint.waitFor({ state: 'hidden' })
})

test('Coverage help is keyboard accessible from a narrow stale card without opening the device', async t => {
  const { page } = await fixture(t, { state: snapshot(['stale']), width: 320, height: 740 })
  const card = page.getByRole('article')
  const help = button(card, 'Coverage unknown')
  const tip = page.getByRole('tooltip')
  await exact(card, 'Coverage unknown').waitFor()
  await help.click()
  await page.mouse.move(1, 1)
  await tip.getByText(/share of scheduled checks ran/i).waitFor()
  assert.match(await tip.innerText(), /mean the device was offline/i)
  assert.doesNotMatch(page.url(), /devices\/1/)
  await checkLayout(page, 'coverage-help')
  await page.keyboard.press('Escape')
  await tip.waitFor({ state: 'hidden' })
  const graph = page.getByRole('article').locator('svg.inv-spark')
  await graph.evaluate(node => node.scrollIntoView({ block: 'center' }))
  const { x, y, width, height } = await graph.boundingBox()
  await page.mouse.click(x + width / 2, y + height / 2)
  await page.waitForURL('**/#/devices/1')
})

test('Hovering a tile metric exposes its own precise value instead of the latest ping', async t => {
  const state = snapshot(['on'])
  Object.assign(state.stats[1], { min: 8.123456, avg: 10.123456, max: 18.123456, jitter: 1.123456 })
  const { page } = await fixture(t, { state })
  const tile = page.getByRole('article')
  for (const [label, value] of [['Min', 8.123456], ['Avg', 10.123456], ['Max', 18.123456], ['Jitter', 1.123456], ['Loss', null]]) {
    const number = tile.getByText(new RegExp('^' + label)).locator('b')
    const { x, y, width, height } = await number.boundingBox()
    const point = { x: x + width / 2, y: y + height / 2 }
    await page.mouse.move(point.x, point.y)
    const title = await page.evaluate(({ x, y }) =>
      document.elementFromPoint(x, y)?.closest('[title]')?.title, point)
    if (value == null) assert.notEqual(title, '12.25 ms')
    else assert.equal(title, value + ' ms', label)
  }
})

test('Statistics keep key caveats visible and disclose definitions and live diagnostics', async t => {
  const state = snapshot(['on'])
  const now = state.serverTime
  state.stats[1].unverified = 1
  state.stats[1].thresholds = [{ first: now, at: now * 1000, revision: 7,
    limits: { warn: 50, critical: 120 }, basis: 'Historical', source: 'Synthetic Lab' }]
  state.stats[1].tracking = { due: now - 4, started: now - 3, completed: now - 2, saved: now - 3, delayMs: 48, skipped: 3 }
  const { page } = await fixture(t, { state, hash: '#/devices/1?tab=stats', width: 360, height: 740 })
  await page.getByText(/^Stats updated .*Local time/).waitFor()
  assert.ok(await page.getByText(/Only network failures count as packet loss/).isHidden())
  await page.getByText(/Older limits are unverified/).waitFor()
  const definitions = button(page, 'How metrics are calculated')
  const tip = page.getByRole('tooltip')
  const live = exact(page, 'Live check details')
  const delay = exact(page, 'Start delay')
  assert.ok(await delay.isHidden())
  await definitions.hover()
  const explanation = await tip.innerText()
  assert.match(explanation, /Only network failures count as packet loss/)
  assert.match(explanation, /replies/i)
  assert.match(explanation, /paus/i)
  assert.match(explanation, /estimated no-reply time/i)
  await page.mouse.move(1, 1)
  await tip.waitFor({ state: 'hidden' })
  await button(page, 'Threshold history').click()
  await tip.waitFor()
  assert.match(await tip.innerText(), /Synthetic Lab/)
  assert.match(await tip.innerText(), /50.*120/s)
  await page.keyboard.press('Escape')
  await tip.waitFor({ state: 'hidden' })
  await live.press('Space')
  await delay.waitFor()
  await exact(page, '48 ms').waitFor()
  await exact(page, 'Skipped since activation').waitFor()
  await checkLayout(page, 'stats-disclosures')
})

test('History shows outcomes, unverified flags and exact reading IDs before opening thresholds', async t => {
  const state = snapshot(['on'])
  const now = state.serverTime
  const { page } = await fixture(t, { state, hash: '#/devices/1?tab=history', respond({ path }) {
    if (path === '/api/history-limit') return { json: { through: 'fixed', from: now - 60, to: now } }
    if (path !== '/api/history') return
    return { json: [
      [now, 12, '', '9007199254741191', '.456', 'Success',
        { basis: 'Historical', source: 'Synthetic Lab', limits: { warn: 50, critical: 120 } }],
      [now - 5, 16, '', '9007199254741190', '.123', 'Success',
        { basis: 'Historical', source: 'Legacy', limits: null }],
    ] }
  } })
  const rows = page.getByRole('region', { name: 'Ping history results' }).locator('tbody tr')
  await page.getByText(/Newest first.*Fixed view/).waitFor()
  await exact(rows.first(), 'Success').waitFor()
  await exact(rows.last(), 'Unverified').waitFor()
  assert.match(await rows.first().innerText(), /\.456.*9007199254741191/)
  assert.doesNotMatch(await rows.first().innerText(), /Synthetic Lab|Historical/)
  const details = button(rows.first(), 'Threshold details')
  await button(rows.first(), 'View graph').press('Shift+Tab')
  assert.ok(await details.evaluate(el => el === document.activeElement))
  const tip = page.getByRole('tooltip')
  await tip.waitFor()
  assert.match(await tip.innerText(), /Synthetic Lab/)
  assert.match(await tip.innerText(), /50.*120/s)
  assert.match(await tip.innerText(), /Historical/)
  await page.keyboard.press('Escape')
  await tip.waitFor({ state: 'hidden' })
  assert.ok(await details.evaluate(el => el === document.activeElement))
  await page.getByRole('combobox', { name: 'Filter pings' }).selectOption('Above threshold')
  await page.getByRole('spinbutton', { name: 'Over (ms)' }).fill('125')
  await page.getByText(/Showing readings over 100 ms.*Type 0 or more and press Enter/).waitFor()
})

test('Graph errors retain the device and retry, and comparisons identify interval starts', async t => {
  let failed = false
  const { page } = await fixture(t, { hash: '#/devices/1', respond({ path }) {
    if (path === '/api/series' && !failed) {
      failed = true
      return { json: { m: { bins: [] } } }
    }
  } })
  const error = page.getByRole('alert').filter({ hasText: /Device 1.*unexpected number of points/ })
  await button(error, 'Retry').click()
  await page.getByText(/^Status updated /).waitFor()
  await page.getByText(/^Graph updated .*Local time/).waitFor()
  await button(page, 'Compare').click()
  const dialog = page.getByRole('dialog', { name: 'Compare devices' })
  const other = dialog.getByRole('checkbox', { name: /Device 2/ })
  await other.check()
  await button(dialog, 'Clear comparisons').click()
  assert.ok(!await other.isChecked())
  await other.check()
  await button(dialog, 'Compare').click()
  await page.getByRole('img', { name: /Latency in milliseconds for Device 1, Device 2/ }).hover()
  await page.getByRole('tooltip').getByText(/^Interval start/).waitFor()
})

test('Outage timeline keeps its gap and width caveats visible beside the graph action', async t => {
  const { page } = await fixture(t, { hash: '#/outages', respond({ path, query }) {
    if (path !== '/api/events') return
    const row = { id: 1, key: 7, a: +query.to - 15, z: +query.to - 10, why: 'TimedOut', lost: 1, durationMs: 5000 }
    return { json: { from: +query.from, to: +query.to, items: [row], total: 1, truncated: false } }
  } })
  await button(page, 'View graph').waitFor()
  await button(page, 'Timeline').click()
  await page.getByText(/Select a bar to view its graph.*Blank areas may include missing data.*Short outages appear wider/).waitFor()
  await page.getByRole('button', { name: /Device 1.*TimedOut/ }).press('Enter')
  await page.getByRole('img', { name: /Latency in milliseconds for Device 1/ }).waitFor()
})
