import {createContext,useContext,useState,useEffect,type ReactNode,type FormEvent} from 'react'
import {useDesk} from './desk'
import {Dialog,Feedback,InfoTip} from './ui'
import {Activity,fields,safeLink} from './Activity'
import {Rules,readRules,changeInterval} from './rules'
import {effective,type Device,type Config,type Info} from './model'
import {groupTree,reorderGroups} from './groupOrder'
import './actions.css'

type Mode='add'|'edit'|'group'|'bulk'|'pauseAll'|'undo'|'activity'|'remove'|'deleteGroup'
type Draft={mode:Mode,ids:number[],base:Config,input?:string,groupId?:number}
interface Actions{
  add:(input?:string,groupId?:number)=>void
  edit:(device:Device)=>void
  group:(id:number)=>void
  bulk:(ids:number[])=>void
  pauseAll:()=>void
  undo:(()=>void)|null
}
const context=createContext<Actions|null>(null)
export function useActions(){return useContext(context)!}

export function ActionProvider({children}:{children:ReactNode}){
  const {snapshot:{config,role},locked,saving}=useDesk()
  const [draft,show]=useState<Draft>()
  const [undo,remember]=useState<{revision:number,devices:Device[]}>()
  const [notice,notify]=useState('')
  useEffect(()=>{
    if(!notice)return
    const timer=setTimeout(()=>notify(''),4000)
    return ()=>clearTimeout(timer)
  },[notice])
  function open(mode:Mode,ids:number[]=[],input='',groupId=0){
    if(mode!=='activity'&&(locked||saving||role==='Viewer'))return
    show({mode,ids,base:config,input,groupId})
  }
  const value:Actions={
    add:(input,groupId)=>open('add',[],input,groupId),group:id=>open('group',[id]),
    edit:d=>open(role==='Viewer'||locked?'activity':'edit',[d.id]),bulk:ids=>open('bulk',ids),
    pauseAll:()=>open('pauseAll'),undo:undo?.revision===config.revision?()=>open('undo'):null,
  }
  return <context.Provider value={value}>
    {children}
    {notice&&<div className="toast" role="status">{notice}</div>}
    {draft&&<Editor key={draft.mode} draft={draft} close={()=>show(undefined)} switchTo={mode=>show({...draft,mode})}
      restore={undo?.devices} done={(revision,bulk)=>{
        remember(bulk?{revision,devices:draft.base.devices}:undefined)
        show(undefined);notify('Configuration saved')
      }}/>}
  </context.Provider>
}

type EditorProps={draft:Draft,close:()=>void,switchTo:(mode:Mode)=>void,restore?:Device[],done:(revision:number,bulk:boolean)=>void}
function Editor({draft,close,switchTo,restore,done}:EditorProps){
  const {snapshot,save,locked,saving}=useDesk()
  const {mode,base,ids}=draft
  const admin=snapshot.role==='Admin'
  const devices=base.devices.filter(d=>ids.includes(d.id)), device=devices[0]
  const group=mode==='group'||mode==='deleteGroup'?base.groups.find(g=>g.id===ids[0]):undefined
  const siblings=group?base.groups.filter(g=>(g.parent||0)===(group.parent||0)):[]
  const [position,setPosition]=useState(()=>group?siblings.indexOf(group):-1)
  const [groupParent,setGroupParent]=useState(group?.parent||0)
  const groupOptions=groupTree(base.groups)
  const [paste,setPaste]=useState(/[,\n\t]/.test(draft.input||''))
  const [address,setAddress]=useState(draft.input||'')
  const [error,fail]=useState('')
  const [operation,choose]=useState('edit')
  const [checked,check]=useState<string[]>([])
  const stale=base.revision!==snapshot.config.revision
  const stop=!base.devices.every(d=>d.paused)
  const isBulk=mode==='bulk'
  const destructive=mode==='remove'||mode==='deleteGroup'
  const title={
    edit:'Device settings',add:paste?'Add multiple devices':'Add device',activity:'Notes & activity',
    group:group?'Edit group':'New group',bulk:'Edit '+ids.length+' selected devices',
    pauseAll:(stop?'Pause':'Resume')+' all devices?',undo:'Undo last bulk change?',
    remove:'Remove '+ids.length+' device'+(ids.length===1?'':'s')+'?',deleteGroup:'Delete group?'
  }[mode]
  const label={edit:'Save changes',add:paste?'Add devices':'Start monitoring',activity:'',
    group:group?'Save group':'Create group',bulk:'Apply changes',pauseAll:stop?'Pause all':'Resume all',
    undo:'Undo change',remove:'Remove permanently',deleteGroup:'Delete group'}[mode]
  const closeSafe=()=>{if(!saving)close()}
  if(mode==='activity')return <Dialog title={title+' · '+device.name} close={close}>
    <Activity device={device}/>
    {snapshot.role!=='Viewer'&&!locked&&<button onClick={()=>switchTo('edit')}>Back to device</button>}
  </Dialog>
  async function submit(e:FormEvent<HTMLFormElement>){
    e.preventDefault()
    if(saving||locked||stale||snapshot.role==='Viewer')return
    const f=new FormData(e.currentTarget)
    const text=(key:string)=>String(f.get(key)??'').trim()
    const next=structuredClone(base)
    const picked=next.devices.filter(d=>ids.includes(d.id))
    const groups=f.getAll('groups').map(Number)
    const parent=Number(f.get('parent'))
    const intent=(e.nativeEvent as SubmitEvent).submitter?.getAttribute('value')
    const unique=(a:number[])=>[...new Set(a)]
    try{
      if(mode==='undo'&&restore)next.devices=restore
      if(mode==='pauseAll')next.devices.forEach(d=>d.paused=stop)
      if(mode==='remove'){
        if(!admin)return
        next.devices=next.devices.filter(d=>!ids.includes(d.id))
        for(const d of next.devices)if(ids.includes(d.parent??0))d.parent=0
      }
      if(mode==='deleteGroup'&&group){
        next.groups=next.groups.filter(g=>g.id!==group.id)
        for(const g of next.groups)if(g.parent===group.id)g.parent=group.parent
        for(const d of next.devices)d.groups=d.groups.filter(id=>id!==group.id)
      }
      if(mode==='group'){
        const name=text('name')
        if(!name||base.groups.some(g=>g.id!==ids[0]&&g.name.toLowerCase()===name.toLowerCase()))return fail('Enter a unique group name.')
        if(parent&&group&&base.groups.some(g=>g.parent===group.id))return fail('Move the subgroups first.')
        const entry={id:group?.id??Math.max(0,...base.groups.map(g=>g.id))+1,name,parent,limits:readRules(f,group?.limits)}
        if(group){
          if(parent===(group.parent||0))next.groups=reorderGroups(next.groups,group.id,siblings[position].id)
          next.groups=next.groups.map(g=>g.id===group.id?{...g,...entry}:g)
        }else next.groups.push(entry)
      }
      if(mode==='edit'&&intent==='toggle'){
        picked[0].paused=!device.paused
      }else if(mode==='add'||mode==='edit'){
        const info=Object.fromEntries(fields.map(([key])=>[key,text(key)])) as Info
        if(info.url&&!safeLink(info.url))return fail('Enter an HTTP or HTTPS URL without credentials.')
        const details=Object.values(info).some(Boolean)?info:null
        const interval=Number(f.get('interval'))
        if(mode==='edit'){
          const d=picked[0]
          d.name=text('name')||d.ip
          d.info=details
          d.groups=unique([...d.groups.filter(id=>groups.includes(id)),...groups])
          d.parent=parent
          d.limits=readRules(f,d.limits)
          changeInterval(d,interval)
        }else{
          const rows=paste?address.split(/[\n,]+/).filter(v=>v.trim()).map(v=>v.trim().split(/\t|\s*#\s*|\s{2,}/).map(t=>t.trim())):[[address.trim(),text('name')]]
          if(!rows.length)return fail('Enter an address.')
          const seen=new Set(base.devices.map(d=>d.ip.toLowerCase()))
          let id=base.nextId
          for(const [ip,name,site] of rows.reverse()){
            if(!ip||ip.length>253)return fail('Enter an address of 1–253 characters.')
            if(seen.has(ip.toLowerCase()))return fail(ip+' is already in the list.')
            seen.add(ip.toLowerCase())
            const g=site?base.groups.find(x=>x.name.toLowerCase()===site.toLowerCase())?.id:Number(f.get('group'))
            if(g===undefined)return fail('Create the group “'+site+'” first.')
            if(name&&name!==ip&&name.length>96)return fail('Use a name of up to 96 characters.')
            next.devices.unshift({id:id++,name:name||ip,ip,parent,groups:g?[g]:[],paused:false,interval,info:details,limits:readRules(f)})
          }
        }
      }
      if(isBulk){
        const change=f.getAll('change')
        if(operation==='edit'&&!change.length)return fail('Check a field to change it.')
        if(['add','remove','replace'].includes(operation)&&!groups.length)return fail('Select at least one group.')
        for(const d of picked)switch(operation){
          case 'pause':case 'resume':d.paused=operation==='pause';break
          case 'add':d.groups=unique([...d.groups,...groups]);break
          case 'remove':d.groups=d.groups.filter(id=>!groups.includes(id));break
          case 'replace':d.groups=groups;break
          case 'clear':d.groups=[];break
          case 'edit':
            d.limits=readRules(f,d.limits,true)
            if(change.includes('interval'))changeInterval(d,Number(f.get('rule_interval')))
            if(change.includes('parent'))d.parent=parent
            for(const key of ['type','location'])if(change.includes(key)){
              const info={...d.info,[key]:text(key)}
              d.info=Object.values(info).some(Boolean)?info:null
            }
        }
      }
      const saved=await save(next)
      if(saved.revision===base.revision){close();return}
      done(saved.revision,isBulk)
    }catch(err){fail((err as Error).message)}
  }
  const members=<fieldset><legend>Groups</legend>{groupOptions.map(g=><label className="row" key={g.id}>
    <input type="checkbox" name="groups" value={g.id} defaultChecked={!isBulk&&device?.groups.includes(g.id)}/>{g.name}</label>)}
    {!base.groups.length&&<small>No groups configured</small>}</fieldset>
  const parents=base.devices.filter(d=>{
    let id=d.id
    while(id){if(ids.includes(id))return false;id=base.devices.find(p=>p.id===id)?.parent||0}
    return true
  })
  const parent=<label>Parent device<select disabled={isBulk&&!checked.includes("parent")} name="parent" defaultValue={isBulk?0:device?.parent??0}>
    <option value={0}>None</option>{parents.map(d=><option key={d.id} value={d.id}>{d.name} · {d.ip}</option>)}
  </select></label>
  const policy=device&&effective(base,device)
  return <Dialog wide={isBulk||mode==='edit'||mode==='add'} title={title} close={closeSafe}>
    <form onSubmit={submit} className="editor">
      {mode==='edit'&&<div className="row">
        <strong>{device.ip}</strong>
        <button type="button" onClick={()=>switchTo('activity')}>Notes &amp; activity</button>
        <button type="button" disabled={locked||saving||stale} onClick={e=>{const form=e.currentTarget.form!;form.requestSubmit(form.querySelector<HTMLButtonElement>('[value=toggle]')!)}}>{device.paused?'Resume':'Pause'}</button>
      </div>}
      {mode==='add'&&<>
        <div className="row">
          <button type="button" aria-pressed={!paste} onClick={()=>setPaste(false)}>Single device</button>
          <button type="button" aria-pressed={paste} onClick={()=>setPaste(true)}>Paste a list</button>
        </div>
        {paste?<><label>Device list<textarea rows={5} required aria-describedby="list-help" value={address} onChange={e=>setAddress(e.target.value)}/></label>
          <div className="row">
            <small className="grow" id="list-help">Enter one address per line or separate addresses with commas.</small>
            <InfoTip label="Show list formats">
              <p>For a friendly name, use <code>gateway.invalid # Gateway</code>.</p>
              <p>For spreadsheet rows, separate the address, name and existing group with tabs.</p>
              <code className="list-example">{'switch.invalid\tSwitch\tLab'}</code>
            </InfoTip>
          </div></>:
          <label>IP address or hostname<input required maxLength={253} value={address} onChange={e=>setAddress(e.target.value)}/></label>}
        <label>Group (optional)<select name="group" defaultValue={draft.groupId}>
          <option value={0}>No group</option>{groupOptions.map(g=><option value={g.id} key={g.id}>{g.name}</option>)}
        </select></label>
      </>}
      {(mode==='edit'||mode==='add')&&<>
        <div className="edit-grid">
          {!paste&&<label>Friendly name (optional)<input name="name" defaultValue={device?.name===device?.ip?'':device?.name} maxLength={96}/></label>}
          <label>Ping interval in seconds<input type="number" min={1} max={3600} name="interval" defaultValue={device?.interval||device?.limits?.interval||''} placeholder="Inherit"/></label>
          {parent}
        </div>
        {mode==='edit'&&members}
        <details><summary>Device information</summary>
          <div className="edit-grid">{fields.map(([key,label,max])=><label key={key}>{label}
            {key==='notes'?<textarea name={key} maxLength={max} defaultValue={device?.info?.notes}/>:
              <input name={key} type={key==='url'?'url':'text'} maxLength={max} list={key} defaultValue={device?.info?.[key]}/>}
          </label>)}</div>
          <small>Visible to all dashboard users. Keep credentials and tokens out of these fields.</small>
        </details>
        <Rules limits={device?.limits} device/>
        {policy&&<div className="row">Current limits <InfoTip label="Current limits">
          <strong>Saved settings before your edits</strong>
          <dl className="saved-limits">
            <div><dt>Warning latency</dt><dd>{policy.warn} ms</dd></div>
            <div><dt>Critical latency</dt><dd>{policy.critical} ms</dd></div>
            <div><dt>Warning loss</dt><dd>{policy.loss}%</dd></div>
            <div><dt>Critical loss</dt><dd>{policy.lossCritical}%</dd></div>
            <div><dt>Consecutive checks for alerts</dt><dd>{policy.consecutive}</dd></div>
            <div><dt>Misses before offline</dt><dd>{policy.misses}</dd></div>
            <div><dt>Ping timeout</dt><dd>{policy.timeout} ms</dd></div>
            <div><dt>Ping interval</dt><dd>{policy.interval} s</dd></div>
            <div><dt>Group priority</dt><dd>{device.groups.map(id=>base.groups.find(g=>g.id===id)?.name).join(' → ')||'None'}</dd></div>
          </dl>
        </InfoTip></div>}
      </>}
      {mode==='group'&&<>
        <label>Group name<input name="name" required maxLength={96} defaultValue={group?.name}/></label>
        <label>Parent group<select name="parent" value={groupParent} onChange={e=>setGroupParent(Number(e.target.value))}><option value={0}>Top level</option>
          {base.groups.filter(g=>!g.parent&&g.id!==group?.id).map(g=><option key={g.id} value={g.id}>{g.name}</option>)}
        </select></label>
        {group&&siblings.length>1&&groupParent===(group.parent||0)&&<div className="row" role="group" aria-label="Group order">
          <span className="grow" role="status">Position {position+1} of {siblings.length} · Shared order</span>
          <button type="button" disabled={position===0} onClick={()=>setPosition(position-1)}>Move up</button>
          <button type="button" disabled={position===siblings.length-1} onClick={()=>setPosition(position+1)}>Move down</button>
        </div>}
        <Rules limits={group?.limits}/>
      </>}
      {isBulk&&<>
        <label>Operation<select value={operation} onChange={e=>{check([]);choose(e.target.value)}}>
          <option value="edit">Edit selected fields</option><option value="pause">Pause</option><option value="resume">Resume</option>
          <option value="add">Add to groups</option><option value="remove">Remove from groups</option>
          <option value="replace">Replace all memberships</option><option value="clear">Clear all memberships</option>
        </select></label>
        {operation==='edit'&&<>
          <p>Only checked fields change. Clear a checked number to use the inherited value.</p>
          <Rules bulk/>
          <div className="edit-grid">{['parent','type','location'].map(key=><div key={key}>
            <label className="row"><input type="checkbox" name="change" value={key} onChange={e=>check(e.target.checked?[...checked,key]:checked.filter(k=>k!==key))}/>Change {key}</label>
            {key==='parent'?parent:<input disabled={!checked.includes(key)} aria-label={key} name={key} list={key} maxLength={key==='type'?60:120}/>}
          </div>)}</div>
        </>}
        {['add','remove','replace'].includes(operation)&&members}
      </>}
      {mode==='pauseAll'&&<p>This affects all {base.devices.length} devices, including hidden devices.</p>}
      {mode==='deleteGroup'&&<p>Removing {group?.name} keeps devices and their history. Subgroups move up one level.</p>}
      {mode==='remove'&&<p>This permanently removes history and activity for {devices.map(d=>d.name).join(', ')}. Child devices lose their parent. This cannot be undone.</p>}
      {(['type','location'] as const).map(key=><datalist id={key} key={key}>
        {[...new Set([...(key==='type'?['Router','Switch','Firewall','Access point','Server','Virtual machine','Workstation','Printer','Network storage','Camera','UPS','Internet connection']:[]),...base.devices.map(d=>d.info?.[key])])].filter(Boolean).map(v=><option key={v} value={v}/>)}
      </datalist>)}
      {(error||stale||locked)&&<Feedback error={locked?'Save status unknown. Reload before editing.':stale?'Configuration changed. Close and review the latest values before editing.':error}/>}
      <div className="row">
        {admin&&(mode==='edit'||isBulk)&&<button type="button" className="danger" onClick={()=>switchTo('remove')}>Remove devices</button>}
        {mode==='group'&&group&&<button type="button" className="danger" onClick={()=>switchTo('deleteGroup')}>Delete group</button>}
        <span className="grow"/><button type="button" onClick={closeSafe}>Cancel</button>
        <button disabled={locked||saving||stale} className={destructive?'danger':'primary'}>{saving?'Saving…':label}</button>
        {mode==='edit'&&<button hidden value="toggle" formNoValidate/>}
      </div>
    </form>
  </Dialog>
}
