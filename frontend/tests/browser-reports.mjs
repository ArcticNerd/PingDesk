import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, checkAccessibility, checkLayout, snapshot } from './fixtures.mjs'

setupBrowser()
const button = (root,name) => root.getByRole('button',{name,exact:true})
const jobs = requests => requests.filter(r => r.path === '/api/reports').map(r => r.req.postDataJSON())
const id = '00000000000000000000000000000001'
const status = '/api/reports/'+id
const contents = 'Synthetic artifact'
function ready({path, query}) {
  if (path === '/api/reports') return {json:{id}}
  if (path === status) return {json:{state:'ready',progress:100,name:'Fixture.pdf'}}
  if (path === status + '/file') return query.preview
    ? {body:'<!doctype html><html lang="en"><title>Fixture</title><main>'+contents+'</main></html>', contentType:'text/html', headers:{'content-security-policy':"frame-ancestors 'self'"}}
    : {body:contents, contentType:'application/pdf', headers:{'Content-Disposition':'attachment; filename=Fixture.pdf'}}
}

test('A Viewer can inspect a PDF preview and the downloaded file comes from the job endpoint', async t => {
  const state = {...snapshot(['on']),role:'Viewer'}
  const { page, requests } = await fixture(t, {hash:'#/reports', state, width:390, height:760,
    downloadFile:{path:status+'/file',body:contents}, respond:ready})
  await button(page,'Preview PDF').click()
  const open = page.getByRole('link',{name:/Open.*print/i})
  await open.waitFor()
  assert.equal(await open.getAttribute('target'),'_blank')
  assert.match(await open.getAttribute('rel'), /noopener/)
  assert.equal(jobs(requests)[0].format,'pdf')
  assert.equal(jobs(requests)[0].timeZone,'America/Halifax')
  await checkLayout(page,'mobile-report-preview')
  await checkAccessibility(page)
  const close = button(page,'Close')
  const edit = button(page,'Edit options')
  const link = page.getByRole('link',{name:/Download/i})
  await close.focus()
  for (const [key, target] of [
    ['Shift+Tab',link],['Shift+Tab',open],['Shift+Tab',edit],['Shift+Tab',close],
    ['Tab',edit],['Tab',open],['Tab',link],['Tab',close],
  ]) {
    await page.keyboard.press(key)
    assert.ok(await target.evaluate(n => n === document.activeElement), key + ' should stay inside PDF preview')
  }
  const [download] = await Promise.all([page.waitForEvent('download'),link.click()])
  assert.equal(new URL(download.url()).pathname,status+'/file')
  const chunks = []
  for await (const part of await download.createReadStream()) chunks.push(part)
  assert.equal(Buffer.concat(chunks).toString(),contents)
  assert.ok(requests.some(r => r.path === status+'/file' && r.query.preview === 'true'))
  assert.equal(jobs(requests).length,1)
})

test('CSV layouts, PNG, PDF and bundled exports keep selection, basis and custom named zone', async t => {
  const { page, requests } = await fixture(t, {hash:'#/reports', respond({path}) {
    if (path === '/api/reports') return {status:400,json:{error:'Synthetic rejection'}}
  }})
  const format = page.getByRole('combobox',{name:'Format',exact:true})
  await format.waitFor()
  await checkLayout(page,'reports')
  await checkAccessibility(page)
  await page.getByLabel('Export time zone').selectOption('custom')
  await page.getByLabel('Custom time zone').fill('America/Toronto')
  await page.getByLabel('Latency classification').selectOption('current')
  await page.getByLabel('Time period').selectOption('full')
  for (const [fmt,csv] of [
    ['csv','combined'],['csv','individual'],['csv','summary'],['csv','comparison'],['csv','outages'],
    ['both','combined'],['png'],['pdf'],
  ]) {
    await format.selectOption(fmt)
    if (csv) await page.getByLabel('CSV layout').selectOption(csv)
    await Promise.all([page.waitForResponse('**/api/reports'),button(page,'Export report').click()])
    await page.getByText('Synthetic rejection').waitFor()
    const job = jobs(requests).at(-1)
    assert.equal(job.format,fmt)
    if (csv) assert.equal(job.csv,csv)
    assert.equal(job.timeZone,'America/Toronto')
    assert.equal(job.current,true)
    assert.equal(job.fullHistory,true)
    assert.deepEqual(job.ids,[1,2,3,4,5,6,7,8])
  }
  assert.equal(jobs(requests).length,8)
})

test('Cancel targets the pending job and never restarts report generation', async t => {
  let cancelled = false
  const { page, requests } = await fixture(t, {hash:'#/reports', clock:true, respond(hit) {
    if (hit.path === status) return {json:{state:cancelled?'cancelled':'running',message:'Generating files',progress:30}}
    if (hit.path === status+'/cancel') {
      cancelled = true
      return {json:{ok:true}}
    }
    return ready(hit)
  }})
  await button(page,'Export report').click()
  await page.getByText(/Generating files/).first().waitFor()
  await button(page,'Cancel export').click()
  await button(page,'Cancel export').waitFor({state:'hidden'})
  await page.clock.runFor(5000)
  assert.deepEqual(requests.filter(r => r.method==='POST').map(r => r.path),
    ['/api/reports',status+'/cancel'])
  assert.equal(requests.filter(r => r.path === status+'/file').length,0)
})

test('Edit options retains the exact submitted report selection and custom zone', async t => {
  const { page } = await fixture(t, {hash:'#/reports',respond:ready})
  await page.getByLabel('Export time zone').selectOption('custom')
  await page.getByLabel('Custom time zone').fill('Asia/Tokyo')
  await page.getByLabel('Time period').selectOption('full')
  await page.getByRole('checkbox',{name:/Device 2/}).uncheck()
  await button(page,'Preview PDF').click()
  await button(page,'Edit options').click()
  assert.equal(await page.getByLabel('Export time zone').inputValue(),'custom')
  assert.equal(await page.getByLabel('Custom time zone').inputValue(),'Asia/Tokyo')
  assert.equal(await page.getByLabel('Time period').inputValue(),'full')
  assert.ok(!await page.getByRole('checkbox',{name:/Device 2/}).isChecked())
})

test('A background export from device detail releases modal focus and can be reopened', async t => {
  const { page, requests } = await fixture(t, {hash:'#/devices/1',respond(hit) {
    if (hit.path === status) return {json:{state:'running',message:'Preparing data',progress:40}}
    return ready(hit)
  }})
  await button(page,'Export graph as PNG').click()
  const dialog = page.getByRole('dialog')
  await button(dialog,'Export report').click()
  await button(page,'Run in background').click()
  await page.getByRole('navigation').getByRole('link',{name:'Dashboard'}).click()
  await button(page,'View export').click()
  await button(page,'Cancel export').waitFor()
  const payloads = jobs(requests)
  assert.equal(payloads.length,1)
  assert.equal(payloads[0].format,'png')
  const initial = requests.find(r=>r.path==='/api/series').query
  assert.equal(payloads[0].from,+initial.from)
  assert.equal(payloads[0].to,+initial.to)
})

test('UTC keeps displayed comparison IDs and instants on a failed job without replay', async t => {
  const state = snapshot(['on','on'])
  const { page, requests } = await fixture(t, { state, hash:'#/devices/1', respond(hit) {
    if (hit.path === status) return {json:{state:'failed',error:'Synthetic job failure'}}
    return ready(hit)
  } })
  await page.getByRole('img',{name:/Latency in milliseconds/}).waitFor()
  await button(page,'Compare').click()
  const dialog = page.getByRole('dialog')
  await dialog.getByRole('checkbox').check()
  await button(dialog,'Compare').click()
  await page.getByRole('img',{name:/Latency in milliseconds.*Device 2/}).waitFor()
  const initial = requests.filter(r => r.path === '/api/series').at(-1).query
  await button(page,'Export report').click()
  await dialog.getByLabel('Export time zone').selectOption('utc')
  state.serverTime += 59
  await button(dialog,'Export report').click()
  await page.getByText('Synthetic job failure').waitFor()
  await button(page,'Edit options').click()
  assert.equal(await dialog.getByLabel('Export time zone').inputValue(),'utc')
  assert.equal(jobs(requests).length,1)
  const payload = jobs(requests)[0]
  assert.equal(payload.timeZone,'UTC')
  assert.deepEqual(payload.ids,[1,2])
  assert.equal(payload.from,+initial.from)
  assert.equal(payload.to,+initial.to)
})
