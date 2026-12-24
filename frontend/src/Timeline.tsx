import {memo,useEffect,useId,useRef,useState} from 'react'
import type {KeyboardEvent,PointerEvent} from 'react'
import {Minus,Plus,Radio} from 'lucide-react'
import type {Bin,Series} from './model'
import {ms} from './Chart'
import './timeline.css'

type Props={
  series?:Series
  from:number
  to:number
  now:number
  lo:number
  duration:number
  live:boolean
  onSeek:(end:number,duration:number)=>void
  onLive:()=>void
}

const presets=[[60,'1 min'],[300,'5 min'],[900,'15 min'],[3600,'1 h'],[21600,'6 h'],
  [86400,'24 h'],[604800,'7 d'],[2592000,'30 d']] as const
const lanes=[
  ['l','Network failures','--red'],['p','Paused','--purple'],['skipped','Skipped','--muted'],
  ['errors','Check errors','--blue'],['unknown','Unknown coverage','--amber']
] as const
const pad=(n:number)=>String(n).padStart(2,'0')
function stamp(epoch:number) {
  const date=new Date(epoch*1000), offset=-date.getTimezoneOffset(), minutes=Math.abs(offset)
  return date.getFullYear()+'-'+pad(date.getMonth()+1)+'-'+pad(date.getDate())+' '+date.toTimeString().slice(0,8)+
    ' UTC'+(offset<0?'-':'+')+pad(Math.floor(minutes/60))+':'+pad(minutes%60)
}
function tick(epoch:number,span:number,midnight:boolean) {
  const date=new Date(epoch*1000)
  const day=date.toLocaleDateString(undefined,{month:'short',day:'numeric'})
  if(span>365*86400)return date.toLocaleDateString(undefined,{month:'short',year:'numeric'})
  if(span>3*86400)return day
  return midnight?day+' '+date.toTimeString().slice(0,5):date.toTimeString().slice(0,8)
}
const empty=(b:Bin)=>!b.n&&!lanes.some(([k])=>b[k])
const uncertain=(o:Series['outages'][number])=>o.uncertain||o.durationMs==null||o.durationMs<=0
function evidence(bin:Bin,collisions:number) {
  const items:string[]=[]
  if(bin.n)items.push(bin.n+(bin.n===1?' reply · peak ':' replies · peak ')+ms(bin.peak))
  for(const [k,label] of lanes)if(bin[k])items.push((k==='skipped'&&collisions?'Skipped or colliding slots':label)+(k==='p'||k==='unknown'?'':' '+bin[k]))
  return items.join(' · ') || 'Empty bucket · no readings'
}

// Bucket boundaries invert floor((timestamp - from) * slots / span).
// The first observation time is not the time of the peak.
function describe(s:Series,t:number) {
  if(t<s.from || t>s.to)return 'Unqueried · outside loaded period'
  const span=s.to-s.from+1, bins=s.m.bins
  const i=Math.floor((t-s.from)*bins.length/span), b=bins[i]
  if(!b)return 'No readings'
  const a=s.from+Math.ceil(i*span/bins.length), z=s.from+Math.ceil((i+1)*span/bins.length)-1
  return 'Bucket '+stamp(a)+(a===z?'':' – '+stamp(z))+' · '+evidence(b,s.m.collisions)+
    (b.ts!=null?' · First observation '+stamp(b.ts):'')
}

// Batch marks into one SVG path per lane, including for a 10,000-row response.
const Overview=memo(function Overview({s,start,span}:{s:Series,start:number,span:number}){
  const x=(t:number)=>Math.round((t-start)*1000/span)
  const {bins,max,maxAt}=s.m
  const bucket=(i:number)=>x(s.from+Math.ceil(i*(s.to-s.from+1)/bins.length))
  const bars:string[]=[],blanks:string[]=[],marks=lanes.map(()=>[] as string[])
  bins.forEach((b,i)=>{
    const a=bucket(i),z=Math.max(a+1,bucket(i+1))
    if(z<0||a>1000)return
    if(empty(b))blanks.push('M'+a+' 22H'+z)
    if(b.n && b.peak!=null){
      const h=Math.max(2,Math.round(23*b.peak/Math.max(.1,max??b.peak)))
      bars.push('M'+a+' 26v-'+h+'H'+z+'v'+h+'Z')
    }
    lanes.forEach(([key],row)=>{
      if(b[key])marks[row].push('M'+a+' '+(29+row*3)+'H'+z)
    })
  })
  const outages:string[]=[],estimated:string[]=[]
  for(const event of s.outages){
    const a=x(event.a),z=Math.max(a+1,x(event.end))
    if(z>=0&&a<=1000)(uncertain(event)?estimated:outages).push('M'+a+' 47H'+z)
  }
  return <svg aria-hidden="true" viewBox="0 0 1000 50" preserveAspectRatio="none">
    <path stroke="var(--muted)" strokeDasharray="3 2" strokeWidth="2" d={blanks.join('')}/>
    <path fill="var(--accent)" opacity=".65" d={bars.join('')}/>
    {marks.map((row,i)=><path key={i} stroke={'var('+lanes[i][2]+')'} strokeWidth="2.5" d={row.join('')}/>)}
    <path stroke="var(--red)" strokeWidth="5" d={outages.join('')}/>
    <path stroke="var(--amber)" strokeDasharray="4 2" strokeWidth="5" d={estimated.join('')}/>
    {max!=null&&maxAt>=s.from&&maxAt<=s.to&&
      <path fill="var(--text)" d={'M'+x(maxAt)+' 10l-6 -9h12Z'}/>}
  </svg>
})

type Axis={start:number,span:number}
type Drag=Axis & {id:number,left:number,width:number,duration:number}
const clamp=(t:number,a:number,z:number)=>Math.max(a,Math.min(z,t))

export function Timeline({series,from,to,now,lo,duration,live,onSeek,onLive}:Props) {
  const [previous,remember]=useState<Series>()
  const [fixed,setFixed]=useState<Axis>()
  const [hover,preview]=useState<number>()
  const [focused,focus]=useState(false)
  const drag=useRef<Drag|null>(null)
  const track=useRef<HTMLDivElement>(null)
  const help=useId()
  useEffect(()=>{if(series)remember(series)},[series])
  const context=series??previous
  const end=clamp(to,lo,now)
  const width=Math.min(now-lo,Math.max(60,2*duration))
  const axis=fixed && fixed.span===width && !live && end>=fixed.start && end<=fixed.start+width
    ? fixed : {start:clamp(end-Math.round(.75*width),lo,now-width),span:width}
  const {start,span}=axis
  const position=(t:number)=>clamp((t-start)*100/span,0,100)
  const left=position(from), right=position(end)
  const first=context?position(context.from):100, last=context?position(context.to+1):100
  const midnight=new Date(start*1000).toDateString()!==new Date((start+span)*1000).toDateString()
  function seek(t:number) {
    setFixed(undefined)
    preview(undefined)
    onSeek(clamp(Math.round(t),lo,now),duration)
  }
  useEffect(()=>{
    const node=track.current!
    function pan(e:WheelEvent) {
      if(e.ctrlKey || e.metaKey || drag.current)return
      const delta=e.shiftKey ? (e.deltaX||e.deltaY) : Math.abs(e.deltaX)>Math.abs(e.deltaY)?e.deltaX:0
      if(!delta)return
      e.preventDefault()
      const unit=e.deltaMode===2?node.clientWidth:e.deltaMode===1?16:1
      seek(end+Math.sign(delta)*Math.max(1,Math.round(Math.abs(delta)*unit*span/node.clientWidth)))
    }
    node.addEventListener('wheel',pan,{passive:false})
    return ()=>node.removeEventListener('wheel',pan)
  },[end,span,lo,now,duration,onSeek])

  function keyDown(e:KeyboardEvent) {
    const moves:Record<string,number>={
      ArrowRight:end+1,ArrowUp:end+1,ArrowLeft:end-1,ArrowDown:end-1,
      PageUp:end+duration,PageDown:end-duration,Home:lo,End:now
    }
    if(!Object.hasOwn(moves,e.key))return
    e.preventDefault()
    seek(moves[e.key])
  }
  function point(e:PointerEvent<HTMLDivElement>) {
    const anchor=drag.current
    if(anchor && anchor.id!==e.pointerId)return
    const rect=anchor??e.currentTarget.getBoundingClientRect()
    const base=anchor??axis
    const t=clamp(Math.round(base.start+(e.clientX-rect.left)*base.span/rect.width),lo,now)
    if(!anchor){preview(t);return}
    // Remain on the pointer-down scale while new telemetry changes the bounds.
    const offset=clamp(base.start,t-base.span,t)
    setFixed({start:clamp(offset,lo,now-base.span),span:base.span})
    onSeek(t,anchor.duration)
  }
  function release(e:PointerEvent) {
    if(drag.current?.id===e.pointerId)drag.current=null
  }
  function zoom(scale:number) {
    setFixed(undefined)
    onSeek(live?0:end,clamp(Math.round(duration*scale),1,now-lo))
  }
  const reading=hover??end
  return <section className="timeline" aria-label="Timeline">
    <div className="row period-controls">
      {presets.filter(([n])=>n<=now-lo).map(([n,label])=>
        <button key={n} aria-pressed={duration===n} onClick={()=>{setFixed(undefined);onSeek(0,n)}}>{label}</button>)}
      <div className="row timeline-zoom">
        <button aria-label="Zoom out" title="Zoom out" disabled={duration>=now-lo} onClick={()=>zoom(2)}><Minus/></button>
        <button aria-label="Zoom in" title="Zoom in" disabled={duration<=1} onClick={()=>zoom(.5)}><Plus/></button>
        <button className="timeline-live" aria-label={live?'Live':'Go live'} aria-pressed={live}
          onClick={()=>{setFixed(undefined);onLive()}}><Radio/>Live</button>
      </div>
    </div>
    <div className="row spread timeline-heading">
      <strong>{live?'Live':'Historical'} · Window end {stamp(to)}</strong>
      <small id={help}>Drag or Shift+scroll · Arrows move 1 s · Page keys move one window</small>
    </div>
    <div ref={track} className="timeline-track" role="slider" aria-label="Timeline cursor" tabIndex={0}
      aria-valuemin={lo} aria-valuemax={now} aria-valuenow={end} aria-valuetext={stamp(end)}
      aria-describedby={help} onKeyDown={keyDown} onFocus={()=>focus(true)} onBlur={()=>focus(false)}
      onPointerDown={e=>{
        if(e.button!==0||!e.isPrimary||drag.current)return
        const {left,width}=e.currentTarget.getBoundingClientRect()
        drag.current={...axis,id:e.pointerId,left,width,duration}
        e.currentTarget.focus({preventScroll:true})
        e.currentTarget.setPointerCapture(e.pointerId)
        preview(undefined)
        point(e)
      }}
      onPointerMove={point} onPointerUp={release} onPointerCancel={release}
      onLostPointerCapture={release} onPointerLeave={()=>preview(undefined)}>
      <div className="timeline-window" style={{left:left+'%',width:(right-left)+'%'}}/>
      {first>0&&<div className="timeline-unqueried" style={{left:0,width:first+'%'}}/>}
      {last<100&&<div className="timeline-unqueried" style={{right:0,width:(100-last)+'%'}}/>}
      {context&&<Overview s={context} start={start} span={span}/>}
      <div className="timeline-cursor" style={{left:right+'%'}}/>
      {hover!=null&&<div className="timeline-hover" style={{left:position(hover)+'%'}}/>}
      <div className="timeline-ticks" aria-hidden="true">
        {[0,1,2,3,4].map(i=>{
          const t=start+Math.round(span*i/4)
          return <small key={i} title={stamp(t)}>{tick(t,span,midnight)}</small>
        })}
      </div>
    </div>
    {!context&&<small>Unqueried · choose an end time to navigate</small>}
    {context&&<div className="timeline-context">
      {(!series || series.from!==from || series.to!==to)&&
        <small>Previous primary series · {stamp(context.from)} – {stamp(context.to)}</small>}
      <div className="row timeline-key">
        <span>Primary · replies</span>
        {(first>0||last<100)&&<span><i className="timeline-unqueried"/>Unqueried</span>}
        {context.m.bins.some(empty)&&<span><i className="timeline-blank"/>Empty buckets</span>}
        {context.m.max!=null&&context.m.maxAt>=context.from&&context.m.maxAt<=context.to&&
          <span>▼ Peak {ms(context.m.max)} · {stamp(context.m.maxAt)}</span>}
        {lanes.map(([k,label,color])=>context.m.bins.some(b=>b[k])&&
          <span key={k}><i style={{background:'var('+color+')'}}/>{k==='skipped'&&context.m.collisions?'Skipped or colliding slots':label}</span>)}
        {!!context.outageCount&&<span><i style={{background:'var(--red)'}}/>Outages · {context.outageCount} total · bottom lane</span>}
      </div>
      {context.truncated&&<small>Only the latest {context.outages.length} outages are marked.</small>}
      {context.outages.some(uncertain)&&<small>Dashed bottom marks · outage timing estimated or unknown.</small>}
      {(focused||hover!=null)&&<small>{hover!=null?'Pointer '+stamp(reading)+' · ':''}{describe(context,reading)}</small>}
    </div>}
  </section>
}
