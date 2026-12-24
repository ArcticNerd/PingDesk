import {memo,useEffect,useRef,useState} from 'react'
import type {Bin,Device,Metric,Series} from './model'

const gaps=[
  ['l','Network failures','--red'],['p','Paused','--purple'],
  ['skipped','Skipped','--muted'],['errors','Check errors','--blue'],
  ['unknown','Unknown interval','--amber']
] as const
const colors=['--accent','--purple','--blue','--orange','--pink','--lime','--amber','--muted']
interface Track {label:string,m:Metric,color:string}
interface Plot {from:number,to:number,tracks:Track[]}

export function local(seconds:number){
  return new Date(seconds*1000).toLocaleString(undefined,{dateStyle:'medium',timeStyle:'medium'})
}
export function ms(n?:number|null){return n==null?'—':Number(n.toFixed(6))+' ms'}

function describe(bin:Bin){
  return [
    bin.n===1?ms(bin.peak):bin.n>1?ms(bin.sum/bin.n)+' mean · '+ms(bin.peak)+' peak':'',
    ...gaps.map(([key,title])=>bin[key]?
      (key==='p'||key==='unknown'?title:bin[key]+' '+title.toLowerCase()):'')
  ].filter(Boolean).join(' · ')||'No observations'
}

function readings({from,to,tracks}:Plot,index:number){
  const bins=tracks[0].m.bins, span=to-from+1
  const start=from+Math.ceil(index*span/bins.length)
  const comparing=tracks.length>1
  const instant=Math.min(to,comparing?start:bins[index].ts??start)
  return <><strong>{comparing?'Bucket start · ':''}{local(instant)}</strong>
    {tracks.map(({m,label,color})=>{
      const rules=m.thresholds, i=rules.findLastIndex(p=>p.at<=instant*1000)
      const {limits,source,at}=rules[i]??{}, previous=rules[i-1]?.limits
      return <div key={label} className="reading">
        <b style={{color:'var('+color+')'}}>{label}</b> · {describe(m.bins[index])}
        <small>{limits?<>{previous&&previous.warn+' / '+previous.critical+' → '}{limits.warn} / {limits.critical} ms
          {!comparing&&' · '+source+(at?' · '+local(at/1000):'')}</>:'Unverified historical thresholds'}</small>
      </div>
    })}
  </>
}

const left=53,right=12
function draw(canvas:HTMLCanvasElement,{from,to,tracks}:Plot,limits:boolean){
  const ctx=canvas.getContext('2d'), W=canvas.clientWidth,H=canvas.clientHeight
  if(!ctx||W<100||H<80)return
  const scale=Math.min(devicePixelRatio||1,2)
  canvas.width=W*scale;canvas.height=H*scale
  ctx.scale(scale,scale)
  const style=getComputedStyle(canvas), color=(name:string)=>style.getPropertyValue(name).trim()
  const width=W-left-right, top=24, bottom=H-30, height=bottom-top, slots=tracks[0].m.bins.length
  const span=to-from+1, bw=width/slots, multiple=tracks.length>1
  let max=0.1
  for(const {m} of tracks){
    max=Math.max(max,m.max??0)
    if(limits)for(const rule of m.thresholds)max=Math.max(max,(rule.limits?.critical??0)*1.05)
  }
  const unit=10**(Math.floor(Math.log10(max))-1), ceiling=Math.ceil(max/(unit*5))*unit*5
  const y=(value:number)=>bottom-value*height/ceiling
  const x=(i:number)=>left+(i+.5)*bw
  const time=(at:number)=>left+width*Math.max(0,Math.min(1,(at/1000-from)/span))
  function line(a:number,b:number,c:number,d:number,ink:string,weight=1){
    if(!ctx)return
    ctx.strokeStyle=ink;ctx.lineWidth=weight;ctx.beginPath();ctx.moveTo(a,b);ctx.lineTo(c,d);ctx.stroke()
  }
  const muted=color('--muted'), edge=color('--line')
  ctx.font='12px "Segoe UI", sans-serif';ctx.fillStyle=muted;ctx.textAlign='right'
  ctx.fillText('ms',left-8,13)
  for(let i=0;i<=5;i++){
    const value=ceiling*i/5
    line(left,y(value),W-right,y(value),edge)
    ctx.fillText(String(+value.toFixed(3)),left-8,y(value)+4)
  }
  const ticks=Math.max(1,Math.min(span-1,Math.floor(width/(span>86400?116:88))))
  for(let i=0;i<=ticks;i++){
    const px=left+width*i/ticks,date=new Date((from+Math.round((span-1)*i/ticks))*1000)
    line(px,top,px,bottom,edge)
    ctx.textAlign=i===0?'left':i===ticks?'right':'center'
    const day=date.toLocaleDateString(undefined,{month:'short',day:'numeric'})
    const clock=date.toTimeString().slice(0,8)
    ctx.fillText(span>259200?day:span>86400?day+' '+clock.slice(0,5):clock,px,bottom+20)
  }
  for(const [at,delta] of tracks[0].m.adjustments??[]){
    const px=time(at)
    ctx.fillStyle=color('--amber');ctx.textAlign=px>W/2?'right':'left'
    line(px,top,px,bottom,color('--amber'),2)
    ctx.fillText('Clock '+(delta>0?'+':'')+delta/1000+'s',px,top-5)
  }
  if(limits)for(const {m,color:key} of tracks){
    for(const field of ['warn','critical'] as const){
      const ink=color(multiple?key:field==='warn'?'--amber':'--red')
      ctx.setLineDash(field==='warn'?[6,4]:[2,3])
      m.thresholds.forEach((point,i,all)=>{
        if(!point.limits)return
        const a=time(point.at),z=all[i+1]?time(all[i+1].at):W-right,py=y(point.limits[field])
        line(a,py,z,py,ink)
        const last=all[i-1]?.limits
        if(last)line(a,y(last[field]),a,py,ink)
      })
      ctx.setLineDash([])
    }
  }
  gaps.forEach(([key,,css],lane)=>{
    const ink=color(css),py=top+2+lane*3
    for(let i=0;i<slots;i++)if(tracks.some(({m})=>m.bins[i][key]))line(x(i)-bw/2,py,x(i)+bw/2,py,ink,2.4)
  })
  for(const track of [...tracks].reverse()){
    const ink=color(track.color)
    let previous:number|undefined
    track.m.bins.forEach((bin,i)=>{
      // Retain a mixed bucket's measured point but disconnect it on both sides.
      const interrupted=gaps.some(([key])=>bin[key])
      if(!bin.n){previous=undefined;return}
      const px=x(i),py=y(bin.sum/bin.n)
      if(bin.n>1&&bin.low!=null&&bin.peak!=null)line(px,y(bin.low),px,y(bin.peak),ink,1.1)
      if(previous!==undefined&&!interrupted){
        if(!multiple){
          ctx.fillStyle=ink;ctx.globalAlpha=.09;ctx.beginPath();ctx.moveTo(x(i-1),bottom)
          ctx.lineTo(x(i-1),previous);ctx.lineTo(px,py);ctx.lineTo(px,bottom);ctx.fill();ctx.globalAlpha=1
        }
        line(x(i-1),previous,px,py,ink,1.7)
      }else{
        ctx.fillStyle=ink;ctx.beginPath();ctx.arc(px,py,2.2,0,Math.PI*2);ctx.fill()
      }
      previous=interrupted?undefined:py
    })
  }
}

interface Props {
  devices:Device[]
  series:Series[]
  zoom:(from:number,to:number)=>void
  png:()=>void
  inspect:(active:boolean)=>void
}
export const Chart=memo(function Chart({devices,series,zoom,inspect,png}:Props){
  const [limits,toggle]=useState(true)
  const [cursor,move]=useState<number|null>(null), [start,drag]=useState<number|null>(null)
  const [keyboard,key]=useState<number|null>(null)
  const canvas=useRef<HTMLCanvasElement>(null)
  const {from,to,m}=series[0], slots=m.bins.length
  const tracks:Track[]=series.map(({m},i)=>{
    const d=devices[i], duplicate=devices.some((o,j)=>i!==j&&o.name.toLowerCase()===d.name.toLowerCase())
    return {m,label:duplicate?d.name+' · '+d.ip:d.name,color:colors[i]}
  })
  const chart={from,to,tracks}
  useEffect(()=>{
    const node=canvas.current!
    const resize=()=>draw(node,chart,limits)
    const observer=new ResizeObserver(resize),theme=new MutationObserver(resize)
    observer.observe(node);theme.observe(document.documentElement,{attributes:true,attributeFilter:['data-theme']})
    resize()
    return ()=>{observer.disconnect();theme.disconnect()}
  },[series,limits])
  function ratio(e:React.PointerEvent){
    const box=canvas.current!.getBoundingClientRect()
    return Math.min(1,Math.max(0,(e.clientX-box.left-left)/(box.width-left-right)))
  }
  function release(){drag(null);move(null);inspect(false)}
  const index=Math.min(slots-1,keyboard??(cursor==null?slots-1:Math.floor(cursor*slots)))
  const empty=!tracks.some(t=>t.m.success)
  return <div className="chart stack">
    <div className="row spread">
      <h3>Latency</h3>
      <label className="row"><input type="checkbox" checked={limits} onChange={e=>toggle(e.target.checked)}/>Thresholds · dashed warning, dotted critical</label>
    </div>
    <div className="plot">
      <canvas ref={canvas} role="img" aria-label={'Latency in milliseconds for '+tracks.map(t=>t.label).join(', ')+'. Gaps separate measurements.'}
        onContextMenu={e=>{e.preventDefault();png()}}
        onPointerDown={e=>{
          if(e.button!==0)return
          e.currentTarget.setPointerCapture(e.pointerId);inspect(true);drag(ratio(e));move(ratio(e))
        }}
        onPointerMove={e=>move(ratio(e))}
        onPointerLeave={()=>{if(start==null)move(null)}}
        onPointerCancel={release}
        onPointerUp={e=>{
          if(start==null)return
          const end=ratio(e),span=to-from+1
          if(Math.abs(start-end)*e.currentTarget.clientWidth>7){
            zoom(from+Math.floor(Math.min(start,end)*span),Math.min(to,from+Math.floor(Math.max(start,end)*span)))
          }
          release()
        }}/>
      {empty&&<div className="no-data">{tracks.some(t=>t.m.sent)?'No successful replies':
        tracks.some(t=>t.m.checkErrors)?'Check errors · see ping history':
        tracks.some(t=>t.m.skip)?'Scheduled checks skipped':
        tracks.some(t=>t.m.unknown)?'Unknown coverage':'No readings in this period'}</div>}
      {cursor!=null&&<div className="plot-layer" style={{left,right}}>
        <div className="plot-guide" style={{left:Math.min(cursor,start??cursor)*100+'%',width:Math.abs(cursor-(start??cursor))*100+'%'}}/>
        {start==null&&<div className="plot-readout" role="tooltip" style={cursor>.5?{left:0}:{right:0}}>{readings(chart,index)}</div>}
      </div>}
    </div>
    <div className="row chart-key">
      {tracks.map(({label,color},i)=><span key={devices[i].id}><i style={{background:'var('+color+')'}}/>{label}{!i&&tracks.length>1?' (primary)':''}</span>)}
      {gaps.filter(([key])=>tracks.some(t=>t.m.bins.some(b=>b[key]))).map(([,label,color])=><span key={label}><i style={{background:'var('+color+')'}}/>{label}</span>)}
    </div>
    {tracks.some(t=>t.m.unverified>0)&&<small>Legacy thresholds unverified</small>}
    <div className="row">
      <label className="row grow">Inspect readings
        <input aria-label="Inspect readings" type="range" className="grow" min="0" max={slots-1} value={index}
          onFocus={()=>{inspect(true);key(index)}} onBlur={()=>{key(null);release()}}
          onChange={e=>key(+e.target.value)}/>
      </label>
      <small>Drag to zoom · Use Custom for exact dates</small>
    </div>
    <div className="keyboard-readout" aria-live="polite">{(keyboard!=null||cursor!=null)&&readings(chart,index)}</div>
  </div>
})
