import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, snapshot } from './fixtures.mjs'

setupBrowser()
const button = (root, name) => root.getByRole('button', { name, exact: true })
const now = Date.UTC(2026, 4, 9, 18, 23, 47) / 1000
const first = Date.UTC(2026, 4, 7, 7, 8, 9) / 1000

function history(start) {
  if (!start) return []
  const policy = { basis: 'Current', source: 'Lab', revision: 7, limits: { warn: 50, critical: 120 } }
  // The first sample is a failure, hidden behind more than a page of newer replies.
  return [
    ...Array.from({ length: 65 }, (_, i) => [now - i * 5, 12.25, '', String(66 - i), '.123', 'Success', policy]),
    [start, null, 'TimedOut', '1', '.456', 'NetworkFailure', policy],
  ]
}

function availability(t, starts) {
  const state = snapshot(starts.map(s => s ? 'on' : 'hold'))
  state.serverTime = now
  return fixture(t, { hash: '#/devices/1', state, timezoneId: 'America/Halifax', respond({ path, query }) {
    if (path !== '/api/history') return
    const start = starts[+query.id - 1]
    if (start === 'error') return { status: 503, json: { error: 'Synthetic lookup failure' } }
    return { json: history(start).filter(([ts]) => ts >= +query.from && ts <= +query.to).slice(0, 51) }
  } })
}

async function custom(page) {
  await button(page, 'Custom').click()
  return page.getByRole('dialog', { name: 'Select history range' })
}

for (const [scenario, starts] of [
  ['the first failed check before a full page of replies', [first]],
  ['the earliest comparison device, ignoring an empty overlay', [first + 86400, first, null]],
]) {
  test('Full history starts at ' + scenario, async t => {
    const { page, requests } = await availability(t, starts)
    if (starts.length > 1) {
      await button(page, 'Compare').click()
      const compare = page.getByRole('dialog', { name: 'Compare devices' })
      await compare.getByRole('checkbox', { name: /Device 2/ }).check()
      await compare.getByRole('checkbox', { name: /Device 3/ }).check()
      await button(compare, 'Compare').click()
    }
    const dialog = await custom(page)
    const from = await page.evaluate(s =>
      new Date(s * 1000).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'medium' }), first)
    await dialog.getByText('Available from ' + from, { exact: true }).waitFor()
    await button(dialog, 'Full history').click()
    assert.equal(await dialog.getByLabel(/From · local time/).inputValue(), '2026-05-07T04:08:09')
    assert.equal(await dialog.getByLabel(/To · local time/).inputValue(), '2026-05-09T15:23:47')
    const reads = requests.filter(r => r.path === '/api/history').map(r => r.query)
    assert.equal(new Set(reads.map(q => q.id)).size, starts.length)
    assert.ok(reads.every(q => q.page === '0' && q.current === 'true' && q.filter === 'All pings' &&
      !('through' in q) && +q.from <= +q.to && +q.to <= now))
    assert.ok(requests.every(r => r.method === 'GET'))
  })
}

for (const [start, message] of [[null, /No saved checks found/i], ['error', /Could not determine/i]]) {
  test('Full history stays disabled when the lookup ' + (start ? 'fails' : 'finds no checks'), async t => {
    const { page } = await availability(t, [start])
    const dialog = await custom(page)
    await dialog.getByText(message).waitFor()
    assert.equal(await dialog.getByText(/Available from/).count(), 0)
    assert.ok(await button(dialog, 'Full history').isDisabled())
  })
}
