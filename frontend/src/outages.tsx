import { useEffect, useId, useRef, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link, useNavigate } from 'react-router'
import { ChevronLeft, ChevronRight, Download, List, RefreshCw, GanttChart } from 'lucide-react'
import { api } from './api'
import { useDesk } from './desk'
import type { Device, Incident } from './model'
import { useReport } from './reports'
import { Feedback } from './ui'
import { local } from './Chart'
import './outages.css'

type Period = {from:number,to:number}
type Events = Period & {items:Incident[],total:number,truncated:boolean}
type View = Events & {devices:Device[],revision:number,loaded:number}
type DeviceProps = Period & {
  device:Device
  current:boolean
  live:boolean
  onInspect:(from:number,to:number)=>void
  onRange?:(period:Period & {pinned:boolean})=>void
}
type Props = Period & {
  devices:Device[]
  group?:number
  detail?:DeviceProps
}
const day=86400
const lifetime=15*60*1000
const number=(v:number)=>v.toLocaleString('en-US')

function time(t:number,ms?:number|null) {
  const d=new Date(t*1000)
  return d.toLocaleDateString()+' '+d.toTimeString().slice(0,8)+(ms==null?'':'.'+String(ms).padStart(3,'0'))
}

function duration(ms:number|null) {
  if (ms==null) return 'Unknown'
  if (ms<1000) return ms+' ms'
  const s=ms/1000
  return [Math.floor(s/day),Math.floor(s/3600)%24,Math.floor(s/60)%60,Number((s%60).toFixed(3))]
    .map((n,i)=>n ? n+['d','h','m','s'][i] : '').filter(Boolean).join(' ')
}

export function OutagePage() {
  const {snapshot:{config,serverTime},prefs}=useDesk()
  const [group,choose]=useState(0)
  const [period,setPeriod]=useState(day)
  const lookup=new Map(config.groups.map(g=>[g.id,g]))
  const options=[...config.groups.map(g=>[g.id,(g.parent?lookup.get(g.parent)?.name+' / ':'')+g.name] as const)]
  const periods=[[3600,'Last hour'],[21600,'Last 6 hours'],[day,'Last 24 hours'],[day*7,'Last 7 days'],[day*30,'Last 30 days']] as const
  const limit=day*config.keep, len=period===-1?limit:Math.min(limit,period)
  const missing=group>0 && !lookup.has(group)
  const favs=new Set(prefs.favs)
  const devices=config.devices.filter(d=>group===0 || (group===-1 ? favs.has(d.id) : group===-2 ? !d.groups.length :
    d.groups.some(id=>id===group || lookup.get(id)?.parent===group)))
  return <section className="panel stack outage-page">
    <div className="row">
      <h2>Group outages</h2>
      <select aria-label="Outage group" value={group} onChange={e=>choose(Number(e.target.value))}>
        <option value={0}>All devices</option>
        <option value={-1}>Favourites</option>
        {missing && <option value={group}>Unavailable group</option>}
        {options.map(([id,name])=><option key={id} value={id}>{name}</option>)}
        <option value={-2}>Ungrouped</option>
      </select>
      <select aria-label="Outage period" value={period>limit?-1:period} onChange={e=>setPeriod(Number(e.target.value))}>
        {periods.filter(([n])=>n<=limit).map(([n,label])=><option key={n} value={n}>{label}</option>)}
        <option value={-1}>Full history</option>
      </select>
    </div>
    {missing ? <p role="alert">This group no longer exists. Choose another group.</p> :
      <Browser key={group+'-'+period} group={group} devices={devices} from={serverTime-len+1} to={serverTime}/>}
  </section>
}

export function Outages(props:DeviceProps) {
  return <Browser devices={[props.device]} detail={props} from={props.from} to={props.to}/>
}

function expired(view:View,revision:number) {
  return view.revision!==revision || performance.now()-view.loaded>=lifetime
}

function Browser({devices,from,to,group,detail}:Props) {
  const {snapshot}=useDesk()
  const report=useReport(), navigate=useNavigate()
  const [timeline,setTimeline]=useState(false)
  const [page,setPage]=useState(0)
  const [pinned,pin]=useState<View>()
  const [generation,renew]=useState(0)
  const [,tick]=useState(0)
  const revision=snapshot.config.revision
  // Each browser owns exactly one bounded events response. Filters remount the
  // browser. Pagination and timeline switches never start another events read.
  const scope=useId()
  const query=useQuery({
    queryKey:['outages',scope,generation],gcTime:0,staleTime:Infinity,retry:false,
    refetchOnWindowFocus:false,refetchOnReconnect:false,
    queryFn:async({signal}):Promise<View>=>{
      const args=new URLSearchParams({details:'true',ids:devices.map(d=>d.id).join(','),from:String(from),to:String(to)})
      const data=devices.length ? await api<Events>('events?'+args,undefined,AbortSignal.any([signal,AbortSignal.timeout(40000)])) :
        {from,to,items:[],total:0,truncated:false}
      return {...data,devices,revision,loaded:performance.now()}
    }
  })
  const view=pinned ?? query.data
  const outdated=view && expired(view,revision)
  const seen=useRef(snapshot)
  useEffect(()=>{
    if (snapshot===seen.current) return
    seen.current=snapshot
    if (detail?.live && !pinned && !outdated && !document.hidden && !query.isFetching)
      void query.refetch({cancelRefetch:false})
  },[snapshot])
  useEffect(()=>{
    if (!view || outdated) return
    const timer=setTimeout(()=>tick(n=>n+1),Math.max(1,lifetime-(performance.now()-view.loaded)+1))
    return ()=>clearTimeout(timer)
  },[view,outdated])
  useEffect(()=>{
    if (view) detail?.onRange?.({from:view.from,to:view.to,pinned:!!pinned})
  },[view?.from,view?.to,!!pinned,detail?.onRange])

  function refresh() {
    setPage(0)
    pin(undefined)
    renew(g=>g+1)
  }
  const reload=<button onClick={refresh}><RefreshCw/>Refresh</button>
  if (!view) return <Feedback error={query.error?.message} retry={refresh}/>
  if (outdated) return <div className="row" role="status">Outage snapshot expired. {reload}</div>
  const names=new Map(view.devices.map(d=>[d.id,d.name]))
  const length=timeline?view.devices.length:view.items.length
  const size=detail?50:12, start=page*size
  const clipped=view.truncated || view.total>view.items.length
  function check() {
    if (!view || expired(view,revision)) {
      tick(n=>n+1)
      return false
    }
    return true
  }
  function go(next:number) {
    if (!check()) return
    pin(view)
    setPage(next)
  }
  function inspect(row:Incident) {
    if (!check()) return
    const end=row.z ?? row.ended ?? snapshot.serverTime
    const a=Math.min(row.a,end)-120, z=Math.min(snapshot.serverTime,Math.max(row.a,end)+120)
    if (detail) detail.onInspect(a,z)
    else navigate('/devices/'+row.id+'?tab=graph&from='+a+'&to='+z)
  }
  return <div className="stack outage-list">
    <div className="row spread">
      <div className="row">
        {!detail && <>
          <button aria-pressed={!timeline} onClick={()=>{setTimeline(false);setPage(0)}}><List/>Outages</button>
          <button aria-pressed={timeline} onClick={()=>{setTimeline(true);setPage(0)}}><GanttChart/>Timeline</button>
        </>}
        {reload}
        <button disabled={!view.devices.length} onClick={()=>{
          if (check()) report({ids:view.devices.map(d=>d.id),from:view.from,to:view.to,
            current:detail?.current ?? false,format:'csv',csv:'outages',group})
        }}><Download/>Export</button>
      </div>
      <div className="row">
        <button disabled={!page} onClick={()=>go(page-1)}><ChevronLeft/>Previous</button>
        <span>Page {page+1} of {Math.max(1,Math.ceil(length/size))}</span>
        <button disabled={start+size>=length} onClick={()=>go(page+1)}>Next<ChevronRight/></button>
      </div>
    </div>
    {query.error && !pinned && <Feedback error={'Outage refresh failed · '+query.error.message} retry={refresh}/>}
    <div>
      <strong>{number(view.total)} {view.total===1?'interruption':'interruptions'}</strong>
      {!detail && ' · '+number(view.devices.length)+' devices'}
      {clipped && <span> · latest {number(view.items.length)} shown · narrow the period to see earlier events</span>}
      <small>{local(view.from)} – {local(view.to)} local{pinned?' · Pinned':''}</small>
    </div>
    {timeline ? <Timeline view={view} devices={view.devices.slice(start,start+size)} inspect={inspect}/> :
      !length ? <p>No outages in this period.</p> :
      <div className="tablebox" role="region" aria-label="Outage history" tabIndex={0}>
        <table>
          <thead><tr>{['Device','First failed check','Recovery','Full duration','Count','Reason','Graph'].map(label=>
            <th key={label} scope="col">{label}</th>)}</tr></thead>
          <tbody>{view.items.slice(start,start+size).map(row=>
            <tr key={row.key}>
              <td>{names.get(row.id)}</td>
              <td>{time(row.a,row.startMs)} · #{row.key}</td>
              <td>{row.ended!=null ? <>Monitoring stopped<small>{time(row.ended,row.endMs)}</small></> :
                row.z==null ? <strong className="danger">Ongoing</strong> : time(row.z,row.endMs)}</td>
              <td>{row.uncertain?'~':''}{duration(row.durationMs)}</td>
              <td>{number(row.lost)}<small>{row.legacyCount?'Legacy failed checks':'Network failures'}</small></td>
              <td>{row.why}{row.upstream && <small>Possible upstream · {row.upstream}</small>}</td>
              <td><button onClick={()=>inspect(row)}>Inspect</button></td>
            </tr>)}</tbody>
        </table>
      </div>}
    {view.items.some(row=>row.uncertain) && <small>~ indicates an estimated duration.</small>}
  </div>
}

function Timeline({view,devices,inspect}:{view:View,devices:Device[],inspect:(row:Incident)=>void}) {
  const {from,to}=view
  const tracks=new Map<number,Incident[]>(devices.map(d=>[d.id,[]]))
  for (const row of view.items) tracks.get(row.id)?.push(row)
  const position=(seconds:number)=>100*Math.min(1,Math.max(0,(seconds-from)/(to-from+1)))
  return <div className="stack">
    <div className="outage-timeline">
      <small>Local time</small><div className="row spread"><small>{local(from)}</small><small>{local(to)}</small></div>
      {devices.map(d=><div className="outage-track" key={d.id}>
        <Link title={d.name+' · '+d.ip} to={'/devices/'+d.id}>{d.name}</Link>
        <div>
          {tracks.get(d.id)!.map(row=>{
            const a=row.a+(row.startMs ?? 0)/1000, z=(row.z ?? row.ended ?? to+1)+(row.endMs ?? 0)/1000
            const x=position(Math.min(a,z)), width=position(Math.max(a,z))-x
            const label=d.name+' · '+time(row.a,row.startMs)+' · '+row.why+' · #'+row.key
            return <button key={row.key} onClick={()=>inspect(row)} aria-label={label} title={label}
              style={{left:'min(calc(100% - 5px),'+x+'%)',width:'max(5px,'+width+'%)'}}/>
          })}
        </div>
      </div>)}
    </div>
    <small>Bars mark interruptions. Unmarked periods can include gaps. Short events are widened for visibility.
      Select a bar to inspect its graph, or use the Outages table for individual events.</small>
  </div>
}
