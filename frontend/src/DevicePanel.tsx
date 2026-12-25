import {useEffect,useLayoutEffect,useRef,useState} from 'react'
import type {Device} from './model'
import {Viewer} from './Detail'
import './device-panel.css'

export function fitsPanel(){
  return matchMedia('(min-width:621px) and (min-height:540px)').matches
}

function bounds(){
  const h=window.innerHeight
  const initial=window.innerWidth<=940 ? h*.58 : Math.min(h*.55,Math.max(370,h*.44))
  return {initial:Math.round(initial),max:Math.min(Math.round(h*.76),h-195),compact:!fitsPanel()}
}

export function DevicePanel({device,close}:{device:Device,close:()=>void}){
  const region=useRef<HTMLElement>(null)
  const drag=useRef<{id:number,y:number,height:number}|null>(null)
  const [{initial,max,compact},setBounds]=useState(bounds)
  const [size,resize]=useState<number>()
  const [expanded,expand]=useState(false)
  const full=expanded||compact
  const min=270
  const clamp=(n:number)=>Math.max(min,Math.min(Math.round(n),max))
  const height=clamp(size??initial)

  useLayoutEffect(()=>{
    region.current?.focus({preventScroll:true})
  },[device.id])
  useEffect(()=>{
    const update=()=>setBounds(bounds())
    window.addEventListener('resize',update)
    return ()=>window.removeEventListener('resize',update)
  },[])
  useEffect(()=>{
    function escape(event:KeyboardEvent){
      if(event.key!=='Escape'||event.defaultPrevented||event.isComposing) return
      if(document.querySelector('dialog[open],.info-tip,.inv-all[aria-expanded=true]')) return
      if(event.target instanceof Element&&event.target.closest('input,textarea,select,[contenteditable]')) return
      close()
    }
    window.addEventListener('keydown',escape)
    return ()=>window.removeEventListener('keydown',escape)
  },[close])

  return <section className="device-panel" aria-label="Device details" ref={region} tabIndex={-1}
    data-full={full} style={full?undefined:{height}}>
    {!full&&<div className="panel-grip" role="separator" aria-label="Resize device panel"
      aria-orientation="horizontal" aria-valuemin={min} aria-valuemax={max} aria-valuenow={height} tabIndex={0}
      onKeyDown={e=>{
        const next={ArrowUp:height+24,ArrowDown:height-24,Home:min,End:max}
        if(Object.hasOwn(next,e.key)){
          e.preventDefault()
          resize(clamp(next[e.key as keyof typeof next]))
        }
      }}
      onPointerDown={e=>{
        if(e.button!==0||!e.isPrimary) return
        e.currentTarget.setPointerCapture(e.pointerId)
        drag.current={id:e.pointerId,y:e.clientY,height}
      }}
      onPointerMove={e=>{
        const start=drag.current
        if(start?.id===e.pointerId) resize(clamp(start.height+start.y-e.clientY))
      }}
      onLostPointerCapture={()=>{drag.current=null}}
    />}
    <Viewer key={device.id} device={device} panel={{close,full,toggle:compact?undefined:()=>expand(!expanded)}}/>
  </section>
}
