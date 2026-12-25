import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, snapshot } from './fixtures.mjs'

setupBrowser()

const back = (page, name) => page.getByRole('main').getByRole('link', { name, exact: true })

for (const view of ['Dashboard tiles', 'Dashboard table', 'Devices', 'Phone tiles']) {
  test(view + ' — return to the filtered list at the same scroll position', async t => {
    const devices = view === 'Devices', phone = view === 'Phone tiles'
    const hash = devices ? '#/devices' : '#/'
    const state = snapshot(Array(48).fill('on'))
    state.config.devices[0].ip = 'other.example'
    const { page, requests } = await fixture(t, { state, hash, width: phone ? 360 : 1366, height: 740 })
    if (view === 'Dashboard table') await page.getByRole('button', { name: 'Table view' }).click()
    if (devices || phone) await page.getByRole('button', { name: 'Groups', exact: true }).click()
    await page.getByRole('region', { name: 'Device groups' }).getByRole('button', { name: /^Lab/ }).click()
    const search = page.getByRole('searchbox')
    await search.fill('invalid')
    const heading = page.getByRole('heading', { level: 1, name: /Lab.*23 of 48/ })
    await heading.waitFor()
    const device = page.getByRole(view.endsWith('tiles') ? 'article' : 'table')
      .getByRole('link', { name: /^Device 41\b/ })
    await device.evaluate(el => el.scrollIntoView({ block: 'center' }))
    const y = await page.evaluate(() => scrollY)
    assert.ok(y > 100, 'Device must be below the initial viewport')
    await device.click()
    const arrow = back(page, devices ? 'All devices' : 'Dashboard')
    await arrow.waitFor()
    assert.equal(new URL(page.url()).hash, '#/devices/41')
    await page.waitForFunction(() => scrollY === 0)

    async function checkReturn() {
      await heading.waitFor()
      assert.equal(new URL(page.url()).hash, hash)
      assert.equal(await search.inputValue(), 'invalid')
      await device.waitFor()
      await page.waitForFunction(top => Math.abs(scrollY - top) <= 2, y)
    }
    if (view === 'Dashboard tiles') {
      await page.goBack()
      await checkReturn()
      await page.goForward()
      await arrow.waitFor()
    }
    await arrow.click()
    await checkReturn()
    assert.ok(requests.every(r => r.method === 'GET'))
  })
}

test('A device opened through the History picker returns to the Dashboard', async t => {
  const { page, requests } = await fixture(t)
  const search = page.getByRole('searchbox')
  await search.fill('device3.invalid')
  await page.getByRole('button', { name: 'History', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: 'Device history' })
  await dialog.getByRole('combobox', { name: 'View' }).selectOption('graph')
  await dialog.getByRole('button', { name: 'View history' }).click()
  const arrow = back(page, 'Dashboard')
  await arrow.waitFor()
  assert.match(new URL(page.url()).hash, /^#\/devices\/3\?tab=graph&/)
  await arrow.press('Enter')
  await page.getByRole('heading', { level: 1, name: /All devices.*1 of 8/ }).waitFor()
  assert.equal(await search.inputValue(), 'device3.invalid')
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('An untrusted return URL on a direct device link falls back to Devices', async t => {
  const { page, requests } = await fixture(t, { hash: '#/devices/1?returnTo=https%3A%2F%2Fexternal.invalid%2F' })
  const arrow = back(page, 'All devices')
  await arrow.waitFor()
  assert.equal(await arrow.getAttribute('href'), '#/devices')
  await arrow.press('Enter')
  await page.getByRole('table').waitFor()
  assert.equal(new URL(page.url()).hash, '#/devices')
  assert.ok(requests.every(r => r.method === 'GET'))
})
