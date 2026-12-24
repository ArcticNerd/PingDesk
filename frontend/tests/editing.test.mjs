import {test} from 'node:test'
import assert from 'node:assert/strict'
import {fixture,setupBrowser,snapshot,checkLayout,checkAccessibility} from './fixtures.mjs'

setupBrowser()
const button=(root,name)=>root.getByRole('button',{name,exact:true})
const dialog=page=>page.getByRole('dialog')
function save({path,req,state}){
  if(path!=='/api/config')return
  const cfg=req.postDataJSON()
  assert.equal(cfg.revision,state.config.revision)
  state.config={...cfg,revision:cfg.revision+1}
  return {json:state.config}
}
test('Enter in device name saves edits without changing pause or nested cadence',async t=>{
  const state=snapshot(['on'])
  state.config.devices[0].limits={interval:3,consecutive:7}
  const {page,requests}=await fixture(t,{state,respond:save})
  await button(page,'Edit Device 1').click()
  const name=dialog(page).getByLabel('Friendly name',{exact:false})
  await name.fill('Edge')
  await name.press('Enter')
  await button(page,'Edit Edge').waitFor()
  const device=state.config.devices[0]
  assert.deepEqual(device.limits,{interval:3,consecutive:7})
  assert.equal(device.paused,false)
  assert.equal(device.interval,0)
  assert.equal(requests.filter(r=>r.method==='POST').length,1)
  await button(page,'Edit Edge').click()
  await button(dialog(page),'Pause').click()
  await dialog(page).waitFor({state:'hidden'})
  assert.equal(state.config.devices[0].paused,true)
})
test('Activity is encoded, paginated and read only for a viewer',async t=>{
  const state=snapshot(['on'])
  state.role='Viewer'
  state.config.devices[0].info={url:'javascript:alert(1)',notes:'<script>unsafe</script>'}
  const {page,requests}=await fixture(t,{state,respond:({path,query})=>{
    if(path==='/api/activity')return {json:Array.from({length:query.before?1:100},(_,i)=>({
      seq:query.before?1:101-i,manual:true,at:state.serverTime,actor:'tester',note:query.before?'Earlier':'Note '+i
    }))}
  }})
  await button(page,'View Device 1').click()
  const modal=dialog(page)
  await modal.getByText('<script>unsafe</script>').waitFor()
  assert.equal(await modal.getByRole('link').count(),0)
  assert.equal(await modal.getByRole('textbox').count(),0)
  await button(modal,'Older entries').click()
  await modal.getByText('Earlier').waitFor()
  assert.equal(requests.at(-1).query.before,'2')
  assert.ok(requests.every(r=>r.method==='GET'))
})
test('Mobile operator bulk edits one field with revision-bound undo',async t=>{
  const state=snapshot(['on','on'])
  state.role='Operator'
  const before=structuredClone(state.config.devices)
  const {page}=await fixture(t,{state,respond:save,width:360,height:740})
  await button(page,'Select').click()
  await button(page,'Select filtered').click()
  await button(page,'Edit selected').click()
  const modal=dialog(page)
  await modal.getByRole('checkbox',{name:'Change location'}).check()
  await modal.getByRole('combobox',{name:'location',exact:true}).fill('Lab')
  assert.equal(await button(modal,'Remove devices').count(),0)
  await checkLayout(page,'bulk-edit')
  await checkAccessibility(page)
  await button(modal,'Apply changes').click()
  await button(page,'Undo bulk changes').waitFor()
  assert.deepEqual(state.config.devices,before.map(d=>({...d,info:{location:'Lab'}})))
  await button(page,'Undo bulk changes').click()
  await button(modal,'Undo change').click()
  await modal.waitFor({state:'hidden'})
  assert.deepEqual(state.config.devices,before)
})
