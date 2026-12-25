import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, checkAccessibility, checkLayout, snapshot } from './fixtures.mjs'

setupBrowser()

const groupPanel = scope => scope.getByRole('region', { name: 'Device groups' })
const sidebar = page => groupPanel(page.getByRole('navigation'))
const deviceRows = page => page.getByRole('table').locator('tbody tr')
const button = (page, name) => page.getByRole('button', { name, exact: true })

test('The device table distinguishes local errors, stale coverage, skipped checks, pauses and loss', async t => {
  const state = snapshot()
  state.role = 'Viewer'
  const { page, requests } = await fixture(t, { hash: '#/devices', state })
  const rows = deviceRows(page)
  await rows.first().waitFor()
  assert.equal(await rows.count(), 8)
  for (const [name, status, loss, coverage, skipped, errors] of [
    ['Device 1', 'Online', '0%', '100%', '0', '0'],
    ['Device 2', 'Offline', '100%', '100%', '0', '0'],
    ['Device 3', 'Paused', '—', '—', '0', '0'],
    ['Device 4', 'Check error', '—', '0%', '0', '5'],
    ['Device 5', 'Stale', '—', 'Unknown', '2', '0'],
    ['Device 8', 'Upstream failure', '100%', '100%', '0', '0'],
  ]) {
    const cells = await rows.filter({ hasText: name }).locator('td').allTextContents()
    assert.ok(cells[1].startsWith(status), name + ' ' + cells[1])
    assert.deepEqual(cells.slice(3, 7), [loss, coverage, skipped, errors])
  }
  await checkLayout(page, 'viewer-devices')
  await checkAccessibility(page)
  await button(page, 'Loss').click()
  assert.match(await rows.first().innerText(), /Device 2/)
  await button(page, 'Loss').click()
  assert.match(await rows.first().innerText(), /Device 1/)
  await page.getByRole('searchbox').fill('device4.invalid')
  assert.equal(await rows.count(), 1)
  assert.match(await rows.first().innerText(), /DNS error/)
  await button(page, 'Clear filters').click()
  await page.getByRole('group', {name: 'Filter by status'}).getByRole('button', {name: /Check error/}).click()
  assert.equal(await rows.count(), 1)
  assert.match(await rows.first().innerText(), /DNS error/)
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('Unavailable live state masks both good and bad readings until refresh succeeds', async t => {
  const state = snapshot(['on', 'off', 'hold', 'upstream'])
  let unavailable = false
  const { page } = await fixture(t, { state, respond({path}) {
    if (unavailable && path === '/api/state') return {status:503, json:{error:'Server busy'}}
  }})
  const tiles = page.getByRole('article')
  const counts = page.getByRole('group', { name:'Filter by status' })
  const offline = sidebar(page).getByText('1 offline').first()
  await tiles.first().getByText('Online', {exact:true}).waitFor()
  await offline.waitFor()
  unavailable = true
  await button(page,'Refresh status').click()
  await page.getByRole('alert').filter({hasText:'Server busy'}).waitFor()
  assert.equal(await tiles.getByText('Stale', {exact:true}).count(), 3)
  assert.equal(await tiles.getByText('Paused', {exact:true}).count(), 1)
  assert.doesNotMatch((await tiles.allInnerTexts()).join(' '), /12\.25 ms|Via Device|TimedOut|Online|Offline|Up 5m|Down 5m/)
  assert.equal(await offline.count(), 0)
  await counts.getByRole('button', {name:/Stale.*3/}).waitFor()
  await button(page,'Table view').click()
  const cells = deviceRows(page).first().locator('td')
  await cells.nth(1).getByText('Stale', {exact:true}).waitFor()
  assert.equal(await cells.nth(2).textContent(), '—')
  assert.equal(await cells.nth(3).textContent(), '0%')
  assert.equal(await cells.nth(4).textContent(), 'Unknown')
  unavailable = false
  state.error = 'Storage error'
  await button(page,'Retry').click()
  await page.getByRole('alert').filter({hasText:'Storage error'}).waitFor()
  assert.match(await cells.nth(1).innerText(), /Stale/)
  state.error = ''
  await button(page,'Retry').click()
  await cells.nth(1).getByText('Online', {exact:true}).waitFor()
  assert.equal(await cells.nth(2).textContent(), '12.25 ms')
  assert.equal(await cells.nth(4).textContent(), '100%')
  await offline.waitFor()
})

test('Tiles, table and detail use the server anchors for live uptime and downtime', async t => {
  const state = snapshot(['on', 'warn', 'critical', 'off', 'upstream', 'error', 'stale', 'hold', 'hold', 'on', 'on'])
  const { serverTime: now, stats } = state
  Object.assign(stats[1], { since: now - 600, last: now, value: null, why: 'TimedOut', miss: 1, lost: 1, loss: 100 / 60 })
  Object.assign(stats[4], { since: now - 120 })
  Object.assign(stats[5], { since: now - 60, upstream: 'Device 4' })
  Object.assign(stats[8], { coverage: 100 })
  state.config.devices[8].paused = false
  Object.assign(stats[10], { since: now + 60 })
  Object.assign(stats[11], { since: 0 })
  const { page } = await fixture(t, { state })
  const tile = id => page.getByRole('article').filter({ has: page.getByText('Device ' + id, { exact: true }) })
  for (const [id, timing] of [
    [1, /Last ping lost · Up 10m/], [2, /Up 5m/], [3, /Up 5m/],
    [4, /Down 2m/], [5, /Via Device 4 · Down 1m/], [10, /^Up$/],
  ]) {
    await tile(id).getByText(timing).waitFor()
  }
  for (const id of [6, 7, 8, 9, 11]) {
    assert.doesNotMatch(await tile(id).innerText(), /\b(?:Up|Down)\s+\d|Last ping lost/)
  }
  await button(page, 'Table view').click()
  const row = id => deviceRows(page).filter({ has: page.getByRole('link', { name: 'Device ' + id, exact: true }) })
  const cells = id => row(id).locator('td')
  await cells(1).nth(1).getByText(/Last ping lost · Up 10m/).waitFor()
  assert.equal(await cells(1).nth(3).textContent(), '1.67%')
  assert.equal(await cells(8).nth(4).textContent(), '100%')
  await cells(9).nth(1).getByText('Pending', { exact: true }).waitFor()
  await row(1).getByRole('link').click()
  await page.getByText('Last ping lost · Up 10m', { exact: true }).waitFor()
  Object.assign(stats[1], { kind: 'off', since: now, last: now + 60, miss: 3 })
  state.serverTime = now + 60
  await button(page, 'Refresh status').click()
  await page.getByText('Down 1m', { exact: true }).waitFor()
  Object.assign(stats[1], { kind: 'on', since: now + 61, last: now + 61, value: 2, miss: 0, why: '' })
  state.serverTime = now + 61
  await button(page, 'Refresh status').click()
  await page.getByText('Up 0s', { exact: true }).waitFor()
})

test('Subgroup membership, local favourites and dashboard filters remain usable', async t => {
  const state = snapshot()
  state.config.groups.push({id: 101, parent: 100, name: 'Studio', limits: null})
  state.config.devices[0].groups = [101]
  const { page, requests } = await fixture(t, {state})
  await button(page, 'Favourite Device 1').click()
  await page.reload()
  const groups = sidebar(page)
  await groups.getByRole('button', { name: /^Favourites.*1$/ }).click()
  assert.equal(await page.getByRole('article').count(), 1)
  await groups.getByRole('button', { name: /^Lab.*4$/ }).press('Enter')
  assert.equal(await page.getByRole('article').count(), 4)
  await button(groups, 'Collapse Lab').press('Space')
  const studio = groups.getByRole('button', { name: /^Studio.*1$/ })
  await studio.waitFor({ state: 'hidden' })
  await button(groups, 'Expand Lab').press('Space')
  await studio.press('Enter')
  await page.getByRole('heading', { level: 1, name: /Studio.*1 of 8/ }).waitFor()
  assert.equal(await studio.getAttribute('aria-pressed'), 'true')
  const statuses = page.getByRole('group', { name: 'Filter by status' })
  assert.equal(await statuses.getByRole('button').count(), 1)
  await statuses.getByRole('button', { name: /Online.*1/ }).waitFor()
  assert.equal(await page.getByRole('article').count(), 1)
  await page.getByRole('link', {name:/Device 1/}).waitFor()
  await button(page, 'Table view').click()
  await deviceRows(page).first().waitFor()
  assert.equal(await deviceRows(page).count(), 1)
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('Dashboard places group actions between Dashboard and Devices in the navigation', async t => {
  const state = snapshot()
  state.role = 'Operator'
  const parentName = 'Lab' + 'W'.repeat(93)
  state.config.groups[0].name = parentName
  const longName = 'Studio' + 'W'.repeat(90)
  state.config.groups.push({ id: 101, name: longName, parent: 100, limits: null })
  state.config.devices[1].groups = [101]
  const { page, requests } = await fixture(t, { state, width: 1024, scheme: 'dark' })
  const nav = page.getByRole('navigation')
  const groups = sidebar(page)
  await groups.waitFor()
  const top = await nav.getByRole('link', { name: 'Dashboard' }).boundingBox()
  const panel = await groups.boundingBox()
  const next = await nav.getByRole('link', { name: 'Devices' }).boundingBox()
  assert.ok(top.y + top.height <= panel.y && panel.y + panel.height <= next.y)
  assert.equal(await button(page, 'Groups').count(), 0)
  assert.equal(await groupPanel(page).count(), 1)
  assert.ok(await nav.evaluate(el => el.scrollWidth <= el.clientWidth + 1))
  for (const [name, total] of [[parentName, 5], [longName, 1]]) {
    const group = groups.getByRole('button', { name: new RegExp('^' + name + '.*1 offline.*' + total + '$') })
    assert.equal(await group.getAttribute('title'), name)
    const label = group.getByText(name, { exact: true })
    assert.ok(await label.evaluate(el => {
      const style = getComputedStyle(el)
      return style.whiteSpace === 'nowrap' && style.textOverflow === 'ellipsis' &&
        style.overflow === 'hidden' && el.clientWidth > 0 && el.scrollWidth > el.clientWidth
    }), 'Long names must truncate on one line')
    const count = group.getByText(String(total), { exact: true })
    assert.ok(await count.isVisible())
    const labelBox = await label.boundingBox()
    const countBox = await count.boundingBox()
    const editBox = await button(groups, 'Manage ' + name).boundingBox()
    assert.ok(labelBox.x + labelBox.width <= countBox.x && countBox.x + countBox.width <= editBox.x)
  }
  const child = groups.getByRole('button', { name: /^Studio/ })
  await child.press('Enter')
  assert.equal(await child.getAttribute('aria-pressed'), 'true')
  await page.getByRole('heading', { level: 1, name: /Studio.*1 of 8/ }).waitFor()
  await checkLayout(page, 'sidebar-long-group')
  await checkAccessibility(page)

  for (const [label, title, value] of [['New group', 'New group', ''], ['Manage ' + parentName, 'Edit group', parentName]]) {
    const action = button(groups, label)
    await action.press('Enter')
    const dialog = page.getByRole('dialog', { name: title })
    assert.equal(await dialog.getByLabel('Group name').inputValue(), value)
    await page.keyboard.press('Escape')
    await dialog.waitFor({ state: 'hidden' })
    assert.ok(await action.evaluate(el => el === document.activeElement))
  }
  await nav.getByRole('link', { name: 'Outages' }).click()
  await page.getByRole('heading', { name: 'Outages', level: 1 }).waitFor()
  assert.equal(await groupPanel(page).count(), 0)
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('Viewer selection survives sidebar collapse and the narrow Groups toolbar', async t => {
  const { page, requests } = await fixture(t, { state: { ...snapshot(), role: 'Viewer' }, width: 941 })
  const groups = sidebar(page)
  const fallback = groupPanel(page.getByRole('main'))
  const toggle = button(page, 'Groups')
  const lab = scope => scope.getByRole('button', { name: /^Lab/ })
  const selected = scope => scope.getByRole('button', { name: /^Ungrouped/, pressed: true })
  const readOnly = async scope => {
    assert.equal(await scope.getByRole('button', { name: /^(New group|Manage )/ }).count(), 0)
  }
  await lab(groups).press('Enter')
  await readOnly(groups)
  await button(page, 'Collapse sidebar').press('Enter')
  await toggle.press('Enter')
  await groups.waitFor({ state: 'hidden' })
  assert.equal(await lab(fallback).getAttribute('aria-pressed'), 'true')
  await readOnly(fallback)
  await fallback.getByRole('button', { name: /^Ungrouped/ }).press('Enter')
  await button(page, 'Expand sidebar').press('Enter')
  await selected(groups).waitFor()
  assert.equal(await toggle.count(), 0)

  await page.setViewportSize({ width: 940, height: 740 })
  await toggle.waitFor()
  if (await toggle.getAttribute('aria-expanded') === 'false') await toggle.click()
  await selected(fallback).waitFor()
  await readOnly(fallback)
  await page.setViewportSize({ width: 320, height: 640 })
  await checkLayout(page, 'viewer-mobile-groups')
  await lab(fallback).click()
  await page.getByRole('heading', { level: 1, name: /Lab.*4 of 8/ }).waitFor()
  await page.setViewportSize({ width: 941, height: 740 })
  await lab(groups).waitFor()
  assert.equal(await lab(groups).getAttribute('aria-pressed'), 'true')
  assert.equal(await groupPanel(page).count(), 1)
  assert.equal(await page.getByRole('article').count(), 4)
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('An empty inventory has a dedicated narrow-screen message', async t => {
  const { page } = await fixture(t, { state: snapshot([]), width: 320, height: 640 })
  await page.getByText('No devices configured').waitFor()
  await checkLayout(page, 'empty-devices')
  await checkAccessibility(page)
})

test('Latency hover and keyboard inspection show only the reading time, device and ping', async t => {
  const state = snapshot(['on'])
  const end = Date.UTC(2026, 2, 16, 18) / 1000
  state.serverTime = end
  const metric = state.stats[1]
  const limits = { warn: 120, critical: 240, loss: 5, lossCritical: 25, misses: 3, timeout: 2000, interval: 5, consecutive: 3 }
  metric.thresholds = [
    { first: end - 299, at: (end - 299) * 1000, revision: 0, limits: null, source: '', basis: 'unverified' },
    { first: end - 240, at: (end - 240) * 1000, revision: 6, limits, source: 'Default', basis: 'recorded' },
    { first: end - 120, at: (end - 120) * 1000, revision: 7, limits: { ...limits, warn: 80, critical: 160 }, source: 'Lab', basis: 'recorded' },
  ]
  metric.unverified = 12
  metric.bins[0].ts = end - 298
  metric.bins.at(-1).ts = end - 1
  const { page } = await fixture(t, { state, hash: '#/devices/1' })
  const graph = page.getByRole('img', { name: /Latency in milliseconds/ })
  const { width, height } = await graph.boundingBox()

  const tooltip = page.getByRole('tooltip')
  const slider = page.getByRole('slider', { name: 'Inspect readings' })
  const keyboard = page.locator('.keyboard-readout')
  for (const [x, key, seconds] of [[width - 4, 'End', end - 1], [4, 'Home', end - 298]]) {
    const date = await page.evaluate(s => new Date(s * 1000).toLocaleString(undefined, {
      dateStyle: 'medium', timeStyle: 'medium',
    }), seconds)
    const expected = date + 'Device 1 · 12.25 ms'
    await graph.hover({ position: { x, y: height / 2 } })
    await tooltip.waitFor()
    assert.equal(await tooltip.textContent(), expected)
    await slider.press(key)
    assert.equal(await keyboard.textContent(), expected)
    await slider.press('Tab')
  }
})

test('Mixed chart bins keep their means while interrupting latency continuity on both sides', async t => {
  const keys = ['l', 'p', 'errors', 'skipped', 'unknown']
  const state = snapshot(['on'])
  const { page, requests } = await fixture(t, { state, respond({ path, query }) {
    if (path !== '/api/series') return
    const bins = Array.from({length: +query.slots}, (_, i) => {
      if (i > 12) return {n:0, l:0, p:0, sum:0, low:null, peak:null, errors:0}
      const gap = i % 2 === 0 && i > 0 && i < 12 ? keys[i / 2 - 1] : null
      return {n:1, l:0, p:0, sum:12.25, low:12.25, peak:12.25, errors:0,
        ...(gap ? {[gap]: gap === 'unknown' ? true : 1} : {})}
    })
    return { json: { from: +query.from, to: +query.to, m: {...state.stats[1], bins, unverified: 2},
      longestMs: null, outageCount: 0, estimated: false, outages: [] } }
  } })
  // Count path segments and isolated observations for the latest complete draw.
  await page.evaluate(() => {
    const proto = CanvasRenderingContext2D.prototype
    const scale = proto.scale, stroke = proto.stroke, arc = proto.arc
    proto.scale = function (...args) {
      window.trace = {latency:0, markers:[], points:0}
      return scale.apply(this,args)
    }
    proto.stroke = function (...args) {
      if (Math.abs(this.lineWidth - 1.7) < .01) window.trace.latency++
      if (Math.abs(this.lineWidth - 2.4) < .01) window.trace.markers.push(this.strokeStyle)
      return stroke.apply(this,args)
    }
    proto.arc = function (...args) {
      window.trace.points++
      return arc.apply(this,args)
    }
  })
  await page.getByRole('link', {name:/Device 1/}).click()
  await page.getByRole('img', {name:/Latency in milliseconds/}).waitFor()
  await page.waitForFunction(() => window.trace?.points > 0)
  const trace = await page.evaluate(() => window.trace)
  assert.equal(trace.latency, 2)
  assert.equal(trace.points, 11)
  assert.equal(trace.markers.length, 5)
  assert.equal(new Set(trace.markers).size, 5, 'Interruption lanes must use distinct legend colors')
  const hit = requests.find(r => r.path === '/api/series')
  assert.equal(hit.query.id, '1')
  assert.ok(+hit.query.slots <= 1200)
  assert.equal(hit.query.current, 'false')
  await page.getByText('Legacy thresholds unverified').waitFor()
  const slider = page.getByRole('slider', {name: 'Inspect readings'})
  await slider.press('Home')
  await slider.press('ArrowRight')
  await slider.press('ArrowRight')
  await page.locator('.keyboard-readout').getByText(/12.25 ms.*network failure/).waitFor()
  await checkLayout(page, 'detail-latency')
  await checkAccessibility(page)
})

test('An error-only period never claims packet loss or successful latency', async t => {
  const { page } = await fixture(t, { width: 360, height: 740, hash:'#/devices/4' })
  await page.getByText(/Check errors · see ping history/i).waitFor()
  assert.equal(await page.getByText('No successful replies').count(), 0)
  await checkLayout(page, 'mobile-detail')
  await checkAccessibility(page)
})

test('Live status and failures update without replacing fixed historical measurements', async t => {
  const state = snapshot(['on'])
  const to = state.serverTime - 86400, from = to - 3599
  let unavailable = false
  const { page, requests } = await fixture(t, { hash: '#/devices/1?from=' + from + '&to=' + to, state,
    respond({path}) {
      if (path === '/api/state' && unavailable) return {status:503, json:{error:'Server busy'}}
    },
  })
  await page.getByText('Online', { exact: true }).waitFor()
  const metric = page.locator('dl div').filter({hasText:'Last in period'}).locator('dd')
  await metric.waitFor()
  assert.equal(await metric.textContent(), '12.25 ms')
  state.stats[1] = snapshot(['off']).stats[1]
  state.serverTime += 5
  await button(page, 'Refresh status').click()
  await page.getByText(/Offline · TimedOut/).waitFor()
  unavailable = true
  await button(page, 'Refresh status').click()
  await page.getByRole('alert').filter({hasText:'Server busy'}).waitFor()
  await page.getByText('Stale', {exact:true}).waitFor()
  assert.equal(await page.getByText(/TimedOut/).count(), 0)
  assert.equal(await metric.textContent(), '12.25 ms')
  const series = requests.filter(r => r.path === '/api/series')
  assert.equal(series.length, 1)
  assert.equal(+series[0].query.from, from)
  assert.equal(+series[0].query.to, to)
  unavailable = false
  await button(page, 'Retry').click()
  await page.getByText(/Offline · TimedOut/).waitFor()
  await button(page, 'Statistics').click()
  await page.getByRole('heading', { name:'Availability' }).waitFor()
  await checkLayout(page, 'fixed-stats')
  await checkAccessibility(page)
})

test('An unavailable target yields no series read and a reachable inventory link', async t => {
  const { page, requests } = await fixture(t, { hash: '#/devices/404' })
  await page.getByRole('heading', { name: 'Device unavailable' }).waitFor()
  assert.ok(!requests.some(r => r.path === '/api/series'))
  await page.getByRole('link', { name: 'All devices' }).click()
  await deviceRows(page).first().waitFor()
})

test('Preset, custom local input, paging, drag zoom and threshold basis preserve exact bounds', async t => {
  const state = snapshot(['on'])
  state.serverTime = Date.UTC(2026, 2, 16, 18) / 1000
  const { page, requests } = await fixture(t, { state, hash:'#/devices/1', timezoneId:'America/Halifax',
    respond: ({path}) => path === '/api/history' ? {json:[]} : undefined })
  const chart = page.getByRole('img',{name:/Latency in milliseconds/})
  const latest = () => requests.filter(r => r.path === '/api/series').at(-1).query
  await chart.waitFor()
  for (const [name, seconds] of [['1 min',60],['5 min',300],['15 min',900],['1 h',3600],['6 h',21600],
    ['24 h',86400],['7 d',604800],['30 d',2592000]]) {
    await button(page,name).click()
    await chart.waitFor()
    assert.equal(+latest().to, state.serverTime)
    assert.equal(+latest().to- +latest().from+1, seconds)
  }
  await button(page,'Custom').click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel(/From · local time/).fill('2026-03-08T01:30:00')
  await dialog.getByLabel(/To · local time/).fill('2026-03-08T03:30:00')
  await button(dialog,'Show period').click()
  await chart.waitFor()
  const start = Date.UTC(2026,2,8,5,30) / 1000
  assert.equal(+latest().from, start)
  assert.equal(+latest().to, start + 3600)
  await button(page,'Previous period').click()
  await chart.waitFor()
  assert.equal(+latest().to, start-1)
  await button(page,'Next period').click()
  await chart.waitFor()
  assert.equal(+latest().from, start)
  await page.getByLabel('Thresholds for this view').selectOption('current')
  await chart.waitFor()
  assert.equal(latest().current, 'true')
  const {x,y,width,height} = await chart.boundingBox()
  await page.mouse.move(x+width*.3,y+height*.4)
  await page.mouse.down()
  await page.mouse.move(x+width*.6,y+height*.4,{steps:4})
  await Promise.all([page.waitForRequest('**/api/series?*'),page.mouse.up()])
  await chart.waitFor()
  assert.ok(+latest().from > start && +latest().to < start+3600)
  await button(page,'Go live').click()
  await chart.waitFor()
  assert.equal(+latest().to, state.serverTime)
})
