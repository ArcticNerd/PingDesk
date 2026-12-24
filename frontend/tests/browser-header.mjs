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

  await page.getByRole('navigation').getByRole('link', { name: 'Devices' }).click()
  await heading(page, /^Devices$/).waitFor()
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