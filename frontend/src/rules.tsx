import {useState} from 'react'
import type {Device,Limits} from './model'

export const rules=[
  ['warn','Warning latency (ms)',.001,10000],['critical','Critical latency (ms)',.001,20000],
  ['loss','Warning loss (%)',.001,99.999],['lossCritical','Critical loss (%)',.001,100],
  ['consecutive','Consecutive pings before warning or critical',1,100],['misses','Misses before offline',1,100],
  ['timeout','Ping timeout (ms)',100,30000],['interval','Interval (seconds)',1,3600]
] as const

export function Rules({limits,server=false,device=false,bulk=false}:{limits?:Limits|null,server?:boolean,device?:boolean,bulk?:boolean}){
  const [checked,check]=useState<string[]>([])
  return <details open={bulk}>
    <summary>Advanced settings</summary>
    <div className="edit-grid">
      {rules.filter(([key])=>!device||key!=='interval').map(([key,text,min,max])=>{
        const v=limits?.[key]||''
        const title=server&&key==='warn'?'Warning override (ms)':server&&key==='interval'?'Interval override (seconds)':text
        return <div key={key}>
          {bulk&&<label className="row"><input type="checkbox" name="change" value={key} onChange={e=>check(e.target.checked?[...checked,key]:checked.filter(k=>k!==key))}/>Change {title}</label>}
          <label>{!bulk&&title}
            <input disabled={bulk&&!checked.includes(key)} name={'rule_'+key} aria-label={title} type="number" min={v?Math.min(min,v):min} max={v?Math.max(max,v):max}
              step={min<1?'any':1} defaultValue={v} placeholder={server?'Default':'Inherit'}/>
          </label>
        </div>
      })}
    </div>
    <small>{server?'Overrides take precedence over the fallback settings.':'Blank values inherit from groups in priority order, their parents, then server defaults.'} Warning and critical require consecutive checks (default 3). Offline uses its own miss limit.</small>
  </details>
}

function merge(existing:Limits|null|undefined,patch:Limits){
  if(!Object.entries(patch).some(([k,v])=>(existing?.[k as keyof Limits]??0)!==v))return existing??null
  const result={...existing,...patch}
  return Object.values(result).some(Boolean)?result:null
}
export function readRules(fd:FormData,existing?:Limits|null,bulk=false){
  const patch:Limits={}
  for(const [key] of rules){
    if(!fd.has('rule_'+key)||bulk&&(!fd.getAll('change').includes(key)||key==='interval'))continue
    patch[key]=Number(fd.get('rule_'+key))
  }
  return merge(existing,patch)
}

export function changeInterval(d:Device,value:number){
  if(value===(d.interval||d.limits?.interval||0))return
  if(value&&!d.interval&&d.limits?.interval)d.limits=merge(d.limits,{interval:value})
  else{
    d.interval=value
    if(!value)d.limits=merge(d.limits,{interval:0})
  }
}
