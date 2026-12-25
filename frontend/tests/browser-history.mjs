import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, checkAccessibility, checkLayout, snapshot } from './fixtures.mjs'

setupBrowser()
const button = (root,name) => root.getByRole('button',{name,exact:true})
const sequence = 9007199254741191n
const timestamp = Date.UTC(2026,4,9,18)/1000
const period = '#/devices/1?tab=history&from='+(timestamp-59)+'&to='+timestamp

function historyReplies() {
  let snapshots = 0
  return ({ path, query }) => {
    if (path === '/api/history-limit') return {json:{through:'view-'+ ++snapshots,from:timestamp-57,to:timestamp-1}}
    if (path !== '/api/history') return
    const older = query.page === '1'
    return {json:Array.from({length:older?1:51}, (_,i) => [
      timestamp-5, 3.125, '', String(sequence-BigInt(i+(older?50:0))), '.123', 'Success',
      {basis:query.current==='true'?'Current':'Historical', source:'Lab',revision:3,limits:{warn:50,critical:120}},
    ])}
  }
}

test('Repeated timestamps use the 50th string cursor and a frozen selection across polls', async t => {
  const state = snapshot(['on'])
  state.serverTime = timestamp+60
  const { page, requests } = await fixture(t, {hash:period,state,respond:historyReplies(),clock:true})
  const rows = page.locator('tbody tr')
  await rows.nth(49).waitFor()
  assert.equal(await rows.count(), 50)
  assert.match(await rows.first().textContent(), /\.123/)
  assert.match(await rows.first().textContent(), /9007199254741191/)
  await checkLayout(page,'ping-history')
  await checkAccessibility(page)
  await button(page,'Older results').click()
  await rows.first().filter({hasText:String(sequence-50n)}).waitFor()
  state.serverTime += 10
  await page.clock.runFor(5500)
  await button(page,'Newer results').click()
  await rows.nth(49).waitFor()
  const hits = requests.filter(r => r.path === '/api/history').map(r => r.query)
  const older = hits.find(q => q.page === '1')
  assert.equal(older.beforeTime,String(timestamp-5))
  assert.equal(older.beforeId,String(sequence-49n))
  assert.ok(hits.every(q => q.through === 'view-1' && +q.from === timestamp-57 && +q.to === timestamp-1))
  assert.equal(requests.filter(r => r.path === '/api/history-limit').length,1)
  await Promise.all([page.waitForResponse(r => r.url().includes('/api/history?') && r.url().includes('view-2')), button(page,'Refresh history').click()])
})

test('Expired history is never silently replaced by another snapshot', async t => {
  const state = snapshot(['on'])
  state.serverTime = timestamp+60
  const respond = historyReplies()
  const { page, requests } = await fixture(t, {hash:period,state,respond(hit) {
    if (hit.path === '/api/history' && hit.query.through === 'view-1')
      return {status:410,json:{error:'Synthetic view expired'}}
    return respond(hit)
  }})
  await page.getByText(/expired/i).first().waitFor()
  assert.equal(requests.filter(r => r.path === '/api/history-limit').length,1)
  await button(page,'Refresh history').click()
  await page.locator('tbody tr').first().waitFor()
  assert.equal(requests.filter(r => r.path === '/api/history-limit').length,2)
})

const events = ({ path, query }) => {
  if (path !== '/api/events') return
  const from = +query.from, to = +query.to
  const items = Array.from({length:53}, (_,i) => ({
    id:1,a:to-i*4-2,z:i===0?null:to-i*4,why:'Interruption '+(i+1),lost:1,
    ended:null,last:to-i*4-2,upstream:i===1?'Upstream':null,key:100-i,startMs:15,endMs:235,
    durationMs:2220,uncertain:i===1,legacyCount:i===1,
  }))
  return {json:{from,to,items,total:10001,truncated:true}}
}

test('Group outage pages retain their snapshot and expose truncation, timeline and expiry', async t => {
  const { page, requests, state } = await fixture(t, {hash:'#/outages',respond:events,clock:true})
  const reads = () => requests.filter(r => r.path === '/api/events')
  await page.getByText('Interruption 1',{exact:true}).first().waitFor()
  assert.match(await page.getByRole('main').innerText(), /10,?001/)
  assert.match(await page.getByRole('main').innerText(), /53/)
  assert.equal(reads()[0].query.details,'true')
  await checkLayout(page,'group-outages')
  await checkAccessibility(page)
  await button(page,'Next').click()
  await page.getByText('Interruption 13',{exact:true}).waitFor()
  await button(page,'Timeline').click()
  await checkLayout(page,'timeline')
  assert.equal(reads().length,1)
  state.serverTime+=900
  await page.clock.fastForward(901000)
  await page.getByText(/expired/i).first().waitFor()
  assert.equal(reads().length,1)
  await button(page,'Refresh').click()
  await page.getByText(/expired/i).first().waitFor({state:'hidden'})
  assert.equal(reads().length,2)
})

test('Device outage pages stay pinned across state changes and open the corresponding graph', async t => {
  const { page, requests, state } = await fixture(t, {hash:'#/devices/1?tab=outages',respond:events,clock:true})
  await button(page,'Next').click()
  await page.getByText('Interruption 51',{exact:true}).waitFor()
  state.serverTime+=10
  await page.clock.runFor(5500)
  assert.equal(requests.filter(r=>r.path==='/api/events').length,1)
  await button(page,'View graph').first().click()
  await page.getByRole('img',{name:/Latency in milliseconds/}).waitFor()
  const graph = requests.find(r=>r.path==='/api/series')
  assert.equal(graph.query.id,'1')
  assert.ok(+graph.query.from <= state.serverTime-212 && +graph.query.to >= state.serverTime-210)
})

test('Filtered history export retains selected bounds, threshold, basis and time zone', async t => {
  const state = snapshot(['on'])
  state.serverTime = timestamp+60
  const respond = historyReplies()
  const { page, requests } = await fixture(t, {hash:period,state,respond(hit) {
    if (hit.path === '/api/reports') return {status:400,json:{error:'Synthetic export denied'}}
    return respond(hit)
  }})
  const control = page.getByLabel('Filter pings')
  const first = page.locator('tbody tr').first()
  await first.waitFor()
  await page.getByLabel('Thresholds for this view').selectOption('current')
  await button(first,'Threshold details').hover()
  await page.getByRole('tooltip').getByText(/Current/).waitFor()
  await page.keyboard.press('Escape')
  for (const filter of ['Network failures','Check errors','No reply or check error','Replies only','Above threshold']) {
    await Promise.all([page.waitForResponse('**/api/history?*'),control.selectOption(filter)])
    await first.waitFor()
    assert.equal(requests.filter(r => r.path === '/api/history').at(-1).query.filter,filter)
  }
  const number = page.getByLabel('Over (ms)')
  await number.fill('4.125')
  await Promise.all([page.waitForResponse('**/api/history?*'),number.press('Enter')])
  await first.waitFor()
  await button(page,'Export report').click()
  await page.getByRole('combobox',{name:'Format',exact:true}).selectOption('csv')
  await page.getByLabel('CSV layout').selectOption('comparison')
  const submit = button(page,'Export report').last()
  if (await submit.isEnabled()) await submit.click()
  assert.equal(requests.filter(r => r.path === '/api/reports').length,0)
  await page.getByLabel('CSV layout').selectOption('individual')
  await submit.click()
  await page.getByText('Synthetic export denied').waitFor()
  const jobs = requests.filter(r => r.path === '/api/reports')
  assert.equal(jobs.length,1)
  const payload = jobs[0].req.postDataJSON()
  assert.deepEqual(payload.ids,[1])
  assert.equal(payload.filter,'Above threshold')
  assert.equal(payload.threshold,4.125)
  assert.equal(payload.from,timestamp-57)
  assert.equal(payload.to,timestamp-1)
  assert.equal(payload.current,true)
  assert.equal(payload.timeZone,'America/Halifax')
  assert.equal(payload.csv,'individual')
})
