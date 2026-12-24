import {useEffect,useRef,useState} from 'react'
import {Link,useLocation,useParams,useSearchParams} from 'react-router'
import {useQuery} from '@tanstack/react-query'
import {ArrowLeft,CalendarDays,ChartLine,ChevronLeft,ChevronRight,Maximize2,Minimize2,X} from 'lucide-react'
import {api} from './api'
import {History,type Filter} from './history'
import {Outages} from './outages'
import {useReport} from './reports'
import {useActions} from './actions'
import {type Device,type Metric,type Series,effective} from './model'
import {useDesk} from './desk'
import {Dialog,Feedback} from './ui'
import {Chart,local,ms} from './Chart'
import {Timeline} from './Timeline'
import {RecordedStatus} from './RecordedStatus'
import './detail.css'

const day=86400
const presets=[[60,'1 min'],[300,'5 min'],[900,'15 min'],[3600,'1 h'],[21600,'6 h'],[day,'24 h'],[7*day,'7 d'],[30*day,'30 d']] as const
const statuses={on:'Online',warn:'Warning',critical:'Critical',upstream:'Upstream failure',off:'Offline',error:'Check error',stale:'Stale',hold:'Pending'}
const tabs={graph:'Graph',history:'Ping history',outages:'Outages',stats:'Statistics'}
type Tab=keyof typeof tabs
type Period={from:number,to:number}
type Selection={duration:number,end:number,tab:Tab,current:boolean,compare:number[],pin?:Period}

export function Detail(){
  const {id}=useParams(), location=useLocation()
  const {snapshot}=useDesk()
  const device=snapshot.config.devices.find(d=>d.id===Number(id))
  if(!device)return <section className="panel stack"><h2>Device unavailable</h2><Link to="/devices">All devices</Link></section>
  return <Viewer key={location.pathname+location.search} device={device}/>
}

function Viewer({device}:{device:Device}){
  const {snapshot,error}=useDesk(),{config,serverTime:now}=snapshot
  const {edit}=useActions()
  const report=useReport()
  const [listed,setListed]=useState<(Period&{pinned:boolean})|null>(null)
  const [refreshId,resetList]=useState(0)
  const [frozen,freeze]=useState(true)
  const [criteria,filter]=useState<Filter>({filter:'All pings',threshold:100})
  const [params]=useSearchParams()
  const [selection,select]=useState<Selection>(()=>{
    const a=Number(params.get('from')),z=Number(params.get('to'))
    const fixed=Number.isSafeInteger(a)&&Number.isSafeInteger(z)&&z>=a&&a>0&&a<=now&&z>=now-config.keep*day
    const end=fixed?Math.min(z,now):0
    const requested=params.get('tab')
    const tab=requested&&Object.hasOwn(tabs,requested)?requested as Tab:'graph'
    return {duration:fixed?end-Math.max(a,now-config.keep*day)+1:tab==='graph'?300:day,end,tab,current:false,compare:[]}
  })
  const [seeking,setSeeking]=useState(false)
  const [expanded,expand]=useState(false)
  const [dialog,setDialog]=useState<'period'|'compare'|null>(params.get('custom')==='1'?'period':null)
  const inspect=useRef(false), last=useRef(0)
  const {duration,end,current,tab,compare,pin}=selection
  const others=compare.flatMap(id=>config.devices.filter(d=>d.id===id))
  const devices=tab==='graph'?[device,...others]:[device]
  const stats=tab==='stats',ids=devices.map(d=>d.id)
  const lo=now-config.keep*day
  const to=end||now, from=Math.max(lo,to-duration+1)
  const expired=to<lo
  // Immediate playhead feedback, one cancellable read after movement settles.
  useEffect(()=>{
    if(!seeking)return
    const timer=setTimeout(()=>setSeeking(false),180)
    return ()=>clearTimeout(timer)
  },[seeking,duration,end])
  const recent=useRef(new Map<string,{at:number,rows:Series[]}>())
  const active=snapshot.stats[device.id], status=error?'Stale':device.paused?'Paused':active?statuses[active.kind]:'Pending'
  // One query owns all tracks. Never mix an old comparison or period with a new selection.
  const hasRead=useRef(new Set<string>())
  const series=useQuery({
    queryKey:seeking?['timeline-pending']:['period',config.revision,ids,tab,current,duration,end,pin],
    enabled:!seeking&&!expired&&(tab==='graph'||stats), gcTime:0,retry:false,refetchOnWindowFocus:false,refetchOnReconnect:false,
    queryFn:async({signal,queryKey})=>{
      const retire=new AbortController()
      const abort=AbortSignal.any([signal,retire.signal,AbortSignal.timeout(120000)])
      const step=Math.min(...devices.map(d=>effective(config,d).interval))
      const range=pin&&!hasRead.current.has(JSON.stringify(queryKey))?pin:{from,to}
      const slots=stats?1:Math.max(1,Math.min(devices.length>1?700:600,Math.ceil((range.to-range.from+1)/step)))
      last.current=performance.now()
      try{
        // Never cache an active tail where probes may still be in flight.
        const key=end&&end<=now-60&&!stats?JSON.stringify([config.revision,ids,current,range,slots]):''
        const cached=key&&recent.current.get(key)
        if(cached&&last.current-cached.at<30000)return cached.rows
        const rows:Series[]=[]
        for(let i=0;i<devices.length;i+=2){
          abort.throwIfAborted()
          const batch=await Promise.all(devices.slice(i,i+2).map(async d=>{
            const args=new URLSearchParams({id:String(d.id),from:String(range.from),to:String(range.to),slots:String(slots),stats:String(stats),current:String(current)})
            try{
              const s=await api<Series>('series?'+args,undefined,abort)
              if(!stats&&s.m.bins.length!==slots)throw Error('Unexpected number of graph buckets')
              return s
            }catch(e){abort.throwIfAborted();throw Error(d.name+' · '+(e as Error).message)}
          }))
          rows.push(...batch)
          if(rows.some(s=>s.from!==rows[0].from||s.to!==rows[0].to))throw Error('Comparison devices returned different periods. Refresh or choose a shorter period.')
        }
        abort.throwIfAborted()
        if(end&&(rows[0].to!==end||rows[0].from<range.from||rows[0].from>rows[0].to))
          throw Error('The selected period is no longer available. Choose a period in retained history.')
        hasRead.current=new Set([JSON.stringify(queryKey)])
        if(key&&rows.every(s=>s.outages.length<=500&&s.m.thresholds.length<=500)){
          const cache=recent.current
          cache.delete(key)
          cache.set(key,{at:performance.now(),rows})
          let tracks=0
          for(const entry of cache.values())tracks+=entry.rows.length
          for(const [old,entry] of cache){
            if(tracks<=8)break
            cache.delete(old)
            tracks-=entry.rows.length
          }
        }
        return rows
      }finally{retire.abort()}
    }
  })

  // Follow live state instead of running a separate polling loop. The active
  // request always gets to finish, even if its response takes several intervals.
  const seen=useRef(snapshot)
  useEffect(()=>{
    if(seen.current===snapshot)return
    seen.current=snapshot
    if(end||dialog||inspect.current||document.hidden||series.isFetching||tab!=='graph'&&!stats||document.querySelector('dialog[open]'))return
    if(duration<=day||(!stats&&performance.now()-last.current>=60000))void series.refetch({cancelRefetch:false})
  },[snapshot])
  useEffect(()=>{
    if(others.length!==compare.length)select(s=>({...s,compare:others.map(d=>d.id)}))
  },[others.length,compare.length])
  const primary=expired?undefined:series.data?.[0]
  const isList=tab==='history'||tab==='outages'
  const shown=primary??listed??{from,to}
  const pinned=end!==0||(listed?.pinned??(tab==='history'&&frozen))
  const listKey=[config.revision,tab,current,duration,end,refreshId].join('/')
  function exportView(format:'png'|'pdf'='pdf'){
    if(primary)report({ids,from:primary.from,to:primary.to,current,format,csv:stats?'summary':'combined'})
  }
  function change(patch:Partial<Selection>){
    inspect.current=false
    if(patch.tab===tab)return
    setSeeking(false)
    if(patch.current!==undefined&&listed?.pinned){
      patch={...patch,end:listed.to,duration:listed.to-listed.from+1}
    }
    if(patch.tab){
      filter({filter:'All pings',threshold:100})
      freeze(patch.tab==='history')
    }
    if(patch.end===0){
      freeze(false)
      resetList(n=>n+1)
    }
    setListed(null)
    select(s=>({...s,pin:undefined,...patch}))
    setDialog(null)
  }
  function seek(target:number,span:number){
    const next=target?Math.max(lo,Math.min(now,Math.round(target))):0
    const width=Math.max(1,Math.min(config.keep*day,Math.round(span)))
    if(next===end&&width===duration)return
    change({end:next,duration:width})
    setSeeking(next!==0)
  }
  function zoom(from:number,to:number){change({duration:to-from+1,end:to})}
  function onInspect(start:number,finish:number){
    const from=Math.max(lo,Math.min(now,start))
    const to=Math.max(from,Math.min(now,finish))
    change({tab:'graph',duration:to-from+1,end:to,compare:[]})
    window.scrollTo(0,0)
  }
  const listProps={device,from,to,current,live:!end,onInspect,onRange:setListed}
  function compareWith(ids:number[]){
    change({compare:ids,pin:primary?{from:primary.from,to:primary.to}:undefined})
  }
  return <div className="detail stack">
    <div className="row spread">
      <Link to="/devices" className="row"><ArrowLeft/> All devices</Link>
      <small>Last status update · {local(now)}</small>
    </div>
    <div className="row spread">
      <div className="stack detail-name">
        <h2>{device.name}</h2>
        <span className="muted">{device.ip} · ICMP every {effective(config,device).interval} s</span>
      </div>
      <div className="stack detail-name">Status now
        <strong className={'now-'+(error?'stale':active?.kind)}>{status}
          {active?.upstream?' · '+active.upstream:active?.why?' · '+active.why:''}</strong>
      </div>
      {active?.previous&&<div>Last reply · {ms(active.previousValue)}<br/><small>{local(active.previous)}</small></div>}
      <div className="row">
        <button onClick={()=>edit(device)}>{snapshot.role==='Viewer'?'Device information':'Device settings'}</button>
        {!isList&&<button disabled={!primary} className="primary" onClick={()=>exportView()}>Export report</button>}
        {tab==='graph'&&<>
          <button disabled={!primary} aria-label="Export graph as PNG" onClick={()=>exportView('png')}>PNG</button>
          <button disabled={config.devices.length<2} onClick={()=>setDialog('compare')}><ChartLine/>Compare{others.length?' ('+devices.length+')':''}</button>
          {!!others.length&&<button aria-label="Stop comparing" onClick={()=>compareWith([])}><X/></button>}
        </>}
      </div>
    </div>
    <section className="stack panel">
      <div className="row spread">
        <div className="row period-controls">
          {(Object.keys(tabs) as Tab[]).map(t=><button key={t} aria-pressed={tab===t} onClick={()=>change({tab:t})}>{tabs[t]}</button>)}
        </div>
        {tab!=='outages'&&<select aria-label="Thresholds for this view" value={current?'current':'historical'} onChange={e=>change({current:e.target.value==='current'})}>
          <option value="historical">Historical thresholds</option><option value="current">Current thresholds</option>
        </select>}
      </div>
      <div className="row period-controls">
        {tab!=='graph'&&presets.filter(([n])=>n<=day*config.keep).map(([n,label])=>
          <button key={n} aria-pressed={!end&&duration===n} onClick={()=>change({duration:n,end:0})}>{label}</button>)}
        <button aria-pressed={!!end} onClick={()=>setDialog('period')}><CalendarDays/>Custom</button>
        <button aria-label="Previous period" disabled={shown.from<=lo} onClick={()=>change({end:shown.from-1})}><ChevronLeft/></button>
        <button aria-label="Next period" disabled={!pinned} onClick={()=>change({end:shown.to+duration>=now?0:shown.to+duration})}><ChevronRight/></button>
        <button title="Select date and time" onClick={()=>setDialog('period')}>{local(shown.from)} – {local(shown.to)}</button>
        {tab!=='graph'&&<button aria-pressed={!pinned} onClick={()=>change({end:0})}>{pinned?'Go live':'Live'}</button>}
        {tab==='graph'&&<button className="icon" aria-label={expanded?'Restore panel':'Maximize panel'} onClick={()=>expand(!expanded)}>
          {expanded?<Minimize2/>:<Maximize2/>}
        </button>}
      </div>
      {tab==='graph'&&<Timeline key={[config.revision,device.id,current].join('/')} series={primary}
        from={shown.from} to={shown.to} duration={duration} live={!end} now={now} lo={lo}
        onSeek={seek} onLive={()=>change({end:0,duration:300})}/>}
      {expired&&<Feedback error="This selection is outside retained history. Choose another time or go live."/>}
      {series.error&&<Feedback error={'Period refresh failed · '+series.error.message} retry={()=>series.refetch({cancelRefetch:false})}/>}
      {!expired&&tab==='history'&&<History key={listKey} {...listProps} frozen={frozen} criteria={criteria} change={filter}/>}
      {!expired&&tab==='outages'&&<Outages key={listKey} {...listProps}/>}
      {!expired&&!isList&&series.isPending&&<div className={tab==='graph'?'loading-graph':''}><Feedback/></div>}
      {primary&&series.data&&<>
        <small>Period updated {new Date(series.dataUpdatedAt).toLocaleTimeString()} · Times shown in local time</small>
        {tab==='graph'?<>
          {!!end&&<RecordedStatus series={primary}/>}
          <div className={expanded?'plot-expanded':''}>
            <Chart png={()=>exportView('png')} devices={devices} series={series.data} zoom={zoom} inspect={v=>{inspect.current=v}}/>
          </div>
          {devices.length>1&&<h3>{device.name} · Primary device</h3>}
          <Summary series={primary}/>
        </>:<Statistics series={primary} current={current} tracking={active?.tracking}/>}
      </>}
    </section>
    {dialog==='period'&&<PeriodDialog initial={shown} lo={lo} now={now} close={()=>setDialog(null)} apply={zoom}/>}
    {dialog==='compare'&&<CompareDialog primary={device} selected={others} close={()=>setDialog(null)} apply={compareWith}/>}
  </div>
}

function CompareDialog({primary,selected,close,apply}:{primary:Device,selected:Device[],close:()=>void,apply:(ids:number[])=>void}){
  const {snapshot:{config}}=useDesk()
  const [q,search]=useState(''), [ids,choose]=useState(()=>selected.map(d=>d.id))
  const candidates=config.devices.filter(d=>d.id!==primary.id)
  const valid=candidates.filter(d=>ids.includes(d.id))
  const visible=candidates.filter(d=>(d.name+' '+d.ip).toLowerCase().includes(q.trim().toLowerCase()))
  return <Dialog title="Compare devices" close={close}>
    <form onSubmit={e=>{e.preventDefault();if(valid.length<8)apply(valid.map(d=>d.id))}}>
      <p>Primary device · <strong>{primary.name}</strong></p>
      <label>Find devices<input type="search" value={q} onChange={e=>search(e.target.value)} placeholder="Name or address"/></label>
      <div className="row spread"><span role="status">{valid.length+1} of 8 selected including primary</span>
        <button type="button" onClick={()=>choose([])} disabled={!ids.length}>Clear overlays</button>
      </div>
      <div className="overlay-list" role="group" aria-label="Overlay devices">
        {!visible.length&&'No matching devices'}
        {visible.map(d=><label className="row" key={d.id}>
          <input type="checkbox" checked={ids.includes(d.id)} value={d.id} disabled={!ids.includes(d.id)&&valid.length>=7}
            onChange={e=>choose(e.target.checked?[...ids,d.id]:ids.filter(id=>id!==d.id))}/>
          <span>{d.name} <small>{d.ip}</small></span>
        </label>)}
      </div>
      <button className="primary">Compare</button>
    </form>
  </Dialog>
}

function inputTime(seconds:number){
  const date=new Date(seconds*1000)
  return new Date(+date-date.getTimezoneOffset()*60000).toISOString().slice(0,19)
}
function PeriodDialog({initial,lo,now,close,apply}:{initial:Period,lo:number,now:number,close:()=>void,apply:(from:number,to:number)=>void}){
  const [origin]=useState(initial)
  const asInputs=(range:Period)=>({from:inputTime(range.from),to:inputTime(range.to)})
  const [values,edit]=useState(()=>asInputs(initial)), [error,fail]=useState('')
  function setRange(period:Period){edit(asInputs(period));fail('')}
  function localSeconds(k:keyof Period){
    const value=values[k]
    // Retain an unchanged instant through the repeated hour of a fall-back transition.
    if(value===inputTime(origin[k])||value+':00'===inputTime(origin[k]))return origin[k]
    const unix=+new Date(value)/1000
    return Number.isInteger(unix)&&inputTime(unix).slice(0,value.length)===value?unix:NaN
  }
  const midnight=new Date(now*1000);midnight.setHours(0,0,0,0)
  const today=+midnight/1000
  midnight.setDate(midnight.getDate()-1)
  return <Dialog title="Select history range" close={close}>
    <form onSubmit={e=>{
      e.preventDefault()
      const from=localSeconds('from'),to=localSeconds('to')
      if(!Number.isFinite(from+to)||from>=to||from<lo-1||to>now)return fail('Choose an ordered range within retained history.')
      apply(from,to)
    }}>
      <div className="row">
        <button type="button" onClick={()=>setRange({from:today,to:now})}>Today</button>
        <button type="button" onClick={()=>setRange({from:+midnight/1000,to:today-1})}>Yesterday</button>
        <button type="button" onClick={()=>setRange({from:lo,to:now})}>Full history</button>
      </div>
      {(['from','to'] as const).map(k=><label key={k}>{k==='from'?'From':'To'} · local time
        <input type="datetime-local" required step={1} value={values[k]}
          onChange={e=>edit({...values,[k]:e.target.value})}/>
      </label>)}
      <small>Available from {local(lo)} through {local(now)}.</small>
      {error&&<Feedback error={error}/>}
      <button className="primary">Show period</button>
    </form>
  </Dialog>
}

function percent(v:number|null|undefined){
  return v==null?'—':v>0&&v<.01?'<0.01%':v>99.99&&v<100?'>99.99%':Number(v.toFixed(2))+'%'
}
function coverage(m:Metric){return m.unknown||m.kind==='stale'?'Unknown':percent(m.coverage)}
function duration(seconds:number){
  const parts=[Math.floor(seconds/86400),Math.floor(seconds/3600)%24,Math.floor(seconds/60)%60,Number((seconds%60).toFixed(3))]
  return parts.map((v,i)=>v+['d','h','m','s'][i]).filter((_,i)=>parts[i]).join(' ')||'0s'
}
type Rows=[string,string|number][]
function Metrics({rows}:{rows:Rows}){
  return <dl>{rows.map(([title,value])=><div key={title}><dt>{title}</dt><dd>{value}</dd></div>)}</dl>
}
function Summary({series}:{series:Series}){
  const {m}=series
  return <div className="summary-values"><Metrics rows={[
    ['Last in period',ms(m.value)],['Average',ms(m.avg)],['Minimum',ms(m.min)],['Maximum',ms(m.max)],['Jitter',ms(m.jitter)],
    ['Packet loss',percent(m.loss)],['Packets',m.sent],['Network failures',m.lost],['Check errors',m.checkErrors],
    ['Skipped',m.skip],['Coverage',coverage(m)],['Outages',series.outageCount],['Estimated no-reply time',duration(m.downSecs)]
  ]}/></div>
}
function Statistics({series,current,tracking:p}:{series:Series,current:boolean,tracking?:Metric['tracking']}){
  const {m}=series
  const time=(n:number)=>n?local(n):'Pending'
  return <>
    <div className="detail-stats">
      <section><h3>Availability</h3><Metrics rows={[
        ['Coverage',coverage(m)],['Known slots',m.scheduled],['Skipped',m.skip],['Timestamp collisions',m.collisions],
        ['Pings sent',m.sent],['Replies',m.success],['Network failures',m.lost],['Check errors',m.checkErrors],
        ['Loss',percent(m.loss)],['Reply rate',percent(m.loss==null?null:100-m.loss)],['Jitter',ms(m.jitter)]
      ]}/></section>
      <section><h3>Response times</h3><Metrics rows={[
        ['Minimum',ms(m.min)],['Minimum at',m.minAt?local(m.minAt):'—'],['Average',ms(m.avg)],
        ['Median',ms(m.median)],['95th percentile',ms(m.p95)],['Maximum',ms(m.max)],['Maximum at',m.maxAt?local(m.maxAt):'—'],
        ['High latency',m.high-m.criticalCount],['Critical latency',m.criticalCount],['Unverified thresholds',m.unverified]
      ]}/></section>
      <section><h3>Interruptions</h3><Metrics rows={[
        ['Interruptions',series.outageCount],['Estimated no-reply time',duration(m.downSecs)],
        ['Longest interruption',series.longestMs==null?'Unknown':(series.estimated?'~':'')+duration(series.longestMs/1000)],
        ['Thresholds',current?'Current':'Historical']
      ]}/></section>
      {p&&<section><h3>Live scheduler</h3><Metrics rows={[
        ['Last scheduled',time(p.due)],['Last attempted',time(p.started)],['Last completed',time(p.completed)],
        ['Last saved probe start',time(p.saved)],['Start delay',ms(p.delayMs)],['Skipped since activation',p.skipped]
      ]}/></section>}
    </div>
    <h3>Thresholds</h3>
    {m.thresholds.map((rule,i)=><p key={i}>{rule.at?local(rule.at/1000):'Current'} · {rule.limits?rule.limits.warn+' / '+rule.limits.critical+' ms':'Unverified'} · {rule.source}</p>)}
    {!!m.unverified&&<small>Legacy readings have no verified thresholds. Choose Current thresholds to reclassify them.</small>}
    <small>Latency uses replies. Network failures increase loss. Skips and local errors reduce coverage. Pauses are excluded.
      Unknown coverage indicates incomplete scheduling history. Estimated no-reply time sums the configured intervals of network failures.</small>
  </>
}
