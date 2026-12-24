import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, checkAccessibility, checkLayout, snapshot } from './fixtures.mjs'

setupBrowser()

const chart = page => page.getByRole('img', { name: /Latency in milliseconds/ })
const button = (page, name) => page.getByRole('button', { name, exact:true })

test('Eight tracks share the displayed UTC bounds in batches of two and preserve duplicate names', async t => {
  const state = snapshot(Array(9).fill('on'))
  state.config.devices[1].name = state.config.devices[2].name = 'Repeated <rack>'
  const { page, requests } = await fixture(t, {state, width:390, height:790, hash:'#/devices/1',
    async respond({path,query}) {
      if (path === '/api/series' && query.slots === '700') {
        const batch = Math.floor((+query.id - 1) / 2)
        const group = gates[batch]
        group.count++
        if (group.count === 2) group.arrived.resolve()
        await group.resume.promise
      }
    },
  })
  const gates = Array.from({length:4}, () => ({
    count:0, arrived:Promise.withResolvers(), resume:Promise.withResolvers(),
  }))
  t.after(() => gates.forEach(g => g.resume.resolve()))
  await chart(page).waitFor()
  await button(page, '7 d').click()
  await chart(page).waitFor()
  const initial = requests.filter(r => r.path === '/api/series').at(-1).query
  assert.equal(initial.slots, '600')
  assert.equal(+initial.to - +initial.from + 1, 604800)
  await button(page, 'Compare').click()
  const dialog = page.getByRole('dialog', {name:'Compare devices'})
  const search = dialog.getByRole('searchbox')
  await search.fill('device2.invalid')
  assert.equal(await dialog.getByRole('checkbox').count(), 1)
  await dialog.getByRole('checkbox').check()
  await search.fill('')
  for (let id=3; id<=8; id++) await dialog.locator('input[type=checkbox][value="' + id + '"]').check()
  assert.ok(await dialog.getByRole('checkbox').last().isDisabled())
  await checkLayout(page, 'mobile-compare')
  await checkAccessibility(page)
  state.serverTime += 59
  await button(dialog,'Compare').click()
  for (const [i, group] of gates.entries()) {
    await group.arrived.promise
    const reads = requests.filter(r => r.path === '/api/series' && r.query.slots === '700')
    assert.equal(reads.length, 2*(i+1))
    for (const { query } of reads.slice(-2)) {
      assert.equal(query.from, initial.from)
      assert.equal(query.to, initial.to)
    }
    assert.equal(await chart(page).count(), 0)
    group.resume.resolve()
  }
  await chart(page).waitFor()
  await page.getByRole('slider', {name:'Inspect readings'}).press('Home')
  const readings = page.locator('.keyboard-readout')
  assert.equal(await readings.locator('.reading').count(), 8)
  assert.match(await readings.textContent(), /Repeated <rack> · device2\.invalid/)
  assert.match(await readings.textContent(), /Repeated <rack> · device3\.invalid/)
  assert.equal(await page.locator('rack').count(), 0)
  await checkLayout(page, 'mobile-comparison')
  await checkAccessibility(page)
  await button(page, 'Stop comparing').click()
  await chart(page).waitFor()
  assert.doesNotMatch(await chart(page).getAttribute('aria-label'), /Repeated/)
})

test('A mismatched or failed comparison never combines partial tracks', async t => {
  let failure = false
  const { page } = await fixture(t, {hash:'#/devices/1', respond({path, query, state}) {
    if (path !== '/api/series' || query.id !== '2') return
    if (failure) return {status:503, json:{error:'Synthetic series failure'}}
    return {json:{from:+query.from+1, to:+query.to, m:state.stats[2], outages:[], outageCount:0}}
  }})
  await chart(page).waitFor()
  await button(page, 'Compare').click()
  const dialog = page.getByRole('dialog')
  await dialog.getByRole('checkbox').first().check()
  await button(dialog, 'Compare').click()
  await page.getByRole('alert').filter({hasText:/different periods/}).waitFor()
  assert.equal(await chart(page).count(), 0)
  failure = true
  await button(page, 'Retry').click()
  await page.getByRole('alert').filter({hasText:/Device 2 · Synthetic series failure/}).waitFor()
  assert.equal(await chart(page).count(), 0)
  await button(page, 'Stop comparing').click()
  await chart(page).waitFor()
})
