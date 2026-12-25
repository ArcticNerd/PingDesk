import { test } from 'node:test'
import assert from 'node:assert/strict'
import { api, ApiError, pollDelay, readSnapshot, SaveUnknown, submitConfig } from '../src/api.ts'
import { effective } from '../src/model.ts'

function fixture() {
  return {
    user: 'synthetic', role: 'Operator', serverTime: 1000,
    config: {
      revision: 4, nextId: 2, interval: 8, keep: 30, limit: 80, automaticBackups: null,
      groups: [
        { id: 1, name: 'Area', parent: 0, limits: { warn: 60, interval: 3 } },
        { id: 2, name: 'Lab', parent: 1, limits: { timeout: 300 } },
        { id: 3, name: 'West', parent: 0, limits: { warn: 90, misses: 4 } },
      ],
      devices: [{ id: 1, ip: 'test.invalid', name: 'TEST', groups: [2, 3], paused: false }],
    },
    stats: { 1: { kind: 'on', since: 600, last: 998, value: 9, tracking: { due: 1000 }, sent: 3, coverage: 75 } },
  }
}

function mockFetch(t, ...responses) {
  const requests = []
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    requests.push({ url, ...options })
    assert.ok(responses.length, 'Unexpected fetch ' + url)
    const value = responses.shift()
    if (value instanceof Error) throw value
    if (typeof value === 'function') return value(options)
    return value instanceof Response ? value : Response.json(value)
  })
  return requests
}

function pause(old) {
  const next = structuredClone(old.config)
  next.devices[0].paused = true
  return next
}

test('resolve each policy field separately and poll at the shortest bounded interval', () => {
  const { config } = fixture()
  const [device] = config.devices
  assert.deepEqual(effective(config, device), {
    warn: 60, critical: 120, consecutive: 3, loss: 5, lossCritical: 25, misses: 4,
    interval: 3, timeout: 300,
  })
  assert.equal(pollDelay(config), 3000)
  device.limits = { interval: 7, warn: 0 }
  assert.equal(pollDelay(config), 5000)
  device.interval = 1
  assert.equal(pollDelay(config), 1000)
  config.limits = { interval: 2, consecutive: 5 }
  assert.equal(effective(config).interval, 2)
  assert.equal(effective(config, device).consecutive, 5)
})

test('reads and writes stay same-origin with explicit JSON write headers', async t => {
  const requests = mockFetch(t, { logged: true }, { ok: true })
  assert.deepEqual(await api('who'), { logged: true })
  await api('logout', {})
  assert.equal(requests[0].url, '/api/who')
  assert.equal(requests[0].cache, 'no-store')
  assert.equal(requests[0].body, undefined)
  assert.equal(requests[1].method, 'POST')
  assert.equal(requests[1].body, '{}')
  assert.deepEqual(requests[1].headers, { 'Content-Type': 'application/json', 'X-PingDesk': '1' })
  for (const request of requests) {
    assert.equal(request.mode, 'same-origin')
    assert.equal(request.credentials, 'same-origin')
    assert.equal(request.redirect, 'error')
  }
})

test('aborted state response cannot replace current data', async t => {
  const controller = new AbortController()
  mockFetch(t, () => {
    controller.abort()
    return Response.json(fixture())
  })
  await assert.rejects(readSnapshot(undefined, controller.signal), { name: 'AbortError' })
})

test('state timeout aborts the underlying fetch after 30 seconds', async t => {
  t.mock.timers.enable({ apis: ['setTimeout'] })
  mockFetch(t, ({ signal }) => new Promise((_, reject) => {
    signal.addEventListener('abort', () => reject(signal.reason))
  }))
  const pending = readSnapshot()
  t.mock.timers.tick(30000)
  await assert.rejects(pending, /Live update timed out/)
})

test('401, account changes and same-user role changes each retire the session', async t => {
  const old = fixture()
  mockFetch(t, new Response(null, { status: 401 }), { ...old, user: 'changed' }, { ...old, role: 'Viewer' })
  let reloads = 0
  globalThis.location = { reload: () => reloads++ }
  globalThis.document = { body: { inert: false } }
  t.after(() => { delete globalThis.document; delete globalThis.location })
  for (let i = 1; i <= 3; ++i) {
    document.body.inert = false
    await assert.rejects(readSnapshot(old), { status: 401 })
    assert.equal(document.body.inert, true)
    assert.equal(reloads, i)
  }
})

test('viewer, stale revision and identical edits send no POST', async t => {
  const requests = mockFetch(t)
  const old = fixture()
  await assert.rejects(submitConfig({ ...old, role: 'Viewer' }, pause(old), assert.fail), { status: 403 })
  await assert.rejects(submitConfig(old, { ...pause(old), revision: 3 }, assert.fail), { status: 409 })
  await submitConfig(old, { ...old.config, automaticBackups: true }, assert.fail)
  assert.equal(requests.length, 0)
})

test('acknowledged pause clears current readings and keeps rolling statistics', async t => {
  const old = fixture(), next = pause(old)
  const requests = mockFetch(t, { ...next, revision: 5 })
  let published
  const saved = await submitConfig(old, next, current => { published = current })
  assert.equal(saved.revision, 5)
  assert.equal(requests.length, 1)
  assert.deepEqual(JSON.parse(requests[0].body), next)
  assert.equal(published.stats[1].kind, 'hold')
  assert.equal(published.stats[1].since, 0)
  assert.equal(published.stats[1].value, null)
  assert.equal(published.stats[1].tracking, null)
  assert.equal(published.stats[1].sent, 3)
  assert.equal(published.stats[1].coverage, 75)
  assert.equal(old.stats[1].kind, 'on')
})

test('resumed and new devices wait for a server uptime anchor', async t => {
  const old = fixture()
  old.config.devices[0].paused = true
  const next = structuredClone(old.config)
  next.devices[0].paused = false
  next.devices.push({ id: 2, ip: 'new.invalid', name: 'New', groups: [] })
  mockFetch(t, { ...next, revision: 5, nextId: 3 })
  let published
  await submitConfig(old, next, current => { published = current })
  for (const id of [1, 2]) {
    assert.equal(published.stats[id].kind, 'hold')
    assert.equal(published.stats[id].since, 0)
    assert.equal(published.stats[id].last, 0)
  }
  assert.equal(published.stats[1].coverage, 75)
  assert.equal(published.stats[2].coverage, null)
})

test('validation errors preserve the server message without resubmission', async t => {
  const old = fixture()
  const requests = mockFetch(t, Response.json({ error: 'Invalid device' }, { status: 400 }))
  await assert.rejects(submitConfig(old, pause(old), assert.fail), e =>
    e instanceof ApiError && e.message === 'Invalid device' && e.status === 400)
  assert.equal(requests.length, 1)
})

for (const phase of ['headers', 'body']) {
  test('a stalled save ' + phase + ' times out and checks the committed revision once', async t => {
    const old = fixture(), next = pause(old)
    const fresh = { ...old, config: { ...next, revision: 5 } }
    const deadline = new AbortController()
    const timeout = t.mock.method(AbortSignal, 'timeout', () => deadline.signal)
    const requests = mockFetch(t, ({ signal }) => {
      const stall = () => new Promise((_, reject) => {
        signal.addEventListener('abort', () => reject(signal.reason), { once: true })
        queueMicrotask(() => deadline.abort(new DOMException('Deadline', 'TimeoutError')))
      })
      return phase === 'headers' ? stall() : { ok: true, status: 200, json: stall }
    }, fresh)
    let published
    assert.deepEqual(await submitConfig(old, next, s => { published = s }), fresh.config)
    assert.deepEqual(published, fresh)
    assert.deepEqual(timeout.mock.calls.map(call => call.arguments), [[30_000]])
    assert.deepEqual(requests.map(r => [r.method || 'GET', r.url]), [
      ['POST', '/api/config'], ['GET', '/api/state'],
    ])
    assert.ok(requests[0].signal.aborted && !requests[1].signal.aborted)
  })
}

for (const outcome of ['matched', 'unchanged', 'later', 'group order', 'conflict', 'unreadable']) {
  test('ambiguous save, ' + outcome + ' — never replay', async t => {
    const old = fixture(), next = pause(old)
    const fresh = { ...old, config: { ...structuredClone(next), revision: 5 } }
    // Defaults may be expanded when the server serializes the saved record.
    Object.assign(fresh.config.devices[0], { interval: 0, info: null, parent: 0 })
    if (outcome === 'unchanged') fresh.config = old.config
    if (outcome === 'later') fresh.config.revision++
    if (outcome === 'group order') fresh.config.devices[0].groups.reverse()
    const requests = mockFetch(t,
      outcome === 'conflict' ? new Response(null, { status: 409 }) : new Error('Lost reply'),
      outcome === 'unreadable' ? new Response(null, { status: 500 }) : fresh)
    let published
    const pending = submitConfig(old, next, current => { published = current })
    if (outcome === 'matched') assert.deepEqual(await pending, fresh.config)
    else if (outcome === 'unchanged') await assert.rejects(pending, /not confirmed/)
    else if (outcome === 'unreadable') await assert.rejects(pending, SaveUnknown)
    else await assert.rejects(pending, { status: 409 })
    assert.deepEqual(published, outcome === 'unreadable' ? undefined : fresh)
    assert.deepEqual(requests.map(r => [r.method ?? 'GET', r.url]), [
      ['POST', '/api/config'], ['GET', '/api/state'],
    ])
  })
}
