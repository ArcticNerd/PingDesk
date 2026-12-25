import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, snapshot, checkLayout, checkAccessibility } from './fixtures.mjs'

setupBrowser()

const button = (scope, name) => scope.getByRole('button', { name, exact: true })
const footer = page => page.locator('footer')
const filters = page => footer(page).getByRole('group', { name: 'Filter by status' })
const trigger = page => button(footer(page), 'All')
const menu = page => footer(page).getByRole('group', { name: 'All statuses' })
const choice = (scope, label, count) => scope.getByRole('button', { name: new RegExp('^' + label + ' *' + count + '$') })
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
  const groups = page.getByRole('navigation').getByRole('region', { name: 'Device groups' })
  await groups.getByRole('button', { name: /^Lab/ }).click()
  await heading(page, /Lab.*4 of 8/).waitFor()
  await page.getByRole('searchbox').fill('device1.invalid')
  await heading(page, /Lab.*1 of 8/).waitFor()

  await button(page, 'Reset dashboard view').click()
  await page.getByRole('navigation').getByRole('link', { name: 'Devices' }).click()
  await page.getByRole('table').waitFor()
  assert.equal(await groups.count(), 0)
  await button(page, 'Groups').waitFor()
  await heading(page, /All devices.*8 of 8/).waitFor()
  assert.equal(await page.getByRole('heading', { name: /All devices/ }).count(), 1)
  await page.getByRole('link', { name: 'Device 1', exact: true }).click()
  await heading(page, /^Devices$/).waitFor()
  assert.equal(await button(page, 'Reset dashboard view').count(), 0)
  assert.equal(await button(header, 'Add devices').count(), 0)
  assert.ok(requests.every(r => r.method === 'GET'))
})

async function openStatuses(page) {
  await trigger(page).press('Enter')
  await menu(page).waitFor()
  assert.equal(await trigger(page).getAttribute('aria-expanded'), 'true')
}

async function checkNames(page, shown, toggle = false) {
  await openStatuses(page)
  const option = button(menu(page), shown ? 'Hide status names' : 'Show status names')
  assert.equal(await option.getAttribute('aria-pressed'), String(shown))
  await option.press(toggle ? 'Space' : 'Escape')
  await menu(page).waitFor({ state: 'hidden' })
  assert.equal(await trigger(page).getAttribute('aria-expanded'), 'false')
  assert.ok(await trigger(page).evaluate(node => node === document.activeElement))
}

test('Phone footer offers nonzero filters, a complete keyboard menu and optional names', async t => {
  const { page, requests } = await fixture(t, { width: 320, height: 640, scheme: 'dark' })
  const quick = filters(page)
  await quick.waitFor()
  assert.equal(await quick.getByRole('button').count(), 8)
  const names = ['Online', 'Warning', 'Critical', 'Offline', 'Upstream', 'Check error', 'Stale', 'Paused']
  for (const name of names) {
    const filter = choice(quick, name, 1)
    assert.ok(await filter.getByText('1', { exact: true }).isVisible(), name)
    assert.ok((await filter.getByText(name, { exact: true }).boundingBox())?.width <= 1, name)
    assert.ok(await filter.locator('svg').isVisible(), name)
  }
  await checkLayout(page, 'compact-status-phone')
  await openStatuses(page)
  await page.keyboard.press('Tab')
  assert.ok(await choice(menu(page), 'All devices', 8).evaluate(node => node === document.activeElement))
  for (const name of names) {
    assert.ok(await choice(menu(page), name === 'Upstream' ? 'Upstream failure' : name, 1).isVisible(), name)
  }
  await choice(menu(page), 'Pending', 0).waitFor()
  await checkLayout(page, 'all-statuses-phone')
  await checkAccessibility(page)
  await page.keyboard.press('Escape')
  assert.ok(await trigger(page).evaluate(node => node === document.activeElement))
  await openStatuses(page)
  await page.getByRole('searchbox').click()
  await menu(page).waitFor({ state: 'hidden' })

  const offline = choice(quick, 'Offline', 1)
  await offline.press('Enter')
  await heading(page, /All devices.*1 of 8/).waitFor()
  assert.equal(await page.getByRole('article').count(), 1)
  await page.getByRole('link', { name: /Device 2/ }).waitFor()
  await checkNames(page, false, true)
  assert.ok((await offline.getByText('Offline', { exact: true }).boundingBox()).width > 1)
  assert.equal(await offline.getAttribute('aria-pressed'), 'true')
  await checkLayout(page, 'expanded-status-phone')
  await checkAccessibility(page)
  await offline.click()
  await heading(page, /All devices.*8 of 8/).waitFor()
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('A status falling to zero stays selected in All until cleared without losing the group or search', async t => {
  const { page, requests, state } = await fixture(t, { hash: '#/devices' })
  await button(page, 'Groups').click()
  await page.getByRole('region', { name: 'Device groups' }).getByRole('button', { name: /^Lab/ }).click()
  await heading(page, /Lab.*4 of 8/).waitFor()
  assert.equal(await filters(page).getByRole('button').count(), 4)
  await page.getByRole('searchbox').fill('device1.invalid')
  await openStatuses(page)
  await choice(menu(page), 'All devices', 4).waitFor()
  await choice(menu(page), 'Online', 1).press('Enter')
  await menu(page).waitFor({ state: 'hidden' })
  assert.equal(await choice(filters(page), 'Online', 1).getAttribute('aria-pressed'), 'true')

  state.stats[1] = snapshot(['off']).stats[1]
  await button(page, 'Refresh status').click()
  await heading(page, /Lab.*0 of 8/).waitFor()
  await page.getByText('No matching devices').waitFor()
  assert.equal(await filters(page).getByRole('button', { name: /Online/ }).count(), 0)
  await choice(filters(page), 'Offline', 1).waitFor()
  await openStatuses(page)
  assert.equal(await choice(menu(page), 'Online', 0).getAttribute('aria-pressed'), 'true')
  await choice(menu(page), 'All devices', 4).click()
  await menu(page).waitFor({ state: 'hidden' })
  await heading(page, /Lab.*1 of 8/).waitFor()
  assert.equal(await page.getByRole('searchbox').inputValue(), 'device1.invalid')
  await page.getByRole('link', { name: 'Device 1', exact: true }).waitFor()
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('Status names persist per account across reloads and fresh browser sessions', async t => {
  const { page, requests } = await fixture(t)
  await checkNames(page, false, true)
  await checkLayout(page, 'expanded-status-desktop')
  await page.reload()
  await checkNames(page, true)

  // Transfer durable browser storage only. Session storage and app memory do not follow.
  const profile = await page.context().storageState()
  const viewer = { ...snapshot(), user: 'reader', role: 'Viewer' }
  const next = await fixture(t, { state: viewer })
  await next.page.context().setStorageState(profile)
  await next.page.reload()
  await heading(next.page, /All devices.*8 of 8/).waitFor()
  await checkNames(next.page, false)
  assert.equal(await next.page.getByLabel('New targets').count(), 0)
  assert.equal(await button(next.page, 'Add devices').count(), 0)
  assert.equal(await button(next.page, 'Pause all').count(), 0)

  viewer.user = 'tester'
  await next.page.reload()
  await checkNames(next.page, true, true)
  await next.page.reload()
  await checkNames(next.page, false)
  assert.ok([...requests, ...next.requests].every(r => r.method === 'GET'))
})

test('Dashboard, group and Devices headings align with Settings at each breakpoint', async t => {
  const { page } = await fixture(t, { hash: '#/settings' })
  const nav = name => page.getByRole('navigation').getByRole('link', { name, exact: true })
  async function positions(name) {
    const title = heading(page, name)
    await title.waitFor()
    const result = []
    for (const width of [320, 768, 940, 941, 1024, 1366]) {
      await page.setViewportSize({ width, height: 850 })
      result.push((await title.boundingBox()).x)
    }
    return result
  }
  const expected = await positions(/^Settings$/)
  await nav('Dashboard').click()
  assert.deepEqual(await positions(/All devices.*8 of 8/), expected)
  await page.getByRole('region', { name: 'Device groups' }).getByRole('button', { name: /^Lab/ }).click()
  assert.deepEqual(await positions(/Lab.*4 of 8/), expected)
  await nav('Devices').click()
  await page.getByRole('table').waitFor()
  assert.deepEqual(await positions(/All devices.*8 of 8/), expected)
})

test('Footer countdown uses the server default through faster device polls and manual refresh', async t => {
  const state = snapshot()
  state.config.devices[0].interval = 1
  const { page, requests } = await fixture(t, { state, clock: true, hash: '#/settings' })
  const timer = footer(page).getByRole('timer')
  const reads = () => requests.filter(r => r.path === '/api/state').length
  async function oneRead(action) {
    const count = reads()
    await Promise.all([page.waitForEvent('requestfinished', r => r.url().endsWith('/api/state')), action()])
    await page.clock.runFor(50)
    assert.equal(reads(), count + 1)
  }
  async function remaining(seconds) {
    await timer.waitFor()
    assert.equal(await timer.innerText(), String(seconds))
    assert.match(await timer.getAttribute('aria-label'), new RegExp(seconds + ' seconds? remaining'))
  }

  await heading(page, /^Settings$/).waitFor()
  await page.clock.pauseAt(new Date(await page.evaluate(() => Date.now()) + 100))
  await page.getByRole('navigation').getByRole('link', { name: 'Dashboard' }).click()
  await remaining(5)
  const manual = () => button(page, 'Refresh status').click()
  for (const seconds of [4, 3, 2, 1, 5]) {
    await oneRead(() => page.clock.runFor(1000))
    await remaining(seconds)
    if (seconds === 3) {
      await oneRead(manual)
      await remaining(3)
    }
  }

  state.config.devices[0].interval = 0
  state.config.limits = { interval: 17 }
  state.config.revision++
  await oneRead(manual)
  await footer(page).getByText('17 s default interval', { exact: true }).waitFor()
  await remaining(17)
  const count = reads()
  await page.clock.runFor(3000)
  await remaining(14)
  assert.equal(reads(), count, 'Countdown ticks must not request data')
  assert.ok(requests.every(r => r.method === 'GET'))
})

async function checkBottomBar(page, interval) {
  const reset = button(page, 'Reset dashboard view')
  const policy = footer(page).getByText(interval + ' s default interval', { exact: true })
  const timer = footer(page).getByRole('timer')
  assert.doesNotMatch(await footer(page).innerText(), /retain|retention/i)
  await policy.waitFor()
  const height = page.viewportSize().height
  const boxes = await Promise.all([reset.boundingBox(), policy.boundingBox(), timer.boundingBox(), trigger(page).boundingBox(), filters(page).boundingBox()])
  for (const box of boxes) {
    assert.ok(box && box.y >= height - 120 && box.y + box.height <= height + 1,
      'Bottom bar must stay inside the viewport at ' + height + 'px, got ' + JSON.stringify(box))
  }
  return (await footer(page).boundingBox()).y
}

async function scrollInventory(page, fraction) {
  const offset = await page.evaluate(async fraction => {
    window.scrollTo(0, (document.documentElement.scrollHeight - innerHeight) * fraction)
    await new Promise(requestAnimationFrame)
    return scrollY
  }, fraction)
  assert.ok(offset > 0, 'Fixture must scroll past the first devices')
}

async function checkPinned(page) {
  const header = await page.getByRole('banner').boundingBox()
  const tools = await page.locator('.inv-tools').boundingBox()
  assert.ok(Math.abs(header.y) <= 1, 'Header moved off screen to ' + header.y)
  assert.ok(Math.abs(tools.y - header.height - 8) <= 1, 'Toolbar must remain 8px below header')
  return tools.y + tools.height
}

for (const [route, hash] of [['Dashboard', '#/'], ['Devices', '#/devices']]) {
  test(route + ' keeps the header and toolbar reachable while scrolling and resizing', async t => {
    const { page, requests } = await fixture(t, { hash, state: snapshot(Array(48).fill('on')) })
    const header = page.getByRole('banner')
    const select = button(page, 'Select')
    const last = page.locator('[data-device="48"]')
    await last.waitFor()
    const first = await page.locator('.inv-grid, .inv-table').boundingBox()
    const top = await checkPinned(page)
    assert.ok(Math.abs(first.y - top - 8) <= 1, 'Expected 8px above the inventory')
    const height = (await header.boundingBox()).height
    await scrollInventory(page, 0.5)
    await checkPinned(page)
    await select.click()
    await scrollInventory(page, 0.75)
    const toolsBottom = await checkPinned(page)
    const selection = await page.locator('.inv-selection').boundingBox()
    assert.ok(Math.abs(selection.y - toolsBottom - 8) <= 1, 'Selection must stay below the toolbar')
    await button(page, 'Select filtered').click()
    await page.getByText('48 selected', { exact: true }).waitFor()
    await button(page, 'Done').press('Escape')

    // At this width the quick-add form moves to its own row.
    await page.setViewportSize({ width: 1024, height: 850 })
    await scrollInventory(page, 0.5)
    assert.ok((await header.boundingBox()).height > height)
    await checkPinned(page)
    await scrollInventory(page, 1)
    const toolbarBottom = await checkPinned(page)
    const box = await last.boundingBox()
    assert.ok(box.y >= toolbarBottom && box.y + box.height <= (await footer(page).boundingBox()).y)
    await checkLayout(page, route + '-wrapped-header')

    // On short screens the controls can scroll away to make room for the list.
    await page.setViewportSize({ width: 320, height: 420 })
    await button(page, 'Favourite Device 48').click({ trial: true })
    await select.click()
    await button(page, 'Select filtered').click()
    await page.getByText('48 selected', { exact: true }).waitFor()
    await button(page, 'Done').click()
    await button(header, 'Refresh status').click({ trial: true })
    await checkLayout(page, route + '-short-screen')
    assert.ok(requests.every(r => r.method === 'GET'))
  })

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
      await choice(filters(page), 'Online', 32).waitFor()
      assert.equal(await filters(page).getByRole('button').count(), 1)
      await checkLayout(page, route + '-long-' + width)
      await checkBottomBar(page, 5)
      const last = page.locator('[data-device="32"]')
      await last.evaluate(node => node.scrollIntoView({ block: 'end' }))
      const barTop = await checkBottomBar(page, 5)
      const box = await last.boundingBox()
      assert.ok(box.y >= 0 && box.y + box.height <= barTop, 'Last device must clear the bottom bar')

      state.config = { ...state.config, revision: 8, limits: { interval: 17 }, keep: 45 }
      await button(header, 'Refresh status').click()
      await page.getByRole('searchbox').fill('device1.invalid')
      await heading(page, /All devices.*1 of 32/).waitFor()
      await checkBottomBar(page, 17)
      await checkLayout(page, route + '-short-' + width)
      await button(page, 'Reset dashboard view').press('Enter')
      await heading(page, /All devices.*32 of 32/).waitFor()
      assert.equal(await page.getByRole('searchbox').inputValue(), '')
      assert.ok(requests.every(r => r.method === 'GET'))
    })
  }
}

function saveInventory({ path, req, state }) {
  if (path !== '/api/config') return
  const config = req.postDataJSON()
  state.config = { ...config, revision: config.revision + 1 }
  return { json: state.config }
}

async function checkSaveNotice(page, text) {
  const notice = page.getByRole('status').filter({ hasText: text })
  await button(notice, 'Dismiss').waitFor()
  const box = await notice.boundingBox()
  const bar = await footer(page).boundingBox()
  const gap = bar.y - box.y - box.height
  assert.ok(gap >= -1 && gap <= 32, 'Notice must sit immediately above the footer, gap: ' + gap)
  assert.ok(box.x >= 0 && box.x + box.width <= page.viewportSize().width, 'Notice must fit the viewport')
  return notice
}

for (const width of [1366, 360]) {
  test('Custom order saved floats above the footer and restarts its timer at ' + width + 'px', async t => {
    const { page } = await fixture(t, { width, height: 740, clock: true, respond: saveInventory })
    if (width === 360) await page.emulateMedia({ reducedMotion: 'reduce' })
    await button(page, 'Select').click()
    await page.getByRole('checkbox', { name: 'Select Device 1', exact: true }).click()
    const move = page.getByRole('combobox', { name: 'Move to position' })
    const first = page.locator('[data-device]').first()
    await page.clock.pauseAt(new Date(await page.evaluate(() => Date.now()) + 1000))
    const top = (await first.boundingBox()).y
    await move.selectOption('1')
    const notice = await checkSaveNotice(page, 'Custom order saved')
    // The mock clock controls removal, while CSS animations run on the browser's timeline.
    const fade = await notice.evaluate(el => {
      const style = getComputedStyle(el)
      return [style.animationDelay, style.animationDuration]
    })
    assert.deepEqual(fade, ['3s', width === 360 ? '0s' : '0.2s'])
    assert.equal(await first.getAttribute('data-device'), '2')
    assert.equal((await first.boundingBox()).y, top, 'Saving must not push cards down')

    await page.clock.runFor(2000)
    await move.selectOption('0')
    await first.and(page.locator('[data-device="1"]')).waitFor()
    await notice.waitFor()
    await page.clock.runFor(2950)
    assert.ok(await notice.isVisible(), 'The latest save needs its own three seconds')
    await page.clock.runFor(350)
    await notice.waitFor({ state: 'detached' })
    assert.equal((await first.boundingBox()).y, top)
  })
}

test('Device groups saved floats above the footer and can be dismissed immediately', async t => {
  const { page, state } = await fixture(t, { respond: saveInventory, clock: true })
  const group = page.getByRole('region', { name: 'Device groups' }).getByRole('button', { name: /^Lab/ })
  await group.waitFor()
  await page.clock.pauseAt(new Date(await page.evaluate(() => Date.now()) + 1000))
  await page.locator('[data-device="2"]').dragTo(group, { sourcePosition: { x: 8, y: 8 } })
  const notice = await checkSaveNotice(page, 'Device groups saved')
  assert.deepEqual(state.config.devices[1].groups, [100])
  await button(notice, 'Dismiss').click()
  await notice.waitFor({ state: 'detached' })
})
