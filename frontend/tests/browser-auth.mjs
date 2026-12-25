import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, checkAccessibility, checkLayout } from './fixtures.mjs'
import { randomUUID } from 'node:crypto'

setupBrowser()
const password = () => randomUUID()
const signIn = page => page.getByRole('button', { name: 'Sign in', exact: true })
const create = page => page.getByRole('button', { name: 'Create account', exact: true })
const passwordField = page => page.locator('input[type=password]').first()

test('Sign-in handles a rejected login, sends cookies on state, then clears access at sign-out', async t => {
  let logged = false, attempts = 0
  const session = {}
  const { page, requests } = await fixture(t, { session, respond({ path }) {
    if (path === '/api/who') return { json: { logged, setup: false, local: false } }
    if (path === '/api/login') {
      if (++attempts === 1) return { status: 400, json: { error: 'Check the username and password.' } }
      logged = true
      return 'session'
    }
    if (path === '/api/logout') {
      logged = false
      return 'session'
    }
  } })
  await signIn(page).waitFor()
  await checkLayout(page, 'login')
  await checkAccessibility(page)
  await page.getByText(/unencrypted/i).waitFor()
  assert.ok(!requests.some(r => r.path === '/api/state'))
  await page.getByLabel('Username').fill('tester')
  await passwordField(page).fill(password())
  await signIn(page).click()
  await page.getByRole('alert').filter({ hasText: 'Check the username' }).waitFor()
  assert.equal(attempts, 1)
  await passwordField(page).fill(password())
  await passwordField(page).press('Enter')
  const logout = page.getByRole('button', { name: 'Sign out' })
  await logout.waitFor()
  assert.match(session.cookie, /testSession=mock/)
  assert.equal(await page.evaluate(() => document.cookie), '')
  assert.equal(attempts, 2)
  await logout.click()
  await signIn(page).waitFor()
  assert.deepEqual(requests.filter(r => r.method === 'POST').map(r => r.path),
    ['/api/login', '/api/login', '/api/logout'])
  assert.equal(await page.getByRole('navigation').count(), 0)
})

test('Mobile setup rejects mismatched passwords locally and creates only one administrator', async t => {
  let created = false
  const { page, requests } = await fixture(t, { width: 360, height: 740, scheme: 'dark', respond({ path }) {
    if (path === '/api/who') return { json: { logged: created, setup: !created, local: false } }
    if (path === '/api/setup') {
      created = true
      return { json: { ok: true } }
    }
  } })
  await create(page).waitFor()
  await checkLayout(page, 'setup')
  await checkAccessibility(page)
  await page.getByLabel('Administrator username').fill('tester')
  const secret = password()
  await passwordField(page).fill(secret)
  const confirm = page.getByLabel('Confirm password')
  await confirm.fill(password())
  await create(page).click()
  await page.getByText(/passwords.*match/i).waitFor()
  assert.equal(requests.filter(r => r.method === 'POST').length, 0)
  await confirm.fill(secret)
  await create(page).click()
  await page.getByRole('button', { name: 'Sign out' }).waitFor()
  const writes = requests.filter(r => r.method === 'POST')
  assert.equal(writes.length, 1)
  assert.equal(writes[0].path, '/api/setup')
  const data = writes[0].req.postDataJSON()
  assert.equal(data.name, 'tester')
  assert.ok(data.password === secret)
  assert.ok(!('again' in data || 'confirm' in data))
})

test('A competing first administrator switches setup to login without resubmission', async t => {
  let setup = true
  const { page, requests } = await fixture(t, { logged: false, respond({ path }) {
    if (path === '/api/who') return { json: { logged: false, setup, local: false } }
    if (path === '/api/setup') {
      setup = false
      return { status: 403 }
    }
  } })
  const secret = password()
  await page.getByLabel('Administrator username').fill('tester')
  await passwordField(page).fill(secret)
  await page.getByLabel('Confirm password').fill(secret)
  await create(page).click()
  await signIn(page).waitFor()
  assert.equal(requests.filter(r => r.method === 'POST').length, 1)
  // Initial discovery, setup conflict verification and the new document after reload.
  assert.deepEqual(requests.map(r => r.path), ['/api/who', '/api/setup', '/api/who', '/api/who'])
  assert.ok(!(await passwordField(page).inputValue()))
})

test('An expired signed-in session returns to login on a state 401', async t => {
  let reads = 0
  const { page, requests } = await fixture(t, { respond({ path }) {
    if (path === '/api/who') return { json: { logged: reads < 2, setup: false, local: false } }
    if (path === '/api/state' && ++reads >= 2) return { status: 401 }
  } })
  await page.getByRole('button', { name: 'Refresh status' }).click()
  await signIn(page).waitFor()
  assert.equal(await page.getByRole('navigation').count(), 0)
  assert.equal(reads, 2)
  assert.ok(requests.every(r => r.method === 'GET'))
})

test('A lost sign-in response is reported as uncertain without replay', async t => {
  const { page, requests } = await fixture(t, { logged:false, respond({path}) {
    if (path === '/api/login') return 'abort'
  }})
  await page.getByLabel('Username').fill('tester')
  await passwordField(page).fill(password())
  await signIn(page).click()
  await page.getByRole('alert').filter({hasText:'Couldn’t confirm sign-in. Reload to check.'}).waitFor()
  assert.deepEqual(requests.map(r=>r.path),['/api/who','/api/login'])
})
