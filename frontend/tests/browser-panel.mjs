import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, snapshot, checkLayout } from './fixtures.mjs'

setupBrowser()

const button = (scope, name) => scope.getByRole('button', { name, exact: true })
const panel = page => page.getByRole('region', { name: 'Device details', exact: true })
const graph = (scope, id) => scope.getByRole('img', { name: new RegExp('Latency in milliseconds for Device ' + id + '\\b') })
const tile = (page, id) => page.getByRole('article').getByRole('link', { name: new RegExp('^Device ' + id + '\\b') })
const route = page => new URL(page.url()).hash

async function optedIn(t, options = {}) {
  const result = await fixture(t, { hash: '#/', ...options })
  await result.page.evaluate(() => localStorage.setItem('PingDesk.UI.tester', JSON.stringify({ devicePanel: true })))
  await result.page.reload()
  return result
}

test('The bottom panel is a per-user Dashboard preference, disabled by default', async t => {
  const state = { ...snapshot(), role: 'Viewer' }
  const { page, requests } = await fixture(t, { hash: '#/settings', state })
  const setting = page.getByRole('checkbox', { name: 'Open device details in a bottom panel' })
  assert.equal(await setting.isChecked(), false)
  await setting.check()
  await button(page, 'Save changes').click()
  await page.reload()
  assert.ok(await setting.isChecked())
  await page.getByRole('navigation').getByRole('link', { name: 'Dashboard' }).click()
  await tile(page, 1).press('Enter')
  await graph(panel(page), 1).waitFor()
  assert.equal(route(page), '#/')
  state.user = 'another-viewer'
  await page.reload()
  await tile(page, 1).click()
  await graph(page, 1).waitFor()
  assert.equal(route(page), '#/devices/1')
  assert.equal(await panel(page).count(), 0)
  assert.ok(requests.every(r => r.method === 'GET'))
})

for (const view of ['Dashboard tiles', 'Dashboard table', 'Devices']) {
  test(view + ' — keep the filtered list available while switching devices and closing details', async t => {
    const hash = view === 'Devices' ? '#/devices' : '#/'
    const state = snapshot(Array(8).fill('on'))
    state.config.devices[0].ip = 'other.example'
    const { page, requests } = await optedIn(t, { state, hash })
    if (view === 'Dashboard table') await button(page, 'Table view').click()
    if (view === 'Devices') await button(page, 'Groups').click()
    await page.getByRole('region', { name: 'Device groups' }).getByRole('button', { name: /^Lab/ }).click()
    const search = page.getByRole('searchbox', { name: 'Filter devices' })
    await search.fill('invalid')
    const heading = page.getByRole('heading', { level: 1, name: /Lab.*3 of 8/ })
    await heading.waitFor()
    const link = id => view === 'Dashboard tiles' ? tile(page, id)
      : page.getByRole('table').getByRole('link', { name: 'Device ' + id, exact: true })
    const details = panel(page)
    assert.equal(await link(3).getAttribute('href'), '#/devices/3')
    await link(3).click()
    await graph(details, 3).waitFor()
    assert.equal(route(page), hash)
    assert.ok((await link(5).boundingBox()).y < (await details.boundingBox()).y)
    await link(5).click()
    await graph(details, 5).waitFor()
    assert.equal(await details.count(), 1)
    assert.equal(await graph(details, 3).count(), 0)
    assert.ok(await heading.isVisible())
    await checkLayout(page, 'bottom-panel-' + view.replaceAll(' ', '-'))
    if (view === 'Dashboard tiles') await button(details, 'Close details').click()
    else await page.keyboard.press('Escape')
    await details.waitFor({ state: 'hidden' })
    assert.ok(await link(5).evaluate(el => el === document.activeElement))
    assert.equal(route(page), hash)
    assert.ok(await heading.isVisible())
    assert.equal(await search.inputValue(), 'invalid')
    assert.ok(requests.every(r => r.method === 'GET'))
  })
}

for (const [width, height, id] of [[1366, 850, 5], [1024, 768, 4], [768, 640, 1], [621, 540, 1]]) {
  test('Opening details at ' + width + 'px keeps the selected tile name above the panel', async t => {
    const { page } = await optedIn(t, { width, height, state: snapshot(Array(8).fill('on')) })
    const link = tile(page, id)
    await link.click()
    await graph(panel(page), id).waitFor()
    assert.equal(await link.getAttribute('aria-current'), 'true')
    const name = link.getByText('Device ' + id, { exact: true })
    // A visible DOM element can still be covered by the sticky header or panel.
    assert.ok(await name.evaluate(el => {
      const box = el.getBoundingClientRect()
      const hit = document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2)
      return hit?.closest('a') === el.closest('a')
    }), 'The selected tile title must be reachable without manually scrolling')
    await checkLayout(page, 'selected-panel-' + width)
  })
}

test('Panel height survives keyboard and drag resizing, reopen, reload and temporary clamping per user', async t => {
  const { page, requests, state } = await optedIn(t)
  const details = panel(page)
  await tile(page, 1).press('Enter')
  await graph(details, 1).waitFor()
  const grip = page.getByRole('separator', { name: 'Resize device panel' })
  const height = async () => (await details.boundingBox()).height
  async function openAt(expected) {
    await tile(page, 1).press('Enter')
    await grip.waitFor()
    assert.equal(await height(), expected)
  }
  const start = await height()
  await grip.press('ArrowUp')
  const afterKey = await height()
  assert.ok(afterKey > start)
  await button(details, 'Close details').click()
  await openAt(afterKey)
  await page.reload()
  await openAt(afterKey)

  const box = await grip.boundingBox()
  const x = box.x + box.width / 2, y = box.y + box.height / 2
  await page.mouse.move(x, y)
  await page.mouse.down()
  await page.mouse.move(x, y - 50, { steps: 4 })
  await page.mouse.up()
  // WebKit can deliver pointerup before React commits the final pointermove.
  await grip.and(page.locator('[aria-valuenow="' + (afterKey + 50) + '"]')).waitFor()
  const resized = await height()
  assert.ok(Math.abs(resized - afterKey - 50) <= 1)
  await button(details, 'Maximize panel').click()
  await button(details, 'Restore panel').waitFor()
  const full = await details.boundingBox()
  const footer = await page.locator('footer').boundingBox()
  assert.ok(full.height > resized)
  assert.ok(Math.abs(full.y) <= 1, 'Maximized panel must reach the viewport top')
  assert.ok(full.y + full.height <= footer.y + 1, 'Footer must not cover maximized details')
  await button(details, 'Restore panel').click()
  await grip.waitFor()
  assert.ok(Math.abs(await height() - resized) <= 1)
  await page.keyboard.press('Escape')
  await details.waitFor({ state: 'hidden' })
  assert.ok(await tile(page, 1).evaluate(el => el === document.activeElement))
  await openAt(resized)
  await page.reload()
  await openAt(resized)

  // Shrinking the window must not overwrite the height chosen on the larger screen.
  await page.setViewportSize({ width: 1366, height: 540 })
  await page.waitForFunction(size =>
    Number(document.querySelector('[role="separator"]')?.getAttribute('aria-valuemax')) < size, resized)
  const clamped = Number(await grip.getAttribute('aria-valuemax'))
  assert.equal(await height(), clamped)
  await page.reload()
  await openAt(clamped)
  await page.setViewportSize({ width: 1366, height: 850 })
  await grip.and(page.locator('[aria-valuenow="' + resized + '"]')).waitFor()
  assert.equal(await height(), resized)

  await page.evaluate(() => localStorage.setItem('PingDesk.UI.second', JSON.stringify({ devicePanel: true })))
  state.user = 'second'
  await page.reload()
  await openAt(start)
  state.user = 'tester'
  await page.reload()
  await openAt(resized)
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('The panel supports graph retry, modal Escape and the live device tabs without leaving the list', async t => {
  let first = true
  const { page, requests } = await optedIn(t, { respond({ path, state }) {
    const now = state.serverTime
    if (path === '/api/series' && first) {
      first = false
      return { status: 503, json: { error: 'Synthetic series unavailable' } }
    }
    if (path === '/api/history-limit') return { json: { through: 'fixed', from: now - 60, to: now } }
    if (path === '/api/history') return { json: [
      [now, 12.25, '', '901', '.123', 'Success', { basis: 'Historical', source: 'Lab', limits: { warn: 50, critical: 120 } }],
    ] }
  } })
  const details = panel(page)
  await tile(page, 1).click()
  await details.getByRole('alert').filter({ hasText: 'Synthetic series unavailable' }).waitFor()
  await button(details, 'Retry').click()
  await graph(details, 1).waitFor()
  await button(details, 'Compare').click()
  const dialog = page.getByRole('dialog', { name: 'Compare devices' })
  await dialog.waitFor()
  await page.keyboard.press('Escape')
  await dialog.waitFor({ state: 'hidden' })
  await button(details, 'Ping history').click()
  await details.getByText(/\.123.*901/).waitFor()
  await button(details, 'Outages').click()
  await details.getByText('No outages in this period.').waitFor()
  await button(details, 'Statistics').click()
  await details.getByRole('heading', { name: 'Availability' }).waitFor()
  await button(details, 'Graph').press('Enter')
  await graph(details, 1).waitFor()
  assert.equal(route(page), '#/')
  assert.ok(await tile(page, 1).isVisible())
  assert.ok(requests.every(r => r.method === 'GET'))
})

for (const [width, height] of [[620, 740], [360, 740], [1366, 539]]) {
  test('Panel preference keeps full-page navigation at ' + width + 'x' + height, async t => {
    const { page } = await optedIn(t, { width, height })
    await tile(page, 1).click()
    await graph(page, 1).waitFor()
    assert.equal(route(page), '#/devices/1')
    assert.equal(await panel(page).count(), 0)
    await checkLayout(page, 'device-panel-fallback-' + width)
  })
}

test('A direct device URL still opens the requested full-page tab', async t => {
  const hash = '#/devices/2?tab=stats'
  const { page } = await optedIn(t, { hash })
  await page.getByRole('heading', { name: 'Availability' }).waitFor()
  assert.equal(route(page), hash)
  assert.equal(await panel(page).count(), 0)
  await page.getByRole('main').getByRole('link', { name: 'All devices' }).waitFor()
})
