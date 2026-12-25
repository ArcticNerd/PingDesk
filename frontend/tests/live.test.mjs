import { test } from 'node:test'
import assert from 'node:assert/strict'
import { liveTiming } from '../src/live.ts'

const up = { kind: 'on', since: 3200, last: 3800, value: 2 }

test('a missed ping and slow replies retain the server uptime anchor', () => {
  assert.equal(liveTiming(up, 3800), 'Up 10m')
  assert.equal(liveTiming({ ...up, last: 3860, value: null, miss: 1, loss: 5 }, 3860), 'Last ping lost · Up 11m')
  assert.equal(liveTiming({ ...up, kind: 'warn', value: 150 }, 3920), 'Up 12m')
  assert.equal(liveTiming({ ...up, kind: 'critical', value: 900 }, 3980), 'Up 13m')
  assert.equal(liveTiming({ ...up, kind: 'critical', value: null }, 4040), 'Last ping lost · Up 14m')
  assert.equal(liveTiming({ ...up, kind: 'on', last: 4100, value: 2 }, 4100), 'Up 15m')
})

test('confirmed offline and upstream states use the server downtime anchor until recovery', () => {
  const down = { ...up, kind: 'off', since: 4000, last: 4050, value: null }
  assert.equal(liveTiming(down, 4061), 'Down 1m')
  assert.equal(liveTiming({ ...down, kind: 'upstream' }, 4120), 'Down 2m')
  assert.equal(liveTiming({ ...up, since: 4180, last: 4180 }, 4180), 'Up 0s')
})

test('missing, stale, pending, error and future anchors do not imply elapsed uptime', () => {
  assert.equal(liveTiming(undefined, 3800), '')
  for (const kind of ['hold', 'stale', 'error']) {
    assert.equal(liveTiming({ ...up, kind }, 3800), '')
  }
  assert.equal(liveTiming({ ...up, kind: 'hold', since: 0, value: null }, 3800), 'Last ping lost')
  assert.equal(liveTiming({ ...up, kind: 'critical', since: 0 }, 3800), '')
  assert.equal(liveTiming({ ...up, since: 0 }, 3800), '')
  assert.equal(liveTiming({ ...up, kind: 'off', since: 0 }, 3800), '')
  assert.equal(liveTiming({ ...up, kind: 'error', value: null }, 3800), '')
  assert.equal(liveTiming(up, 3100), 'Up')
  assert.equal(liveTiming({ ...up, kind: 'upstream' }, 3100), 'Down')
})
