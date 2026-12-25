import {createContext,useContext,useState,type ReactNode} from 'react'
import {readPreference,persist} from './ui'
import type {Snapshot} from './model'
import type {useMonitor} from './api'

export interface Preferences {
  compactStatus:boolean
  typeIcons:boolean
  devicePanel:boolean
  devicePanelHeight?:number
  layout:string
  sort:string
  cols:number
  grouped:boolean
  closed:number[]
  favs:number[]
}
export const defaults:Preferences={compactStatus:true,typeIcons:false,devicePanel:false,layout:'Standard',sort:'Custom order',cols:0,grouped:false,closed:[],favs:[]}
type Monitor=ReturnType<typeof useMonitor>
type Desk=Monitor & {snapshot:Snapshot,prefs:Preferences,updatePrefs:(patch:Partial<Preferences>)=>void}
const context=createContext<Desk|null>(null)
export function useDesk(){
  const value=useContext(context)
  if(!value)throw Error('Missing session')
  return value
}
export function Workspace({snapshot,monitor,children}:{snapshot:Snapshot,monitor:Monitor,children:ReactNode}){
  const key='PingDesk.UI.'+snapshot.user
  const [prefs,setPrefs]=useState(()=>({...defaults,...readPreference<Partial<Preferences>>(key,{})}))
  function updatePrefs(patch:Partial<Preferences>){
    setPrefs(previous=>{
      const next={...previous,...patch}
      persist(key,next)
      return next
    })
  }
  return <context.Provider value={{...monitor,snapshot,prefs,updatePrefs}}>{children}</context.Provider>
}
