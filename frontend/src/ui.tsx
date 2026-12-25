import {useLayoutEffect, useId, useRef, useState, type ReactNode} from 'react'
import {createPortal} from 'react-dom'
import {Info,X} from 'lucide-react'
import type {KeyboardEvent} from 'react'

// Render outside clipping tables and cards, but inside the active modal's focus boundary.
export function InfoTip({label,children}:{label:string,children:ReactNode}){
  const id=useId(), button=useRef<HTMLButtonElement>(null), tip=useRef<HTMLDivElement>(null)
  const [mode,setMode]=useState<'hover'|'focus'|'pinned'|null>(null)
  const delay=useRef<number|undefined>(undefined)
  const open=mode!==null
  function cancelHide(){window.clearTimeout(delay.current)}
  function leave(){
    cancelHide()
    delay.current=window.setTimeout(()=>setMode(m=>m==='hover'?null:m),180)
  }
  useLayoutEffect(()=>{
    if(!open)return
    const anchor=button.current!, panel=tip.current!
    function position(){
      const box=anchor.getBoundingClientRect()
      const {clientWidth:w,clientHeight:h}=document.documentElement
      const below=h-box.bottom, above=box.top
      panel.style.maxHeight=Math.max(0,Math.max(below,above)-18)+'px'
      const top=panel.offsetHeight+18<=below||below>=above ? box.bottom+6 : box.top-panel.offsetHeight-6
      panel.style.top=top+'px'
      panel.style.left=Math.max(10,Math.min(box.left+box.width/2-panel.offsetWidth/2,w-panel.offsetWidth-10))+'px'
    }
    panel.showPopover()
    position()
    const observer=new ResizeObserver(position)
    observer.observe(panel)
    window.addEventListener('resize',position)
    window.addEventListener('scroll',position,true)
    return ()=>{
      cancelHide()
      observer.disconnect()
      window.removeEventListener('resize',position)
      window.removeEventListener('scroll',position,true)
    }
  },[open])
  return <>
    <button ref={button} type="button" className="info-trigger" aria-label={label}
      aria-describedby={open?id:undefined} aria-expanded={open} popoverTarget={id}
      onPointerEnter={e=>{cancelHide();if(e.pointerType==='mouse')setMode(m=>m??'hover')}}
      onPointerLeave={leave}
      onFocus={e=>{if(e.currentTarget.matches(':focus-visible'))setMode(m=>m==='pinned'?m:'focus')}}
      onBlur={e=>{if(!tip.current?.contains(e.relatedTarget))setMode(null)}}
      onKeyDown={e=>{
        if(open&&['ArrowDown','ArrowUp'].includes(e.key)){
          e.preventDefault()
          tip.current?.scrollBy(0,e.key==='ArrowDown'?48:-48)
        }
      }}
      onClick={e=>{e.preventDefault();cancelHide();setMode(m=>m==='pinned'?null:'pinned')}}>
      <Info aria-hidden/>
    </button>
    {open&&createPortal(<div id={id} ref={tip} role="tooltip" popover="auto" className="info-tip"
      onToggle={e=>{if(e.newState==='closed')setMode(null)}} onPointerEnter={cancelHide} onPointerLeave={leave}>
      {children}
    </div>,button.current?.closest('dialog')??document.body)}
  </>
}

function wrapFocus(event:KeyboardEvent<HTMLDialogElement>){
  if(event.key!=='Tab'||event.defaultPrevented)return
  const node=event.currentTarget
  const stops=[...node.querySelectorAll<HTMLElement>('a[href],input,button,select,textarea,summary,[tabindex]')]
    .filter(el=>el.tabIndex>=0&&!el.matches(':disabled')&&!el.closest('[inert]')&&el.getClientRects().length&&getComputedStyle(el).visibility==='visible')
  if(!stops.length)return
  const index=stops.indexOf(document.activeElement as HTMLElement)
  const next=index<0?0:(index+(event.shiftKey?-1:1)+stops.length)%stops.length
  event.preventDefault()
  stops[next].focus()
}

export function Dialog({title,children,close,wide=false,active=true}:{active?:boolean,title:ReactNode,children:ReactNode,close:()=>void,wide?:boolean}){
  const ref=useRef<HTMLDialogElement>(null), id=useId()
  useLayoutEffect(()=>{
    const node=ref.current!
    if(active)node.showModal()
    return ()=>node.close()
  },[active])
  return <dialog onKeyDown={wrapFocus} ref={ref} aria-labelledby={id} className={wide?'wide':''}
      onCancel={e=>{e.preventDefault();close()}}>
    <div className="row spread"><h2 id={id}>{title}</h2>
      <button type="button" className="icon" aria-label="Close" onClick={close}><X/></button>
    </div>{children}
  </dialog>
}

export function Feedback({error,retry}:{error?:string|null,retry?:()=>void}){
  return error?<div className="alert row" role="alert">{error}{retry&&<button onClick={retry}>Retry</button>}</div>:
    <p role="status" className="muted">Loading…</p>
}
export function readPreference<T>(key:string,fallback:T):T {
  try{return JSON.parse(localStorage.getItem(key)??'null')??fallback}catch{return fallback}
}
export function persist(key:string,value:unknown){
  try{localStorage.setItem(key,JSON.stringify(value))}catch{/* Storage is optional. */}
}
