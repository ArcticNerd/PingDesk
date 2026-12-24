import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, checkAccessibility, checkLayout, snapshot } from './fixtures.mjs'

setupBrowser()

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

test('Subgroup membership, local favourites and dashboard filters remain usable', async t => {
  const state = snapshot()
  state.config.groups.push({id: 101, parent: 100, name: 'Studio', limits: null})
  state.config.devices[0].groups = [101]
  const { page, requests } = await fixture(t, {state})
  await button(page, 'Favourite Device 1').click()
  await page.reload()
  await button(page, 'Groups').click()
  const groups = page.getByRole('region', {name: 'Device groups'})
  await groups.getByRole('button', {name: /^Favourites/}).click()
  assert.equal(await page.getByRole('article').count(), 1)
  await groups.getByRole('button', {name: /^Lab/}).click()
  assert.equal(await page.getByRole('article').count(), 4)
  await groups.getByRole('button', {name: /^Studio/}).click()
  assert.equal(await page.getByRole('article').count(), 1)
  await page.getByRole('link', {name:/Device 1/}).waitFor()
  await button(page, 'Table view').click()
  await deviceRows(page).first().waitFor()
  assert.equal(await deviceRows(page).count(), 1)
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('An empty inventory has a dedicated narrow-screen message', async t => {
  const { page } = await fixture(t, { state: snapshot([]), width: 320, height: 640 })
  await page.getByText('No devices configured').waitFor()
  await checkLayout(page, 'empty-devices')
  await checkAccessibility(page)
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
  await page.getByText(/^Stale/).waitFor()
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
  const { page, requests } = await fixture(t, { state, hash:'#/devices/1', timezoneId:'America/Halifax' })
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
