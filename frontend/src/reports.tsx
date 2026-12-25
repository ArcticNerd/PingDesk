import {createContext,useContext,useEffect,useRef,useState,type FormEvent,type ReactNode} from 'react'
import {useLocation,useNavigate} from 'react-router'
import {useQuery} from '@tanstack/react-query'
import {Download,FileText} from 'lucide-react'
import {api} from './api'
import {groupTree} from './groupOrder'
import {useDesk} from './desk'
import {Dialog,Feedback,InfoTip} from './ui'
import './reports.css'

interface Selection {
  ids:number[]
  from?:number
  to?:number
  current?:boolean
  format?:'pdf'|'both'|'csv'|'png'
  csv?:string
  filter?:string
  threshold?:number
  group?:number
  scope?:string
}
type Job={id:string,preview:boolean}
type Progress={state:string,name:string,message:string,error:string,progress:number}
const context=createContext<(s:Selection)=>void>(()=>{})
export const useReport=()=>useContext(context)
const day=86400
const sections=[
  ['summary','Summary statistics'],['graphs','Individual latency graphs'],['comparison','Combined comparison graph'],
  ['loss','Packet loss graphs'],['outages','Outage history'],['raw','Individual pings · latest 100 per device']
]
const layouts=[['combined','Combined pings · exact observations'],['individual','One file per device (ZIP)'],
  ['summary','Summary statistics'],['comparison','Compare devices by second'],['outages','Outage history']]
const formats=[['pdf','PDF report'],['csv','CSV data'],['both','PDF + CSV (ZIP)'],['png','PNG graph']]

function zone(input?:string){
  try{
    const id=new Intl.DateTimeFormat('en',{timeZone:input}).resolvedOptions().timeZone
    return /^[A-Za-z][A-Za-z0-9_+\/-]{0,63}$/.test(id)?id:''
  }catch{return ''}
}
function stamp(t:number){
  const date=new Date(t*1000)
  return new Date(+date-date.getTimezoneOffset()*60000).toISOString().slice(0,19)
}
function instant(value:string,original:number){
  if(value===stamp(original)||value+':00'===stamp(original))return original
  const unix=+new Date(value)/1000
  return Number.isFinite(unix)&&stamp(unix).slice(0,value.length)===value?unix:NaN
}

export function ReportProvider({children}:{children:ReactNode}){
  const navigate=useNavigate()
  const [selection,set]=useState<Selection>()
  const [visible,show]=useState(false)
  const [job,track]=useState<Job>()
  const [submitting,busy]=useState(false)
  const {pathname}=useLocation()
  const page=pathname==='/reports'
  function open(input:Selection){
    if(!job&&!submitting)set(input)
    show(true)
  }
  function close(){
    if(submitting)return
    show(false)
    if(!job)set(undefined)
  }
  return <context.Provider value={open}>
    {children}
    {page&&job&&<p>Export in progress.</p>}
    {job&&!visible&&<button className="primary resume-job" onClick={()=>show(true)}>View export</button>}
    {!selection&&(page||job||submitting)&&<div hidden={!page||!!job}><ReportForm key="page" input={{ids:[]}} start={j=>{track(j);show(true)}} busy={busy} submitting={submitting}/></div>}
    {selection&&<div hidden={!!job}>
      <Dialog active={!job} wide title="Export monitoring data" close={close}>
        <ReportForm input={selection} start={track} busy={busy} submitting={submitting}/>
      </Dialog>
    </div>}
    {job&&visible&&<ProgressDialog job={job} background={()=>show(false)}
      finish={()=>{track(undefined);show(false);set(undefined)}}
      again={()=>{if(!selection&&!page)navigate("/reports");track(undefined);show(!!selection)}}/>}
  </context.Provider>
}

type Props={input:Selection,start:(j:Job)=>void,busy:(on:boolean)=>void,submitting:boolean}
function ReportForm({input,start,busy,submitting}:Props){
  const {snapshot:{config,serverTime},prefs}=useDesk()
  const [opened]=useState(serverTime)
  const [catalog]=useState(()=>({devices:config.devices,groups:groupTree(config.groups),favs:prefs.favs}))
  const [local]=useState(()=>zone())
  const [mode,switchMode]=useState(local?'local':'utc')
  const [customZone,setCustomZone]=useState('')
  const [basis,setBasis]=useState(input.current?'current':'historical')
  const [error,fail]=useState('')
  const [search,find]=useState('')
  const [picked,pick]=useState(()=>input.ids.length?input.ids:config.devices.map(d=>d.id))
  const shown=input.from!=null&&input.to!=null
  const single=input.ids.length===1&&shown&&input.group==null
  const initialScope=input.scope??(input.group!=null?'group':single?'one':'selected')
  const [scope,setScope]=useState(initialScope)
  const [group,choose]=useState(input.group??0)
  const [period,change]=useState(shown?'shown':String(day))
  const [format,output]=useState<string>(input.format??'pdf')
  const [csv,layout]=useState(input.csv??'combined')
  const [filter,apply]=useState(!!input.filter&&input.filter!=='All pings')
  const [information,include]=useState(false)
  const [zones,suggest]=useState<string[]>([])
  const request=useRef(false)
  const {devices,groups}=catalog
  const {keep}=config
  const selected=devices.filter(d=>group===0||group===-1&&catalog.favs.includes(d.id)||group===-2&&!d.groups.length||
    d.groups.some(i=>i===group||groups.find(g=>g.id===i)?.parent===group))
  const ids=scope==='all'?devices.map(d=>d.id):scope==='group'?
    (input.group===group?input.ids:selected.map(d=>d.id)):scope==='one'?input.ids:picked
  const missing=picked.filter(id=>!devices.some(d=>d.id===id)).map(id=>({id,name:'Unavailable device #'+id,ip:''}))
  const visible=[...devices,...missing].filter(d=>(d.name+' '+d.ip).toLowerCase().includes(search.toLowerCase()))
  const pdf=format==='pdf'||format==='both', data=format==='csv'||format==='both'
  const initialFrom=input.from??opened-day+1,initialTo=input.to??opened
  const [dates,edit]=useState([stamp(initialFrom),stamp(initialTo)])
  const [from,to]=period==='full'?[0,0]:period==='custom'?[instant(dates[0],initialFrom),instant(dates[1],initialTo)]:
    period==='shown'?[initialFrom,initialTo]:[opened-Number(period)+1,opened]
  const valid=Number.isFinite(from+to)&&from<=to
  const timeZone=mode==='local'?local:mode==='utc'?'UTC':zone(customZone.trim())
  async function submit(event:FormEvent<HTMLFormElement>){
    event.preventDefault()
    if(request.current||submitting)return
    const f=new FormData(event.currentTarget)
    const preview=(event.nativeEvent as SubmitEvent).submitter?.getAttribute('value')==='preview'
    const parts=f.getAll('sections')
    if(!timeZone)return fail('Choose a time zone, such as America/Halifax.')
    if(!ids.length)return fail('Select at least one device.')
    if(ids.some(id=>!config.devices.some(d=>d.id===id)))return fail('A selected device is unavailable. Update the selection.')
    if(!valid)return fail('Select a valid range within retained history.')
    if(filter){
      if(format==='png')return fail('Clear the ping filter to export a PNG.')
      const fixes=[]
      if(pdf&&!parts.includes('raw'))fixes.push('Include Individual pings or clear the filter.')
      if(!preview&&data&&!['combined','individual'].includes(csv))
        fixes.push('Choose Combined pings or One file per device for CSV, or clear the filter.')
      if(fixes.length)return fail(fixes.join(' '))
    }
    if(pdf&&!parts.length)return fail('Choose at least one PDF section.')
    request.current=true;busy(true);fail('')
    try{
      const {id}=await api<{id:string}>('reports',{
        ids,from,to,fullHistory:period==='full',current:basis==='current',
        information:information&&format!=='png',scope,group:scope==='group'?group:0,range:period,
        format:preview?'pdf':format,csv,sections:parts,filter:filter?input.filter:'',threshold:input.threshold??100,timeZone
      },AbortSignal.timeout(30000))
      start({id,preview})
    }catch(e){fail((e as Error).message)}finally{request.current=false;busy(false)}
  }
  if(!devices.length)return <section className="panel">Add a device before creating a report.</section>
  return <form className="report" inert={submitting} onSubmit={submit}>
    <div className="report-columns">
      <section className="stack panel">
        <h2>Selection</h2>
        <label>Devices<select value={scope} onChange={e=>setScope(e.target.value)}>
          {single&&<option value="one">Current device · {devices.find(d=>d.id===input.ids[0])?.name}</option>}
          <option value="selected">Selected devices</option><option value="group">Group</option><option value="all">All devices</option>
        </select></label>
        {scope==='group'&&<label>Group<select value={group} onChange={e=>choose(+e.target.value)}>
          <option value={0}>All devices</option><option value={-1}>Favourites</option><option value={-2}>Ungrouped</option>
          {groups.map(g=><option value={g.id} key={g.id}>{g.name}</option>)}
        </select></label>}
        {scope==='selected'&&<>
          <div className="row">
            <input className="grow" aria-label="Find a device" type="search" placeholder="Find a device" value={search} onChange={e=>find(e.target.value)}/>
            <button type="button" onClick={()=>pick([...new Set([...picked,...visible.map(d=>d.id)])])}>Select visible</button>
            <button type="button" onClick={()=>pick([])}>Clear</button>
          </div>
          <div className="report-list">{visible.map(d=><label key={d.id} className="row">
            <input type="checkbox" checked={picked.includes(d.id)} onChange={e=>pick(e.target.checked?[...picked,d.id]:picked.filter(id=>id!==d.id))}/>
            <span>{d.name} <small>{d.ip}</small></span>
          </label>)}</div>
        </>}
        <strong>{ids.length} of {devices.length} selected</strong>
        <label>Time period<select value={period} onChange={e=>change(e.target.value)}>
          {shown&&<option value="shown">Period shown in dashboard</option>}
          {[[3600,'Last hour'],[day,'Last 24 hours'],[day*7,'Last 7 days'],[day*30,'Last 30 days']].map(([n,label])=>
            +n<=keep*day&&<option key={n} value={n}>{label}</option>)}
          <option value="full">Full history at export start</option><option value="custom">Custom</option>
        </select></label>
        {period==='custom'&&dates.map((value,i)=><label key={i}>{i?'To':'From'} · local time
          <input type="datetime-local" step={1} value={value} onChange={e=>edit(dates.map((v,k)=>k===i?e.target.value:v))}/>
        </label>)}
        {period!=='full'&&<small>{valid?
          stamp(from).replace('T',' ')+' – '+stamp(to).replace('T',' ')+' local':'Choose valid local dates.'}</small>}
        <label>Export time zone<select value={mode} onChange={e=>{
          switchMode(e.target.value)
          if(e.target.value==='custom'&&!zones.length)suggest(Intl.supportedValuesOf?.('timeZone')??[])
        }}>
          <option disabled={!local} value="local">Local · {local||'unavailable'}</option>
          <option value="utc">UTC</option><option value="custom">Custom</option>
        </select></label>
        <label hidden={mode!=='custom'}>Custom time zone<input name="customZone" value={customZone} onChange={e=>setCustomZone(e.target.value)} list="zones" maxLength={64} placeholder="America/Halifax"/></label>
        <datalist id="zones">{zones.map(z=><option key={z}>{z}</option>)}</datalist>
        {!local&&<small>Local time zone unavailable. UTC is the default.</small>}
        {local&&timeZone&&timeZone!==local&&<small>Files and previews use this zone. Enter dates in local time.</small>}
      </section>
      <section className="panel stack">
        <h2>Output</h2>
        <div className="row">
          <label className="grow">Latency thresholds<select name="basis" value={basis} onChange={e=>setBasis(e.target.value)}>
            <option value="historical">Historical thresholds</option><option value="current">Current thresholds</option>
          </select></label>
          <InfoTip label="About latency thresholds">{basis==='current'?'Uses limits in effect when you submit the report.':
            'Uses limits from the start of each ping. Older limits may be unknown.'} Outages stay as recorded.</InfoTip>
        </div>
        <label>Format<select value={format} onChange={e=>output(e.target.value)}>
          {formats.map(([v,l])=><option key={v} value={v}>{l}</option>)}
        </select></label>
        {data&&<div className="row">
          <label className="grow">CSV layout<select value={csv} onChange={e=>layout(e.target.value)}>
            {layouts.map(([v,l])=><option key={v} value={v}>{l}</option>)}
          </select></label>
          {csv==='comparison'&&<InfoTip label="About comparison CSV">Readings match in order within each UTC second.</InfoTip>}
          {csv==='combined'&&<InfoTip label="About combined pings">Keeps fractional seconds and reading IDs.</InfoTip>}
        </div>}
        {data&&csv==='comparison'&&<small>A blank means no matching reading.</small>}
        <fieldset hidden={!pdf}><legend>Include in PDF</legend>
          {sections.map(([v,l])=><label key={v} className="row"><input name="sections" type="checkbox" value={v} defaultChecked={v!=='raw'||filter}/>{l}</label>)}
        </fieldset>
        {format==='png'?<small>More than eight devices produces a ZIP of graphs.</small>:<>
          <label className="row"><input type="checkbox" checked={information} onChange={e=>include(e.target.checked)}/>Include device information and notes</label>
          {information&&<small>Includes management URLs and notes. Excludes activity.{data&&' CSV includes a separate device file in a ZIP.'}</small>}
        </>}
        {input.filter&&input.filter!=='All pings'&&<label className="row"><input type="checkbox" checked={filter} onChange={e=>apply(e.target.checked)}/>
          Filter individual readings · {input.filter}{input.filter==='Above threshold'?' '+input.threshold+' ms':''}</label>}
        <small>New readings may be included. Downloads expire after 15 minutes.</small>
      </section>
    </div>
    {error&&<Feedback error={error}/>}
    <div className="row report-buttons">
      {pdf&&<button value="preview" disabled={submitting}><FileText/>Preview PDF</button>}
      <button className="primary" disabled={submitting}><Download/>{submitting?'Submitting…':'Export report'}</button>
    </div>
  </form>
}

function ProgressDialog({job,background,again,finish}:{job:Job,background:()=>void,again:()=>void,finish:()=>void}){
  const path='reports/'+encodeURIComponent(job.id)
  const download=useRef<HTMLAnchorElement>(null)
  const [cancelling,cancel]=useState(false),[error,fail]=useState('')
  const result=useQuery({
    queryKey:['report',job.id],gcTime:0,enabled:!cancelling,
    queryFn:({signal})=>api<Progress>(path,undefined,AbortSignal.any([signal,AbortSignal.timeout(30000)])),
    refetchInterval:q=>q.state.error||['ready','failed','cancelled'].includes(q.state.data?.state??'')?false:1000,
    refetchIntervalInBackground:false
  })
  const info=result.data,ready=info?.state==='ready',failed=info?.state==='failed'||info?.state==='cancelled'
  const url='/api/'+path+'/file'
  useEffect(()=>{if(ready&&!job.preview)download.current?.click()},[ready,job.preview])
  async function stop(){
    cancel(true)
    try{await api(path+'/cancel',{},AbortSignal.timeout(30000));finish()}
    catch(e){fail((e as Error).message);cancel(false)}
  }
  return <Dialog wide={ready&&job.preview} title={ready?job.preview?'PDF preview':'Export ready':failed?'Export stopped':'Preparing export'}
      close={ready||failed?finish:background}>
    <div className="stack">
      {error&&<Feedback error={error}/>}
      {result.error?<Feedback error={result.error.message} retry={()=>result.refetch()}/>:
        failed?<Feedback error={info?.error||info?.state}/>:ready?<>
          {job.preview&&<iframe tabIndex={-1} title="PDF preview" className="preview" src={url+'?preview=true#navpanes=0&view=FitH'}/>}
          <p>{info.name} · Available for 15 minutes</p>
        </>:<>
          <progress max={100} value={info?.progress??0}/>
          <p role="status">{info?.message||'Queued'} · {info?.progress??0}%</p>
        </>}
      <div className="row">
        {ready||failed||result.error?<button onClick={again}>Edit options</button>:<>
          <button onClick={background}>Run in background</button>
          <button className="danger" disabled={cancelling} onClick={stop}>Cancel export</button>
        </>}
        {ready&&job.preview&&<a target="_blank" rel="noopener" href={url+'?preview=true'}>Open / print</a>}
        {ready&&<a href={url} ref={download} download>Download {job.preview?'PDF':'file'}</a>}
      </div>
    </div>
  </Dialog>
}
