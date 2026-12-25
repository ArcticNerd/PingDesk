import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, snapshot, checkLayout, checkAccessibility } from './fixtures.mjs'

setupBrowser()

const id = '0123456789abcdef0123456789abcdef'
const start = '/api/backups/manual'
const job = start + '/' + id
const accepted = { status: 202, json: { id, status: 'running' } }
const button = (page, name) => page.getByRole('button', { name, exact: true })
const manual = page => button(page, 'Manual Backup')
const automatic = page => page.getByRole('checkbox', { name: 'Automatic database backups' })
const calls = requests => requests.filter(r => r.method !== 'GET' || r.path.startsWith('/api/backups'))
  .map(r => r.method + ' ' + r.path)

function settings(t, { role = 'Admin', ...options } = {}) {
  const state = snapshot()
  state.role = role
  state.config.automaticBackups = false
  return fixture(t, { state, hash: '#/settings', ...options })
}

for (const role of ['Operator', 'Viewer']) {
  test(role + ' has no backup controls or backup requests', async t => {
    const { page, requests } = await settings(t, { role })
    await button(page, 'Save changes').waitFor()
    assert.equal(await automatic(page).count(), 0)
    assert.equal(await manual(page).count(), 0)
    assert.deepEqual(calls(requests), [])
  })
}

test('A missing backup flag does not grant the manual action', async t => {
  const state = snapshot()
  delete state.config.automaticBackups
  const { page, requests } = await settings(t, { state })
  assert.ok(await automatic(page).isChecked())
  await automatic(page).uncheck()
  assert.equal(await manual(page).count(), 0)
  assert.deepEqual(calls(requests), [])
})

test('Manual Backup requires both the saved setting and the current checkbox to be off', async t => {
  const { page, requests } = await settings(t, { state: snapshot(), respond({ path, req, state }) {
    if (path !== '/api/config') return
    const config = req.postDataJSON()
    state.config = { ...config, revision: config.revision + 1 }
    return { json: state.config }
  } })
  assert.ok(await automatic(page).isChecked())
  assert.equal(await manual(page).count(), 0)
  await automatic(page).uncheck()
  const hint = page.getByText('Save changes to enable manual backups.', { exact: true })
  await hint.waitFor()
  assert.equal(await manual(page).count(), 0)
  assert.deepEqual(calls(requests), [])
  await button(page, 'Save changes').click()
  await manual(page).waitFor()
  assert.ok(await hint.isHidden())
  await automatic(page).check()
  assert.equal(await manual(page).count(), 0)
  await automatic(page).uncheck()
  await manual(page).waitFor()
  assert.deepEqual(calls(requests), ['POST /api/config'])
})

test('A double activation starts one backup and reports progress and the verified filename', async t => {
  const fileName = 'PingDesk-manual-20260509-182347.db'
  const finish = Promise.withResolvers()
  t.after(() => finish.resolve())
  let reads = 0
  const { page, requests } = await settings(t, { width: 320, height: 740, scheme: 'dark', async respond({ path }) {
    if (path === start) return accepted
    if (path !== job) return
    if (++reads === 1) return { json: { id, status: 'running' } }
    await finish.promise
    return { json: { id, status: 'completed', fileName } }
  } })
  const action = manual(page)
  assert.equal(await action.getAttribute('type'), 'button')
  await Promise.all([
    page.waitForResponse('**' + job),
    action.evaluate(el => { el.click(); el.click() }),
  ])
  const status = page.getByRole('status').filter({ hasText: /creating and verifying backup/i })
  await status.waitFor()
  assert.ok(await action.isDisabled())
  assert.deepEqual(requests.find(r => r.path === start).req.postDataJSON(), {})
  await checkLayout(page, 'manual-backup-running')
  finish.resolve()
  await page.getByRole('status').filter({ hasText: 'Backup verified · ' + fileName }).waitFor()
  assert.deepEqual(calls(requests), ['POST ' + start, 'GET ' + job, 'GET ' + job])
  await checkLayout(page, 'manual-backup-completed')
  await checkAccessibility(page)
})

test('Check status retries only the failed read and exposes a failed backup', async t => {
  let reads = 0
  const { page, requests } = await settings(t, { clock: true, respond({ path }) {
    if (path === start) return accepted
    if (path !== job) return
    if (++reads === 1) return { status: 503, json: { error: 'Status unavailable' } }
    return { json: { id, status: 'failed', error: 'Backup verification failed.' } }
  } })
  await manual(page).press('Enter')
  const retry = button(page, 'Check status')
  await retry.waitFor()
  await page.clock.runFor(7000)
  assert.deepEqual(calls(requests), ['POST ' + start, 'GET ' + job])
  await retry.click()
  await page.getByRole('alert').filter({ hasText: /failed/i }).waitFor()
  await retry.waitFor({ state: 'hidden' })
  assert.deepEqual(calls(requests), ['POST ' + start, 'GET ' + job, 'GET ' + job])
})

test('An interrupted start request is never silently replayed', async t => {
  const { page, requests } = await settings(t, { clock: true, respond({ path }) {
    if (path === start) return 'abort'
  } })
  await manual(page).click()
  await page.getByRole('alert').waitFor()
  await page.clock.runFor(10000)
  assert.deepEqual(calls(requests), ['POST ' + start])
})
