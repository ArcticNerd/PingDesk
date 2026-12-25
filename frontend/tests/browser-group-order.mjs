import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { setupBrowser, fixture, snapshot } from './fixtures.mjs'

setupBrowser()

// Interleave roots and children. Device 1 belongs to both sites, in priority order.
function sites(role = 'Admin') {
  const state = snapshot(['on', 'on', 'on', 'on'])
  state.role = role
  const { config } = state
  config.groups = [
    [100, 'East', 0], [101, 'North', 100], [102, 'West', 0],
    [103, 'Coast', 102], [104, 'South', 100], [105, 'Empty', 0],
  ].map(([id, name, parent]) => ({ id, name, parent, limits: null }))
  config.nextId = 106
  config.devices.forEach((d, i) => { d.groups = [[101, 103], [104], [103], []][i] })
  return state
}
const rail = page => page.getByRole('region', { name: 'Device groups' })
const group = (page, name) => rail(page).getByRole('button', { name: new RegExp('^' + name) })
const button = (page, name) => page.getByRole('button', { name, exact: true })
const sections = page => page.getByRole('heading', { level: 3 }).allTextContents()
const writes = requests => requests.filter(r => r.method === 'POST').map(r => [r.path, r.req.postDataJSON()])

function save({ path, req, state }) {
  if (path !== '/api/config') return
  const config = req.postDataJSON()
  state.config = { ...config, revision: config.revision + 1 }
  return { json: state.config }
}

function reordered(config, ids) {
  return { ...config, groups: ids.map(id => config.groups.find(g => g.id === id)) }
}

async function expectOrder(page, names) {
  const rows = rail(page).locator('.inv-group button[aria-pressed] span')
  const expected = ['All devices', 'Favourites', ...names, 'Ungrouped']
  for (const [i, name] of expected.entries()) {
    await rows.nth(i).and(rail(page).getByText(name, { exact: true })).waitFor()
  }
  assert.deepEqual(await rows.allTextContents(), expected)
}

test('Dragging a root moves its subtree in the rail and grouped Dashboard, including after reload', async t => {
  const state = sites()
  const expected = reordered(state.config, [102, 101, 100, 103, 104, 105])
  const { page, requests } = await fixture(t, { state, respond: save })
  await button(page, 'Group devices by site').click()
  await group(page, 'West').dragTo(group(page, 'East'))
  const order = ['West', 'Coast', 'East', 'North', 'South', 'Empty']
  await expectOrder(page, order)
  assert.deepEqual(await sections(page), ['West · 1', 'East · 2', 'Ungrouped · 1'])
  assert.deepEqual(writes(requests), [['/api/config', expected]])
  await page.reload()
  await expectOrder(page, order)
  assert.deepEqual(await sections(page), ['West · 1', 'East · 2', 'Ungrouped · 1'])
})

test('Operator can reorder siblings by keyboard and drag while viewing their parent', async t => {
  const state = sites('Operator')
  const original = state.config
  const { page, requests } = await fixture(t, { state, respond: save })
  await button(page, 'Group devices by site').click()
  await group(page, 'East').click()
  const north = group(page, 'North')
  await north.press('Alt+ArrowUp') // already first
  await north.press('Alt+ArrowDown')
  const moved = ['East', 'South', 'North', 'West', 'Coast', 'Empty']
  const initial = ['East', 'North', 'South', 'West', 'Coast', 'Empty']
  await expectOrder(page, moved)
  assert.deepEqual(await sections(page), ['South · 1', 'North · 1'])
  assert.ok(await north.evaluate(el => el === document.activeElement))
  await page.keyboard.press('Alt+ArrowUp')
  await expectOrder(page, initial)
  await group(page, 'South').dragTo(north)
  await expectOrder(page, moved)
  const swapped = reordered(original, [100, 104, 102, 103, 101, 105])
  assert.deepEqual(writes(requests), [
    ['/api/config', swapped],
    ['/api/config', { ...original, revision: 8 }],
    ['/api/config', { ...swapped, revision: 9 }],
  ])
})

test('Group drops cannot reparent, change devices or reorder fixed shortcuts', async t => {
  const state = sites()
  const { page, requests } = await fixture(t, { state, respond: save })
  const north = group(page, 'North')
  for (const name of ['Coast', 'West', 'All devices', 'Favourites', 'Ungrouped']) {
    await north.dragTo(group(page, name))
  }
  await north.dragTo(page.getByRole('article').first())
  await group(page, 'Ungrouped').press('Alt+ArrowUp')
  await group(page, 'Favourites').dragTo(group(page, 'East'))
  await group(page, 'Favourites').click()
  assert.equal(await page.getByRole('article').count(), 0)
  assert.deepEqual(writes(requests), [])
})

test('Viewer cannot drag or use group order shortcuts', async t => {
  const { page, requests } = await fixture(t, { state: sites('Viewer'), respond: save })
  const east = group(page, 'East')
  assert.equal(await east.evaluate(el => el.draggable), false)
  await east.press('Alt+ArrowDown')
  await east.dragTo(group(page, 'West'))
  await expectOrder(page, ['East', 'North', 'South', 'West', 'Coast', 'Empty'])
  assert.deepEqual(writes(requests), [])
})

test('A concurrent change refreshes the rail without retrying a stale move', async t => {
  const state = sites()
  const original = state.config
  const { page, requests } = await fixture(t, { state, respond({ path }) {
    if (path !== '/api/config') return
    const groups = [...original.groups.slice(0, -1), { id: 106, name: 'New site', parent: 0, limits: null }]
    state.config = { ...original, groups, revision: 8, nextId: 107 }
    return { status: 409, json: { error: 'Revision conflict' } }
  } })
  await group(page, 'Empty').press('Alt+ArrowUp')
  await page.getByRole('alert').filter({ hasText: /configuration changed/i }).waitFor()
  await expectOrder(page, ['East', 'North', 'South', 'West', 'Coast', 'New site'])
  assert.deepEqual(writes(requests), [['/api/config', reordered(original, [100, 101, 105, 103, 104, 102])]])
})
