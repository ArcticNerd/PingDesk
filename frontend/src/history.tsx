import {useEffect,useId,useRef,useState} from 'react'
import {useQuery} from '@tanstack/react-query'
import {ChartLine,ChevronLeft,ChevronRight,Download,RefreshCw} from 'lucide-react'
import {api} from './api'
import {useDesk} from './desk'
import {useReport} from './reports'
import {Feedback,InfoTip} from './ui'
import {ms} from './Chart'
import type {Device,HistoryRow} from './model'

const filters=['All pings','Network failures','Check errors','No reply or check error','Replies only','Above threshold']
interface View {through:string,from:number,to:number}
interface Cursor {beforeTime:string,beforeId:string}
export interface Filter {filter:string,threshold:number}
interface Props {
  device:Device
  from:number
  to:number
  current:boolean
  live:boolean
  frozen:boolean
  criteria:Filter
  change:(value:Filter)=>void
  onRange:(period:{from:number,to:number,pinned:boolean})=>void
  onInspect:(from:number,to:number)=>void
}

export function History({device,from,to,current,live,frozen,criteria,change,onRange,onInspect}:Props){
  const instance=useId()
  const {snapshot}=useDesk()
  const report=useReport()
  const [pinned,pin]=useState(!live||frozen)
  const [version,bump]=useState(0)
  const [cursors,setCursors]=useState<Cursor[]>([])
  const [draft,setDraft]=useState(String(criteria.threshold))
  const container=useRef<HTMLDivElement>(null)
  const view=useRef<View|null>(null)
  const page=cursors.length, cursor=cursors.at(-1)
  const {filter,threshold}=criteria
  const result=useQuery({
    queryKey:['history',instance,snapshot.config.revision,device.id,current,version,filter,threshold,page,cursor],
    gcTime:0,retry:false,refetchOnWindowFocus:false,refetchOnReconnect:false,
    queryFn:async({signal})=>{
      const abort=AbortSignal.any([signal,AbortSignal.timeout(60000)])
      const id=String(device.id)
      let period=view.current
      if(!period||!pinned){
        const bounds=await api<View>('history-limit?'+new URLSearchParams({id,from:String(from)}),undefined,abort)
        period={through:bounds.through,from:Math.max(from,bounds.from??from),to:Math.min(to,bounds.to??to)}
      }
      const args=new URLSearchParams({
        id,from:String(period.from),to:String(period.to),through:period.through,
        page:String(page),current:String(current),filter,threshold:String(threshold),...cursor
      })
      const rows=await api<HistoryRow[]>('history?'+args,undefined,abort)
      return {rows,period}
    }
  })
  const displayed=result.data
  useEffect(()=>{
    if(!displayed)return
    view.current=displayed.period
    const {from,to}=displayed.period
    onRange({from,to,pinned})
  },[displayed,pinned,onRange])

  // Never move a page under a reader or invalidate its cursor during a status poll.
  const previous=useRef(snapshot)
  useEffect(()=>{
    if(previous.current===snapshot)return
    previous.current=snapshot
    const box=container.current
    if(!box||pinned||document.hidden||result.isFetching||result.error||document.querySelector('dialog[open]'))return
    if(box.contains(document.activeElement)||window.scrollY>0||(box.querySelector('.tablebox')?.scrollTop??0)>0)return
    void result.refetch({cancelRefetch:false})
  },[snapshot])

  function refresh(){
    pin(true)
    view.current=null
    setCursors([])
    bump(v=>v+1)
  }
  function filterBy(next:Filter){
    view.current=displayed?.period??view.current
    setCursors([])
    change(next)
  }
  function setThreshold(input:HTMLInputElement){
    if(!input.checkValidity())return
    if(input.valueAsNumber!==threshold)filterBy({filter,threshold:input.valueAsNumber})
  }
  function turn(older:boolean){
    if(!displayed||result.isFetching)return
    pin(true)
    view.current=displayed.period
    const row=displayed.rows[49]
    // The cursor is the last displayed row, never the 51st sentinel.
    // Sequence IDs can exceed Number.MAX_SAFE_INTEGER.
    setCursors(older?[...cursors,{beforeTime:String(row[0]),beforeId:String(row[3])}]:cursors.slice(0,-1))
  }
  function exportView(){
    if(!displayed)return
    const {from,to}=displayed.period
    report({ids:[device.id],from,to,current,threshold,filter:filter==='All pings'?'':filter})
  }
  const rows=displayed?.rows.slice(0,50)??[]
  const pendingFilter=filter==='Above threshold'&&(!draft||Number(draft)!==threshold)
  return <div className="stack ping-history" ref={container}>
    <div className="row">
      <select aria-label="Filter pings" value={filter} onChange={e=>{setDraft(String(threshold));filterBy({...criteria,filter:e.target.value})}}>
        {filters.map(label=><option key={label}>{label}</option>)}
      </select>
      {filter==='Above threshold'&&<label className="row">Over (ms)
        <input type="number" value={draft} min="0" step="any" required onChange={e=>setDraft(e.target.value)}
          onBlur={e=>setThreshold(e.currentTarget)} onKeyDown={e=>{if(e.key==='Enter'){e.currentTarget.reportValidity();setThreshold(e.currentTarget)}}}/>
      </label>}
      <button onClick={refresh} disabled={result.isFetching}><RefreshCw/>Refresh history</button>
      <button className="primary" onClick={exportView} disabled={!displayed||pendingFilter||!!result.error}><Download/>Export report</button>
    </div>
    {pendingFilter&&<small>Showing readings over {threshold} ms. Type 0 or more and press Enter.</small>}
    {result.error?<Feedback error={result.error.message}/>:!displayed?<Feedback/>:<>
      <div className="row spread">
        <small>{rows.length?page*50+1+'–'+(page*50+rows.length):'0'} · Newest first · {pinned?'Fixed view':'Live'}</small>
        <div className="row">
          <button aria-label="Newer results" disabled={result.isFetching||page===0} onClick={()=>turn(false)}><ChevronLeft/>Newer</button>
          <span aria-live="polite">Page {page+1}</span>
          <button aria-label="Older results" disabled={result.isFetching||displayed.rows.length<=50} onClick={()=>turn(true)}>Older<ChevronRight/></button>
        </div>
      </div>
      {rows.length?<div className="tablebox" tabIndex={0} role="region" aria-label="Ping history results">
        <table>
          <thead><tr>{['Local date','Time · reading ID','Address','Response','Result','Inspect'].map(title=><th key={title} scope="col">{title}</th>)}</tr></thead>
          <tbody>{rows.map(([t,value,why,id,fraction,label,point])=>{
            const date=new Date(t*1000)
            const kind=why?(why==='DNS lookup failed'||why==='Local ping error'?'error':'off'):
              label==='Critical latency'?'critical':label==='High latency'?'warn':point.limits?'on':'hold'
            return <tr key={id}>
              <td>{date.toLocaleDateString()}</td><td>{date.toTimeString().slice(0,8)}{fraction} · #{id}</td>
              <td>{device.ip}</td><td>{ms(value)}</td>
              <td><strong className={'now-'+kind}>{label}</strong>
                <InfoTip label="Threshold details">
                  <p>{point.limits?`Warning ${point.limits.warn} ms · Critical ${point.limits.critical} ms`:'Unverified'}</p>
                  <p>{[point.basis,point.source].filter(Boolean).join(' · ')}</p>
                </InfoTip>
                {!point.limits&&<small>Unverified</small>}
              </td>
              <td><button onClick={()=>onInspect(t-120,Math.min(snapshot.serverTime,t+120))}><ChartLine/>View graph</button></td>
            </tr>
          })}</tbody>
        </table>
      </div>:<p>No matching pings in this period.</p>}
    </>}
  </div>
}
