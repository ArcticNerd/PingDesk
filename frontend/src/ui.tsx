import {useLayoutEffect, useId, useRef, type ReactNode} from 'react'
import {X} from 'lucide-react'
import type {KeyboardEvent} from 'react'

function wrapFocus(event:KeyboardEvent<HTMLDialogElement>){
  if(event.key!=='Tab'||event.defaultPrevented)return
  const node=event.currentTarget
  const stops=[...node.querySelectorAll<HTMLElement>('a[href],input,button,select,textarea,summary,[tabindex]')]
    .filter(el=>el.tabIndex>=0&&!el.matches(':disabled')&&!el.closest('[inert]')&&el.getClientRects().length&&getComputedStyle(el).visibility==='visible')
  const first=stops[0],last=stops.at(-1)
  if(document.activeElement===(event.shiftKey?first:last)){
    event.preventDefault()
    ;(event.shiftKey?last:first)?.focus()
  }
}

export function Dialog({title,children,close,wide=false,active=true}:{active?:boolean,title:string,children:ReactNode,close:()=>void,wide?:boolean}){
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
