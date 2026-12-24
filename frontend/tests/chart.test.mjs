import {test} from 'node:test'
import assert from 'node:assert/strict'
import {checkAccessibility,checkLayout,fixture,setupBrowser,snapshot} from './fixtures.mjs'

setupBrowser()
const button=(page,name)=>page.getByRole('button',{name,exact:true})
const graph=page=>page.getByRole('img',{name:/Latency in milliseconds/})
const series=requests=>requests.filter(r=>r.path==='/api/series').map(r=>r.query)

test('Fixed graph retains the period when status and scheduler change',async t=>{
  const state=snapshot(['on'])
  state.stats[1].tracking={skipped:7,due:state.serverTime,delayMs:27}
  const {page,requests}=await fixture(t,{hash:'#/devices/1',state})
  await graph(page).waitFor()
  await button(page,'Previous period').click()
  await graph(page).waitFor()
  const pinned=series(requests).at(-1)
  assert.equal(+pinned.to,state.serverTime-300)
  state.serverTime+=15
  Object.assign(state.stats[1],{kind:'off',why:'TimedOut'})
  await button(page,'Refresh status').click()
  await page.getByText('Offline · TimedOut').waitFor()
  assert.equal(series(requests).at(-1),pinned)
  await button(page,'Statistics').click()
  await page.getByText('Live scheduler').waitFor()
  await page.getByText('27 ms',{exact:true}).waitFor()
  assert.deepEqual(series(requests).at(-1),{...pinned,stats:'true',slots:'1'})
  await page.getByLabel('Thresholds for this view').selectOption('current')
  await page.getByText('Live scheduler').waitFor()
  assert.deepEqual(series(requests).at(-1),{...pinned,stats:'true',slots:'1',current:'true'})
})

test('Comparison retains range and IDs, disambiguates names and uses two readers',async t=>{
  const state=snapshot(Array(9).fill('on'))
  state.config.devices[1].name=state.config.devices[2].name='Repeat <edge>'
  let active=0,max=0
  const {page,requests}=await fixture(t,{hash:'#/devices/1',state,width:390,height:740,respond:async({path})=>{
    if(path!=='/api/series')return
    max=Math.max(max,++active)
    await new Promise(resolve=>setTimeout(resolve,30))
    active--
  }})
  await graph(page).waitFor()
  await button(page,'7 d').click()
  await graph(page).waitFor()
  const first=series(requests).at(-1)
  assert.equal(first.slots,'600')
  const start=series(requests).length
  await button(page,'Compare').click()
  const dialog=page.getByRole('dialog')
  const boxes=dialog.getByRole('checkbox')
  await dialog.getByRole('searchbox').fill('device2.invalid')
  await boxes.first().check()
  await dialog.getByRole('searchbox').fill('')
  for(let i=1;i<7;i++)await boxes.nth(i).check()
  assert.equal(await boxes.nth(7).isDisabled(),true)
  state.serverTime+=59
  await button(page,'Refresh status').evaluate(b=>b.click())
  await button(dialog,'Compare').click()
  await page.getByText('Device 1 · Primary device').waitFor()
  assert.equal(max,2)
  assert.deepEqual(series(requests).slice(start),Array.from({length:8},(_,i)=>({...first,id:String(i+1),slots:'700'})))
  await page.getByRole('slider',{name:'Inspect readings'}).press('Home')
  for(const i of [2,3])await page.locator('.keyboard-readout').getByText('Repeat <edge> · device'+i+'.invalid').waitFor()
  assert.equal(await page.locator('edge').count(),0)
  await checkLayout(page,'mobile-comparison')
  await checkAccessibility(page)
  await button(page,'Stop comparing').click()
  await graph(page).waitFor()
  assert.deepEqual(series(requests).at(-1),first)
})

test('A shifted comparison is rejected without displaying partial observations',async t=>{
  const {page}=await fixture(t,{hash:'#/devices/1',respond:({path,query:q,state})=>{
    if(path!=='/api/series'||q.id!=='2')return
    const m=state.stats[2]
    return {json:{from:+q.from+1,to:+q.to,m:{...m,bins:Array(+q.slots).fill(m.bins[0])}}}
  }})
  await graph(page).waitFor()
  await button(page,'Compare').click()
  const dialog=page.getByRole('dialog')
  await dialog.getByRole('checkbox').first().check()
  await button(dialog,'Compare').click()
  await page.getByText(/different periods/).waitFor()
  assert.equal(await graph(page).count(),0)
  await button(page,'Stop comparing').click()
  await graph(page).waitFor()
})
