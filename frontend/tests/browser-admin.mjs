import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { randomUUID } from 'node:crypto'
import { setupBrowser, fixture, checkAccessibility, checkLayout, snapshot } from './fixtures.mjs'

setupBrowser()
const button = (root, name) => root.getByRole('button', { name, exact:true })
const writes = requests => requests.filter(r => r.method === 'POST')

function configReply({path, req, state}) {
  if (path !== '/api/config') return
  const cfg = req.postDataJSON()
  if (cfg.revision !== state.config.revision) return { status:409, json:{error:'Revision conflict'} }
  state.config = {...cfg, revision:cfg.revision+1}
  return { json:state.config }
}

test('Retention requires confirmation and preserves nested overrides and the automatic backup setting', async t => {
  const state = snapshot()
  state.config.limits = { interval: 9, warn: 130, consecutive: 4 }
  state.config.automaticBackups = false
  const { page, requests } = await fixture(t, { state, hash:'#/settings', respond:configReply })
  const keep = page.getByLabel(/Keep ping history/i)
  await keep.fill('14')
  await checkLayout(page, 'admin-settings')
  await checkAccessibility(page)
  await page.getByText(/Reducing the limit permanently removes older history/).waitFor()
  let warning
  page.once('dialog', d => { warning = d.message(); return d.dismiss() })
  await button(page, 'Save changes').click()
  assert.match(warning, /Permanently remove records older than 14 days/)
  assert.equal(writes(requests).length, 0)
  page.once('dialog', d => d.accept())
  await Promise.all([page.waitForResponse('**/api/config'), button(page, 'Save changes').click()])
  assert.equal(writes(requests).length, 1)
  const payload = writes(requests)[0].req.postDataJSON()
  assert.equal(payload.revision, 7)
  assert.equal(payload.keep, 14)
  assert.equal(payload.automaticBackups, false)
  assert.equal(payload.interval, 5)
  assert.equal(payload.limit, 100)
  assert.deepEqual(payload.limits, {interval:9,warn:130,consecutive:4})
})

test('An ambiguous configuration write with failed verification blocks further saves', async t => {
  let failed = false
  const { page, requests } = await fixture(t, { hash:'#/settings', respond({path}) {
    if (path === '/api/config') {
      failed = true
      return 'abort'
    }
    if (failed && path === '/api/state') return {status:503, json:{error:'Unavailable'}}
  }})
  await page.getByLabel(/Default ping interval/i).fill('17')
  await button(page,'Save changes').click()
  await page.getByText(/Save status unknown/i).first().waitFor()
  assert.ok(await button(page,'Save changes').isDisabled())
  assert.equal(writes(requests).length, 1)
  assert.deepEqual(requests.map(r => r.path), ['/api/who','/api/state','/api/config','/api/state'])
})

test('Viewer changes only local display preferences', async t => {
  const state = {...snapshot(), role:'Viewer'}
  const { page, requests } = await fixture(t, { state, hash:'#/settings' })
  assert.equal(await page.getByLabel(/Default ping interval/i).count(), 0)
  await page.getByLabel('Dashboard layout').selectOption('Compact')
  await button(page,'Save changes').click()
  await page.reload()
  await page.getByLabel('Dashboard layout').waitFor()
  assert.equal(await page.getByLabel('Dashboard layout').inputValue(), 'Compact')
  assert.equal(writes(requests).length, 0)
})

for (const role of ['Admin', 'Operator', 'Viewer']) {
  test(role + ' opts into the bottom panel per user without a server write', async t => {
    const state = {...snapshot(), role}
    const { page, requests } = await fixture(t, { state, hash:'#/settings', width:role==='Viewer' ? 320 : 1366 })
    const panel = page.getByRole('checkbox', { name:'Open device details in a bottom panel', exact:true })
    assert.equal(await panel.isChecked(), false)
    await checkLayout(page, 'panel-preference-' + role)
    await panel.check()
    await page.reload()
    assert.equal(await panel.isChecked(), false, 'Requires Save changes')
    await panel.check()
    await button(page, 'Save changes').click()
    await page.getByText('Settings saved.').waitFor()
    await page.reload()
    assert.equal(await panel.isChecked(), true)
    const original = state.user
    state.user = 'another-user'
    await page.reload()
    assert.equal(await panel.isChecked(), false)
    state.user = original
    await page.reload()
    assert.equal(await panel.isChecked(), true)
    await panel.uncheck()
    await button(page, 'Save changes').click()
    await page.getByText('Settings saved.').waitFor()
    await page.reload()
    assert.equal(await panel.isChecked(), false)
    assert.equal(writes(requests).length, 0)
  })
}

test('Admin account operations send explicit actions, preserving passwords on role-only edits', async t => {
  const users = [{name:'tester',role:'Admin'}]
  const { page, requests } = await fixture(t, { hash:'#/settings', respond({path,method,req}) {
    if (path !== '/api/users') return
    if (method === 'GET') return {json:users}
    const {action,name,role} = req.postDataJSON()
    if (action === 'create') users.push({name,role})
    if (action === 'change-role') users.find(u => u.name === name).role = role
    if (action === 'remove') users.pop()
    return {json:{ok:true}}
  } })
  await button(page,'User accounts').click()
  const dialog = page.getByRole('dialog')
  await dialog.getByText(/Viewers browse and export.*Operators can also.*Admins manage/).waitFor()
  await button(dialog,'Add account').click()
  await dialog.getByLabel('Username').fill('reader')
  await dialog.locator('input[type=password]').fill(randomUUID())
  await button(dialog,'Save account').click()
  await dialog.getByText('reader',{exact:true}).waitFor()
  await checkLayout(page,'accounts')
  await checkAccessibility(page)
  await button(dialog,'Edit').last().click()
  await dialog.getByRole('combobox').selectOption('Operator')
  await button(dialog,'Save account').click()
  await dialog.getByText('Operator',{exact:true}).waitFor()
  await button(dialog,'Edit').last().click()
  await dialog.locator('input[type=password]').fill(randomUUID())
  await button(dialog,'Save account').click()
  await button(dialog,'Edit').last().click()
  await button(dialog,'Delete account').click()
  await button(dialog,'Remove').click()
  await button(dialog,'Add account').waitFor()
  const changes = writes(requests).map(r => r.req.postDataJSON())
  assert.deepEqual(changes.map(c => c.action), ['create','change-role','replace-password','remove'])
  assert.ok(changes.every(c => c.name === 'reader'))
  assert.equal(changes[0].role, 'Viewer')
  assert.equal(changes[1].role, 'Operator')
  assert.ok(!changes[1].password)
  assert.ok(!!changes[2].password)
})

test('System reports distinguish historical collision data from untracked live counters', async t => {
  const { page } = await fixture(t, { hash:'#/system' })
  await page.getByText('Synthetic build').waitFor({state:'attached'})
  assert.equal(await page.getByText(/Timestamp collisions/i).count(), 0)
  await checkLayout(page,'system')
  await checkAccessibility(page)
})

test('Enter in an operator name field saves the draft without pausing monitoring', async t => {
  const state = snapshot(['on','off'])
  state.role = 'Operator'
  state.config.devices[0].limits = {interval:11, warn:190}
  const { page, requests } = await fixture(t, { state, respond:configReply })
  await button(page, 'Edit Device 1').click()
  const dialog = page.getByRole('dialog')
  assert.equal(await button(dialog,'Remove devices').count(), 0)
  const input = dialog.getByLabel(/Friendly name/)
  await input.fill('Renamed')
  await Promise.all([page.waitForResponse('**/api/config'),input.press('Enter')])
  const payload = writes(requests)[0].req.postDataJSON()
  assert.equal(payload.revision, 7)
  assert.equal(payload.devices[0].paused, false)
  assert.equal(payload.devices[0].name, 'Renamed')
  assert.equal(payload.devices[0].interval, 0)
  assert.deepEqual(payload.devices[0].limits, {interval:11,warn:190})
})

test('Filtered bulk pause preserves hidden devices, then undo posts only the acknowledged revision', async t => {
  const state = snapshot(['on','on','on'])
  state.role = 'Operator'
  const { page, requests } = await fixture(t, {state, respond:configReply})
  await page.getByRole('searchbox').fill('Lab')
  await button(page,'Select').click()
  await button(page,'Select filtered').click()
  await button(page,'Edit selected').click()
  const dialog = page.getByRole('dialog')
  await dialog.getByText(/Only checked fields change.*inherited value/).waitFor()
  await checkLayout(page,'bulk')
  await checkAccessibility(page)
  await dialog.getByLabel('Operation').selectOption('pause')
  await button(dialog,'Apply changes').click()
  await button(page,'Undo bulk changes').click()
  assert.deepEqual(writes(requests)[0].req.postDataJSON().devices.map(d => d.paused),[true,false,true])
  await button(dialog,'Undo change').click()
  await dialog.waitFor({state:'hidden'})
  assert.deepEqual(writes(requests).map(r => r.req.postDataJSON().revision),[7,8])
  assert.deepEqual(state.config.devices.map(d => d.paused),[false,false,false])
})

test('Viewer can page activity and cannot post notes or edit devices', async t => {
  const state = {...snapshot(['on']),role:'Viewer'}
  state.config.devices[0].info = {url:'https://unit.invalid/',notes:'<rack> West'}
  const { page, requests } = await fixture(t, { state, width:360, height:740, respond({path,query}) {
    if (path === '/api/activity') {
      const entries = Array.from({length:query.before ? 1 : 100},(_,i) => ({
        at:state.serverTime-i, seq:(+query.before || 102)-i-1, actor:'operator', note:'Entry ' + i, manual:true,
      }))
      return {json:entries}
    }
  }})
  await button(page,'View Device 1').click()
  const dialog = page.getByRole('dialog')
  const link = dialog.getByRole('link', {name:/Open management/})
  assert.equal(await link.getAttribute('rel'), 'noopener noreferrer')
  await dialog.getByText('<rack> West').waitFor()
  assert.equal(await dialog.locator('rack').count(), 0)
  assert.equal(await button(dialog,'Add note').count(), 0)
  await button(dialog,'Older entries').click()
  await dialog.getByRole('article').nth(100).waitFor()
  assert.equal(requests.at(-1).query.before,'2')
  assert.equal(writes(requests).length,0)
  await page.keyboard.press('Escape')
  assert.equal(await button(page,'Add devices').count(),0)
  assert.equal(await button(page,'Pause all').count(),0)
})

test('An operator posts a single activity note and sees the refreshed feed', async t => {
  const state = {...snapshot(['on']),role:'Operator'}
  const entries = []
  const { page, requests } = await fixture(t, { state, respond({path,method,req}) {
    if (path !== '/api/activity') return
    if (method === 'GET') return { json:entries }
    entries.push({seq:1, actor:state.user,at:state.serverTime,note:req.postDataJSON().note,manual:true})
    return {json:{ok:true}}
  }})
  await button(page,'Edit Device 1').click()
  await button(page,'Notes & activity').click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('Add activity note').fill('Routine maintenance')
  await button(dialog,'Add note').click()
  await dialog.getByRole('article').getByText('Routine maintenance').waitFor()
  assert.deepEqual(writes(requests).map(r => r.req.postDataJSON()), [{id:1,note:'Routine maintenance'}])
})

test('A dashboard refresh during an edit marks its revision stale without posting', async t => {
  const { page, requests, state } = await fixture(t, {clock:true})
  await button(page,'Edit Device 1').click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel(/Friendly name/).fill('Working draft')
  state.config.revision++
  await page.clock.runFor(5500)
  await dialog.getByRole('alert').filter({hasText:/Configuration changed/i}).waitFor()
  assert.ok(await button(dialog,'Save changes').isDisabled())
  assert.equal(writes(requests).length,0)
})

test('Health dialog restores keyboard focus and keeps the unfinished settings draft', async t => {
  const { page, requests } = await fixture(t, {hash:'#/settings',width:390,height:740})
  const draft = page.getByLabel(/Default ping interval/i)
  await draft.fill('17')
  const opener = button(page,'Server health')
  await opener.press('Enter')
  const dialog = page.getByRole('dialog',{name:'System'})
  await dialog.getByRole('heading',{name:'Server health'}).waitFor()
  await checkAccessibility(page)
  await page.keyboard.press('Escape')
  await dialog.waitFor({state:'hidden'})
  assert.ok(await opener.evaluate(n => document.activeElement === n))
  assert.equal(await draft.inputValue(),'17')
  assert.equal(writes(requests).length,0)
})

test('Saved device limits and rule help stay separate from pending edits', async t => {
  const state = snapshot(['on'])
  state.role = 'Operator'
  state.config.groups.push({id:101, name:'Studio', parent:100, limits:{warn:125}})
  state.config.devices[0].groups = [101,100]
  const { page, requests } = await fixture(t, {state, width:360, height:740})
  await button(page,'Edit Device 1').click()
  const dialog = page.getByRole('dialog')
  await dialog.getByText('Advanced settings', {exact:true}).click()
  await dialog.getByLabel('Warning latency (ms)',{exact:true}).fill('155')
  await dialog.getByLabel(/Consecutive pings/).press('Tab')
  assert.ok(await button(dialog,'Consecutive checks').evaluate(el=>el===document.activeElement))
  await page.getByText(/default to 3 checks in a row/).waitFor()
  await dialog.getByLabel('Misses before offline').press('Tab')
  await page.getByText(/separate miss limit/).waitFor()
  await dialog.getByLabel('Ping timeout (ms)').press('Tab')
  await page.getByText(/each group, then its parent/).waitFor()
  await button(dialog,'How settings are chosen').press('Tab')
  assert.ok(await button(dialog,'Current limits').evaluate(el=>el===document.activeElement))
  await page.getByText('Saved settings before your edits').waitFor()
  const limits = page.locator('.saved-limits')
  assert.deepEqual(await limits.locator('dd').allTextContents(),
    ['125 ms','250 ms','5%','25%','3','3','2000 ms','5 s','Studio → Lab'])
  await checkLayout(page,'current-limits')
  await page.keyboard.press('Escape')
  await limits.waitFor({state:'hidden'})
  assert.equal(await dialog.getByLabel('Warning latency (ms)',{exact:true}).inputValue(),'155')
  assert.equal(writes(requests).length,0)
})

test('List format help gives examples without submitting pasted targets', async t => {
  const { page, requests } = await fixture(t, {respond:configReply})
  await button(page,'Add devices').click()
  const dialog=page.getByRole('dialog')
  await button(dialog,'Paste a list').click()
  await dialog.getByLabel('Device list').fill('gateway.invalid # Gateway\nswitch.invalid\tSwitch\tLab')
  await button(dialog,'Show list formats').hover()
  await page.getByText('gateway.invalid # Gateway',{exact:true}).waitFor()
  assert.equal(await page.locator('.list-example').textContent(),'switch.invalid\tSwitch\tLab')
  assert.equal(writes(requests).length,0)
  await button(dialog,'Add devices').click()
  await dialog.waitFor({state:'hidden'})
  const cfg=writes(requests)[0].req.postDataJSON()
  assert.deepEqual(cfg.devices.slice(0,2).map(d=>[d.name,d.groups]),[['Gateway',[]],['Switch',[100]]])
})

test('Backup details and stale settings explain what will be kept or discarded', async t => {
  const { page, requests, state } = await fixture(t, {hash:'#/settings',width:390,height:780})
  await page.getByText(/Turning this off keeps existing backups/).waitFor()
  await button(page,'Backup details').hover()
  await page.getByText(/week starts Monday.*Manual and upgrade backups/).waitFor()
  const interval=page.getByLabel(/Default ping interval/)
  await interval.fill('18')
  state.config.interval=12
  state.config.revision++
  await button(page,'Refresh status').click()
  await page.getByRole('alert').filter({hasText:'Reloading discards your edits.'}).waitFor()
  assert.ok(await button(page,'Save changes').isDisabled())
  assert.equal(await interval.inputValue(),'18')
  await button(page,'Reload settings').click()
  assert.equal(await interval.inputValue(),'12')
  assert.equal(writes(requests).length,0)
})
