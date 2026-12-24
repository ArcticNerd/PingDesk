import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, snapshot, checkLayout, checkAccessibility } from './fixtures.mjs'

setupBrowser()

const button = (scope, name) => scope.getByRole('button', { name, exact: true })
const filters = page => page.getByRole('group', { name: 'Filter by status' })
const heading = (page, name) => page.getByRole('banner').getByRole('heading', { level: 1, name })

test('Dashboard header combines the current group, visible count and quick actions', async t => {
  const { page, requests } = await fixture(t)
  const header = page.getByRole('banner')
  await filters(page).waitFor()
  await heading(page, /All devices.*8 of 8/).waitFor()
  assert.equal(await page.getByRole('heading', { level: 1 }).count(), 1)
  assert.equal(await page.getByRole('heading', { name: /All devices/ }).count(), 1)
  await checkLayout(page, 'dashboard-header')
  await header.getByRole('textbox', { name: 'New targets' }).fill('synthetic.invalid')
  await button(header, 'Add devices').press('Enter')
  await page.getByRole('dialog', { name: 'Add device' }).waitFor()
  await page.keyboard.press('Escape')
  await button(header, 'Pause all').press('Enter')
  await page.getByRole('dialog', { name: 'Pause all devices?' }).waitFor()
  await page.keyboard.press('Escape')
  await button(page, 'Groups').click()
  await page.getByRole('region', { name: 'Device groups' }).getByRole('button', { name: /^Lab/ }).click()
  await heading(page, /Lab.*4 of 8/).waitFor()
  await page.getByRole('searchbox').fill('device1.invalid')
  await heading(page, /Lab.*1 of 8/).waitFor()

  await button(page, 'Reset dashboard view').click()
  await page.getByRole('navigation').getByRole('link', { name: 'Devices' }).click()
  await page.getByRole('table').waitFor()
  await heading(page, /All devices.*8 of 8/).waitFor()
  assert.equal(await page.getByRole('heading', { name: /All devices/ }).count(), 1)
  await page.getByRole('link', { name: 'Device 1', exact: true }).click()
  await heading(page, /^Devices$/).waitFor()
  assert.equal(await button(page, 'Reset dashboard view').count(), 0)
  assert.equal(await button(header, 'Add devices').count(), 0)
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('Compact status counts retain accessible names and keyboard filtering on a phone', async t => {
  const { page, requests } = await fixture(t, { width: 320, height: 640, scheme: 'dark' })
  await filters(page).waitFor()
  const show = button(page, 'Show status names')
  assert.equal(await show.getAttribute('aria-expanded'), 'false')
  const names = ['Online', 'Warning', 'Critical', 'Offline', 'Upstream', 'Check error', 'Stale', 'Paused', 'Pending']
  for (const name of names) {
    const count = name === 'Pending' ? '0' : '1'
    const filter = filters(page).getByRole('button', { name: new RegExp(name + '.*' + count) })
    assert.ok(await filter.getByText(count, { exact: true }).isVisible(), name)
    assert.ok((await filter.getByText(name, { exact: true }).boundingBox())?.width <= 1, name)
    assert.ok(await filter.locator('svg').isVisible(), name)
  }
  await checkLayout(page, 'compact-status-phone')
  const offline = filters(page).getByRole('button', { name: /Offline/ })
  await offline.press('Enter')
  await heading(page, /All devices.*1 of 8/).waitFor()
  assert.equal(await page.getByRole('article').count(), 1)
  await page.getByRole('link', { name: /Device 2/ }).waitFor()
  await show.press('Space')
  assert.equal(await button(page, 'Hide status names').getAttribute('aria-expanded'), 'true')
  assert.ok((await offline.getByText('Offline', { exact: true }).boundingBox()).width > 1)
  assert.equal(await offline.getAttribute('aria-pressed'), 'true')
  await checkLayout(page, 'expanded-status-phone')
  await checkAccessibility(page)
  await offline.click()
  await heading(page, /All devices.*8 of 8/).waitFor()
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('Status names persist per account across reloads and fresh browser sessions', async t => {
  const { page, requests } = await fixture(t)
  await button(page, 'Show status names').click()
  await button(page, 'Hide status names').waitFor()
  await checkLayout(page, 'expanded-status-desktop')
  await page.reload()
  await button(page, 'Hide status names').waitFor()

  // Transfer durable browser storage only. Session storage and app memory do not follow.
  const profile = await page.context().storageState()
  const viewer = { ...snapshot(), user: 'reader', role: 'Viewer' }
  const next = await fixture(t, { state: viewer })
  await next.page.context().setStorageState(profile)
  await next.page.reload()
  await heading(next.page, /All devices.*8 of 8/).waitFor()
  await button(next.page, 'Show status names').waitFor()
  assert.equal(await next.page.getByLabel('New targets').count(), 0)
  assert.equal(await button(next.page, 'Add devices').count(), 0)
  assert.equal(await button(next.page, 'Pause all').count(), 0)

  viewer.user = 'tester'
  await next.page.reload()
  await button(next.page, 'Hide status names').click()
  await button(next.page, 'Show status names').waitFor()
  await next.page.reload()
  await button(next.page, 'Show status names').waitFor()
  assert.ok([...requests, ...next.requests].every(r => r.method === 'GET'))
})

async function checkBottomBar(page, interval, days) {
  const reset = button(page, 'Reset dashboard view')
  const policy = page.getByText(interval + ' s default interval · ' + days + ' days retained', { exact: true })
  await policy.waitFor()
  const height = page.viewportSize().height
  const boxes = await Promise.all([reset.boundingBox(), policy.boundingBox()])
  for (const box of boxes) {
    assert.ok(box && box.y >= height - 120 && box.y + box.height <= height + 1,
      'Bottom bar must stay inside the viewport at ' + height + 'px, got ' + JSON.stringify(box))
  }
  return Math.min(...boxes.map(box => box.y))
}

for (const [route, hash] of [['Dashboard', '#/'], ['Devices', '#/devices']]) {
  test(route + ' selection shortcuts work without the inline hint', async t => {
    const { page, requests } = await fixture(t, { hash })
    await button(page, 'Select').press('Enter')
    await page.getByText('0 selected', { exact: true }).waitFor()
    assert.equal(await page.getByText(/Shift-click a range|Ctrl\+A selects filtered|Esc exits/).count(), 0)
    const select = n => page.getByRole('checkbox', { name: 'Select Device ' + n, exact: true })
    await select(1).click()
    await select(3).click({ modifiers: ['Shift'] })
    await page.getByText('3 selected', { exact: true }).waitFor()
    assert.ok(await select(2).isChecked())
    await button(page, 'Done').press('Control+a')
    await page.getByText('8 selected', { exact: true }).waitFor()
    await page.keyboard.press('Escape')
    await button(page, 'Select').waitFor()
    assert.equal(await select(1).count(), 0)
    assert.ok(requests.every(r => r.method === 'GET'))
  })

  for (const width of [320, 1366]) {
    test(route + ' bottom bar, dynamic policy and last device at ' + width + 'px', async t => {
      const { page, requests, state } = await fixture(t, {
        state: snapshot(Array(32).fill('on')), hash, width, height: width === 320 ? 640 : 850,
      })
      await heading(page, /All devices.*32 of 32/).waitFor()
      const header = page.getByRole('banner')
      await header.getByRole('textbox', { name: 'New targets' }).waitFor()
      await button(header, 'Add devices').waitFor()
      await button(header, 'Pause all').waitFor()
      await checkLayout(page, route + '-long-' + width)
      await checkBottomBar(page, 5, 30)
      const last = page.locator('[data-device="32"]')
      await last.evaluate(node => node.scrollIntoView({ block: 'end' }))
      const barTop = await checkBottomBar(page, 5, 30)
      const box = await last.boundingBox()
      assert.ok(box.y >= 0 && box.y + box.height <= barTop, 'Last device must clear the bottom bar')

      state.config = { ...state.config, revision: 8, limits: { interval: 17 }, keep: 45 }
      await button(header, 'Refresh status').click()
      await page.getByRole('searchbox').fill('device1.invalid')
      await heading(page, /All devices.*1 of 32/).waitFor()
      await checkBottomBar(page, 17, 45)
      await checkLayout(page, route + '-short-' + width)
      await button(page, 'Reset dashboard view').press('Enter')
      await heading(page, /All devices.*32 of 32/).waitFor()
      assert.equal(await page.getByRole('searchbox').inputValue(), '')
      assert.ok(requests.every(r => r.method === 'GET'))
    })
  }
}