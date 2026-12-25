import {useRef,useState,type FormEvent,type ReactNode} from 'react'
import {Navigate} from 'react-router'
import {useQuery} from '@tanstack/react-query'
import {Activity,Database,Download,History,LayoutGrid,RefreshCw,Save,Settings2,UserPlus,Users} from 'lucide-react'
import {api,ApiError} from './api'
import {useDesk} from './desk'
import {Dialog,Feedback,InfoTip} from './ui'
import {Rules,readRules} from './rules'
import type {Role} from './model'
import './admin.css'

function useAdminRead<T>(path:'users'|'health'){
  const {snapshot}=useDesk()
  return useQuery({
    queryKey:['admin',snapshot.user,path],
    enabled:snapshot.role==='Admin',
    gcTime:0,retry:false,refetchOnWindowFocus:false,refetchOnReconnect:false,
    queryFn:({signal})=>api<T>(path,undefined,AbortSignal.any([signal,AbortSignal.timeout(30000)]))
  })
}

export function Settings(){
  const {snapshot,prefs,updatePrefs,save,saving,locked}=useDesk()
  const admin=snapshot.role==='Admin'
  const [draft,reset]=useState(snapshot.config)
  const [error,fail]=useState(''), [message,notify]=useState('')
  const [accounts,open]=useState(false)
  const [health,showHealth]=useState(false)
  const stale=admin&&draft.revision!==snapshot.config.revision&&!saving
  function reload(){
    reset(snapshot.config)
    fail('')
    notify('Latest settings loaded.')
  }
  async function submit(e:FormEvent<HTMLFormElement>){
    e.preventDefault()
    if(stale||saving||locked)return
    const data=new FormData(e.currentTarget)
    fail('');notify('')
    try{
      if(admin){
        const keep=Number(data.get('keep'))
        if(keep<draft.keep&&!window.confirm('Permanently remove records older than '+keep+' days?')){
          notify('Retention unchanged. No changes saved.')
          return
        }
        const result=await save({...draft,keep,interval:Number(data.get('interval')),limit:Number(data.get('limit')),
          automaticBackups:data.has('automaticBackups'),limits:readRules(data,draft.limits)})
        reset(result)
      }
      updatePrefs({layout:String(data.get('layout')),typeIcons:data.has('typeIcons'),devicePanel:data.has('devicePanel')})
      notify('Settings saved.')
    }catch(e){fail((e as Error).message)}
  }
  return <div className="admin-layout">
    <form onSubmit={submit} onChange={()=>notify('')}>
      <section className="panel stack">
        <h2 className="row"><LayoutGrid/> Dashboard</h2>
        <div className="admin-columns">
          <label>Dashboard layout
            <select name="layout" defaultValue={prefs.layout}>
              {['Compact','Standard','Large','Table'].map(layout=><option key={layout}>{layout}</option>)}
            </select>
          </label>
          <label className="row"><input type="checkbox" name="typeIcons" defaultChecked={prefs.typeIcons}/>Show device type icons</label>
        </div>
        <div>
          <label className="row">
            <input type="checkbox" name="devicePanel" defaultChecked={prefs.devicePanel} aria-describedby="device-panel-help"/>
            <span className="grow">Open device details in a bottom panel</span>
          </label>
          <small id="device-panel-help">Applies to Dashboard and Devices. Small screens always open the full page.</small>
        </div>
        <small>These preferences apply to {snapshot.user} in this browser.</small>
      </section>
      {admin&&<section key={draft.revision} className="panel stack">
        <h2 className="row"><Settings2/> Server defaults</h2>
        <div className="admin-columns">
          <label>Default ping interval (seconds)<input type="number" name="interval" min="1" max="3600" required defaultValue={draft.interval}/></label>
          <label>High latency warning (ms)<input type="number" name="limit" min="1" max="10000" required defaultValue={draft.limit}/></label>
          <label>Keep ping history (days)<input type="number" name="keep" min="1" max="3650" required defaultValue={draft.keep}/></label>
        </div>
        <small>Readings older than this limit are automatically deleted. Reducing the limit permanently removes older history.</small>
        <Rules limits={draft.limits} server/>
        <div className="row">
          <label className="row"><input type="checkbox" name="automaticBackups" defaultChecked={draft.automaticBackups!==false} aria-describedby="backup-help"/>Automatic database backups</label>
          <InfoTip label="Backup details">The week starts Monday. Manual and upgrade backups still work when automatic backups are off.</InfoTip>
        </div>
        <small id="backup-help">Daily and weekly backups run after 02:00 server time when devices are configured.
          Turning this off keeps existing backups.</small>
      </section>}
      {stale&&<div className="row alert" role="alert">Settings changed elsewhere. Reloading discards your edits.
        <button type="button" onClick={reload}>Reload settings</button>
      </div>}
      {error&&<Feedback error={error}/>}
      <div className="row">
        <button type="submit" className="primary" disabled={stale||saving||locked}><Save/>{saving?'Saving…':'Save changes'}</button>
        <span role="status">{message}</span>
      </div>
    </form>
    <section className="panel stack">
      <h2 className="row"><Users/> Account</h2>
      <p><strong>{snapshot.user}</strong> · {snapshot.role}</p>
      {admin&&<>
        <button onClick={()=>open(true)}>User accounts</button>
        <button onClick={()=>showHealth(true)}><Activity/> Server health</button>
      </>}
      <small>{document.querySelector('meta[name="application-name"]')?.getAttribute('content')}</small>
    </section>
    {admin&&health&&<Dialog wide title="System" close={()=>showHealth(false)}><System/></Dialog>}
    {admin&&accounts&&<Accounts close={()=>open(false)}/>}
  </div>
}

interface Account {name:string,role:Role}
function Accounts({close}:{close:()=>void}){
  const users=useAdminRead<Account[]>('users')
  const [target,edit]=useState<Account|null>(null)
  const [message,notify]=useState('')
  function finish(message:string){
    notify(message)
    edit(null)
    void users.refetch({cancelRefetch:false})
  }
  return <Dialog title="User accounts" close={close}>
    <div className="stack">
      <small>Viewers browse and export. Operators can also add, edit and pause devices.
        Admins manage accounts, server defaults and removal.</small>
      {message&&<span role="status">{message}</span>}
      {users.isFetching||users.error?<Feedback error={users.error?.message} retry={()=>users.refetch()}/>:
        users.data?.map(user=><div className="row account-item" key={user.name}>
          <strong className="grow">{user.name}</strong><span>{user.role}</span>
          <button title={'Edit '+user.name} onClick={()=>edit(user)}>Edit</button>
        </div>)}
      <button className="primary" disabled={!!users.error||users.isFetching} onClick={()=>edit({name:'',role:'Viewer'})}><UserPlus/> Add account</button>
    </div>
    {target&&<AccountEditor target={target} close={()=>edit(null)} finish={finish}/>}
  </Dialog>
}

function AccountEditor({target,close,finish}:{target:Account,close:()=>void,finish:(message:string)=>void}){
  const {snapshot}=useDesk()
  const own=target.name.toLowerCase()===snapshot.user.toLowerCase()
  const [removing,remove]=useState(false),[error,fail]=useState(''),[pending,busy]=useState(false)
  const inFlight=useRef(false)
  async function submit(e:FormEvent<HTMLFormElement>){
    e.preventDefault()
    if(snapshot.role!=='Admin'||inFlight.current||own&&removing)return
    const data=new FormData(e.currentTarget)
    const name=target.name||String(data.get('name')),password=String(data.get('password')??'')
    const change=removing?{name,action:'remove'}:{
      name,role:own?'Admin':String(data.get('role')),password,
      action:target.name?(password?'replace-password':'change-role'):'create'
    }
    inFlight.current=true;busy(true);fail('')
    try{
      await api('users',change,AbortSignal.timeout(30000))
      if(own)window.location.reload()
      else finish(removing?'Account removed.':'Account saved.')
    }catch(e){
      if(e instanceof ApiError&&e.status<500&&e.status!==408)fail(e.message)
      else finish('Account update not confirmed. Review the account before trying again.')
    }finally{inFlight.current=false;busy(false)}
  }
  return <Dialog title={removing?'Remove account?':target.name?'Edit account':'Add account'} close={()=>{if(!pending)close()}}>
    <form onSubmit={submit}>
      {removing?<p>Remove <strong>{target.name}</strong> and end their active sessions?</p>:<>
        <label>Username<input name="name" defaultValue={target.name} readOnly={!!target.name} maxLength={48}
          pattern="[a-zA-Z0-9._\-]{1,48}" required autoComplete="off"/></label>
        <label>Access<select name="role" defaultValue={target.role}>
          {(own?['Admin']:['Viewer','Operator','Admin']).map(role=><option key={role}>{role}</option>)}
        </select></label>
        <label>{target.name?'New password (leave blank to keep)':'Password · 12 characters or longer'}
          <input type="password" name="password" minLength={12} maxLength={256} required={!target.name} autoComplete="new-password"/>
        </label>
        {own&&<small>Saving ends your current session. Sign in again to continue.</small>}
        {location.protocol==='http:'&&<small>HTTP is unencrypted. Enter credentials only on a trusted network.</small>}
      </>}
      {error&&<Feedback error={error}/>}
      <div className="row spread">
        <button type="submit" disabled={pending} className={removing?'danger':'primary'}>{removing?'Remove':'Save account'}</button>
        {target.name&&!own&&!removing&&<button type="button" disabled={pending} className="danger" onClick={()=>{fail('');remove(true)}}>Delete account</button>}
      </div>
    </form>
  </Dialog>
}

interface Health {
  scheduler:{attempts:number,completed:number,persisted:number,skipped:number,cancelled:number,
    collisionTracking:boolean,collisions:number,discarded:number,backlog:number,stale:number}
  retention?:{cutoff:number,lagSeconds:number}
  cleanup?:{finished:number,samples:number,incidents:number,preservedIds:number}|null
  exports?:{
    storageReady:boolean,storageMessage:string,graphicsReady:boolean,graphicsMessage:string
    usage?:{bytes:number,limit:number,pending:number,cleanupFailures:number}
    readers?:{active:number,timedOut:number,cancelled:number}
  }
  version:string,schema:number,build:string,size:number,last:number,automaticBackups:boolean
  backup:string|null,weeklyBackup:string|null,backupError:string|null,scheme:string,expires:string|null,folder:string
  lastAutomaticCopy?:{copyMs:number,verifyMs:number}|null
}

function Metric({label,value}:{label:string,value:ReactNode}){
  return <div className="health-item"><span className="muted">{label}</span><strong>{typeof value==='number'?value.toLocaleString():value}</strong></div>
}
const time=(seconds:number)=>new Date(seconds*1000).toLocaleString()
const mib=(bytes:number)=>(bytes/1048576).toLocaleString(undefined,{maximumFractionDigits:1})+' MiB'
const ready=(ok:boolean)=><span className={ok?'ready':'danger'}>{ok?'Ready':'Unavailable'}</span>

export function System(){
  const {snapshot}=useDesk()
  const query=useAdminRead<Health>('health')
  if(snapshot.role!=='Admin')return <Navigate to="/" replace/>
  const h=query.data
  if(!h||query.error)return <Feedback error={query.error?.message} retry={()=>query.refetch()}/>
  const {scheduler:s,retention:r,cleanup:c,exports:x,lastAutomaticCopy:copy}=h
  const fallback=h.automaticBackups===false?'None':'Pending'
  return <>
    <div className="row spread">
      <h2>Server health</h2>
      <button disabled={query.isFetching} onClick={()=>query.refetch()}><RefreshCw/> Refresh health</button>
    </div>
    <div className="health-grid">
      <section className="panel">
        <h3 className="row"><Activity/> Monitoring since startup</h3>
        <Metric label="Started" value={s.attempts}/>
        <Metric label="Completed" value={s.completed}/>
        <Metric label="Results saved" value={s.persisted}/>
        <Metric label="Skipped slots" value={s.skipped}/>
        <Metric label="Cancelled" value={s.cancelled}/>
        {s.collisionTracking===true&&<Metric label="Timestamp collisions" value={s.collisions}/>}
        <Metric label="Discarded after removal" value={s.discarded}/>
        <Metric label="Pending writes" value={s.backlog}/>
        <Metric label="Stale devices" value={s.stale}/>
      </section>
      <section className="panel">
        <h3 className="row"><Database/> Storage and service</h3>
        <Metric label="PingDesk version" value={h.version}/>
        <Metric label="Database schema" value={h.schema}/>
        <Metric label="Database size" value={mib(h.size)}/>
        <Metric label="Last write" value={h.last?time(h.last):'Waiting for a ping'}/>
        <Metric label="Automatic backups" value={h.automaticBackups===false?'Off':'On'}/>
        <Metric label="Daily backup" value={h.backup||fallback}/>
        <Metric label="Weekly backup" value={h.weeklyBackup||fallback}/>
        {copy&&<Metric label="Last automatic copy / check" value={copy.copyMs+' / '+copy.verifyMs+' ms'}/>}
        {h.backupError&&<p className="danger">{h.backupError}</p>}
        <Metric label="Connection" value={h.scheme==='http'?'HTTP (unencrypted)':'HTTPS'}/>
        {h.expires&&<Metric label="TLS certificate expires" value={h.expires}/>}
        <Metric label="Data directory" value={h.folder}/>
        <details><summary>Build identity</summary><code>{h.build}</code></details>
      </section>
      <section className="panel">
        <h3 className="row"><History/> History cleanup</h3>
        {r&&<>
          <Metric label="Current retention cutoff" value={time(r.cutoff)}/>
          <Metric label="Retention clock lag" value={r.lagSeconds.toLocaleString()+' s'}/>
          {r.lagSeconds>=60&&<p className="danger">Cleanup uses an earlier time to protect records after downtime or a clock change. Verify the server clock and review the offline retention procedure before advancing cleanup.</p>}
        </>}
        {c?<><Metric label="Last completed" value={time(c.finished)}/>
          <Metric label="Readings removed" value={c.samples}/>
          <Metric label="Incidents removed" value={c.incidents}/>
          {!!c.preservedIds&&<p className="danger">History preserved for {c.preservedIds} device IDs with missing or inconsistent removal records. Check the service log.</p>}
        </>:<p>Pending</p>}
      </section>
      <section className="panel">
        <h3 className="row"><Download/> Export readiness</h3>
        {x?<><Metric label="Export storage" value={ready(x.storageReady)}/>
          <small>{x.storageMessage}</small>
          <Metric label="PDF and PNG rendering" value={ready(x.graphicsReady)}/>
          <small>{x.graphicsMessage}</small>
          <Metric label="CSV" value={ready(x.storageReady)}/>
          {x.usage&&<>
            <Metric label="Export space in use" value={mib(x.usage.bytes)+' / '+mib(x.usage.limit)}/>
            <Metric label="Pending file cleanup" value={x.usage.pending}/>
            <Metric label="File cleanup failures" value={x.usage.cleanupFailures}/>
          </>}
          {x.readers&&<>
            <Metric label="Active history readers" value={x.readers.active}/>
            <Metric label="History timeouts" value={x.readers.timedOut}/>
            <Metric label="History cancellations" value={x.readers.cancelled}/>
          </>}
        </>:<small>Readiness information unavailable.</small>}
      </section>
    </div>
  </>
}
