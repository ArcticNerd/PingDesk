import { test } from 'node:test'
import assert from 'node:assert/strict'
import { earliestCheck } from '../src/availability.ts'

const now = 1800000000
const lo = now - 3650 * 86400

function syntheticHistory(t, checks) {
  let reads = 0
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    assert.ok(++reads <= 32, 'A lookup should bisect large histories, not walk pages')
    const { searchParams: q } = new URL(url, 'http://dashboard.invalid')
    assert.equal(q.get('page'), '0')
    const a = Number(q.get('from')), z = Number(q.get('to'))
    assert.ok(a >= lo && a <= z && z <= now)
    return Response.json(checks(a,z,options.signal).map(time => [time,null,'TimedOut']))
  })
  return () => reads
}

test('A late policy edit cannot hide earlier checks in a decade of dense history', async t => {
  const first = lo + 92830127
  syntheticHistory(t, (a,z) => {
    const rows = []
    for (let s = z; s >= Math.max(first,a) && rows.length < 51; s--) rows.push(s)
    return rows
  })
  const result = await earliestCheck([{id:1,hint:now-120}],lo,now,new AbortController().signal)
  assert.equal(result,first)
})

test('Full pages with duplicate timestamps still find a lone earlier check', async t => {
  const first = now - 900
  syntheticHistory(t, (a,z) => [ ...Array(60).fill(now), first ].filter(s => s>=a && s<=z).slice(0,51))
  assert.equal(await earliestCheck([{id:1}],lo,now,new AbortController().signal),first)
})

test('Cancelling a lookup stops subsequent windows and devices', async t => {
  const controller = new AbortController()
  const reads = syntheticHistory(t, (a,z,signal) => {
    assert.equal(signal,controller.signal)
    controller.abort()
    return []
  })
  await assert.rejects(earliestCheck([{id:1},{id:2}],lo,now,controller.signal),{name:'AbortError'})
  assert.equal(reads(),1)
})
