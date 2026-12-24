import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, checkAccessibility, checkLayout, snapshot } from './fixtures.mjs'

setupBrowser()
const nav = (page, name) => page.getByRole('navigation').getByRole('link', { name, exact: true })
const button = (page, name) => page.getByRole('button', { name })
const current = (page, name) => nav(page, name).and(page.locator('[aria-current="page"]')).waitFor()
const theme = page => page.getByRole('main').evaluate(node => getComputedStyle(node).color)

test('Desktop routes survive reload and browser history under the embedded host policy', async t => {
  const { page } = await fixture(t)
  await current(page, 'Dashboard')
  await checkLayout(page, 'desktop-dashboard')
  await checkAccessibility(page)
  for (const name of ['Devices', 'Outages', 'Reports', 'Settings', 'System']) {
    const item = nav(page, name)
    await item.focus()
    await page.keyboard.press('Enter')
    await current(page, name)
    assert.equal(new URL(page.url()).hash, '#/' + name.toLowerCase())
    await checkLayout(page, 'desktop-' + name.toLowerCase())
  }
  await page.reload()
  await current(page, 'System')
  await page.goBack()
  await current(page, 'Settings')
})

test('Navigation retains accessible names when collapsed and the color scheme survives reload', async t => {
  const { page } = await fixture(t)
  await current(page, 'Dashboard')
  const before = await theme(page)
  await button(page, /theme|dark mode|light mode/i).click()
  const after = await theme(page)
  assert.notEqual(after, before)
  await checkLayout(page, 'desktop-switched')
  await checkAccessibility(page)
  await button(page, /collapse/i).first().click()
  await button(page, /expand/i).first().waitFor()
  await nav(page, 'Devices').click()
  await current(page, 'Devices')
  await checkLayout(page, 'collapsed-devices')
  await page.reload()
  await current(page, 'Devices')
  assert.equal(await theme(page), after)
})

test('Small-screen navigation closes on Escape and on selection', async t => {
  const { page } = await fixture(t, { width: 360, height: 740, scheme: 'dark' })
  const menu = button(page, /menu|open navigation|open sidebar/i)
  await menu.waitFor()
  await checkLayout(page, 'mobile-dashboard')
  await checkAccessibility(page)
  await menu.press('Enter')
  await nav(page, 'Devices').waitFor()
  await checkLayout(page, 'mobile-menu')
  await page.keyboard.press('Escape')
  await nav(page, 'Devices').waitFor({ state: 'hidden' })
  assert.ok(await menu.evaluate(n => n === document.activeElement))
  await menu.click()
  await nav(page, 'Devices').click()
  await page.waitForURL('**/#/devices')
  await nav(page, 'Devices').waitFor({ state: 'hidden' })
  await page.getByRole('banner').getByRole('heading', { level: 1, name: /All devices.*8 of 8/ }).waitFor()
  await checkLayout(page, 'mobile-devices')
  await checkAccessibility(page)
})

for (const role of ['Viewer', 'Operator']) {
  test(role + ' cannot access admin functions by navigating directly', async t => {
    const { page, requests } = await fixture(t, { state: { ...snapshot(), role }, hash: '#/system' })
    await nav(page, 'Dashboard').waitFor()
    assert.equal(await nav(page, 'System').count(), 0)
    await nav(page, 'Settings').click()
    await current(page, 'Settings')
    assert.equal(await button(page, /user accounts|manage users|server health/i).count(), 0)
    assert.ok(!requests.some(r => ['/api/health', '/api/users'].includes(r.path)))
  })
}

test('Pending polls coalesce manual refresh, then a role change clears privileged views', async t => {
  const waiting = Promise.withResolvers()
  let reads = 0
  const { page, state } = await fixture(t, { clock: true, async respond({ path }) {
    if (path === '/api/state' && ++reads === 2) {
      await waiting.promise
    }
  } })
  await current(page, 'Dashboard')
  await nav(page, 'Settings').click()
  await current(page, 'Settings')
  const refresh = button(page, 'Refresh status')
  t.after(() => waiting.resolve())
  await Promise.all([page.waitForRequest('**/api/state'), refresh.click()])
  await page.clock.runFor(12000)
  await refresh.click()
  assert.equal(reads, 2)
  state.user = 'reader'
  state.role = 'Viewer'
  waiting.resolve()
  await page.getByText('reader', { exact: true }).first().waitFor()
  assert.equal(await nav(page, 'System').count(), 0)
  assert.equal(await page.getByText('tester', { exact: true }).count(), 0)
  assert.equal(reads, 3)
})

test('An unavailable dashboard reports the failure and retries only a read', async t => {
  let attempts = 0
  const { page, requests } = await fixture(t, { clock: true, respond({ path }) {
    if (path === '/api/state' && ++attempts === 1) return { status: 503, json: { error: 'Server busy' } }
  } })
  await page.getByRole('alert').filter({ hasText: 'Server busy' }).waitFor()
  await button(page, 'Retry').click()
  await current(page, 'Dashboard')
  assert.equal(attempts, 2)
  assert.ok(requests.every(r => r.method === 'GET'))
})
