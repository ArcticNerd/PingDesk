import {useState} from 'react'
import {useNavigate} from 'react-router'
import {History} from 'lucide-react'
import {Dialog} from './ui'
import {useDesk} from './desk'
import type {Device} from './model'

export function HistoryPicker({devices,rememberView}:{devices:Device[],rememberView:()=>{inventory:'dashboard'|'devices',entry:string}}){
  const {snapshot:{serverTime,config}}=useDesk()
  const [opened,open]=useState(false),[query,search]=useState('')
  const navigate=useNavigate()
  const choices=devices.filter(d=>(d.name+' '+d.ip).toLowerCase().includes(query.toLowerCase()))
  const keep=config.keep*86400
  return <>
    <button disabled={!devices.length} onClick={()=>{search('');open(true)}}><History/>History</button>
    {opened&&<Dialog title="Device history" close={()=>open(false)}>
      <form onSubmit={e=>{
        e.preventDefault()
        const f=new FormData(e.currentTarget),range=Number(f.get('range'))
        const params=new URLSearchParams({tab:String(f.get('tab')),from:String(serverTime-(range||86400)+1),to:String(serverTime)})
        if(!range)params.set('custom','1')
        navigate('/devices/'+f.get('device')+'?'+params,{state:rememberView()})
      }}>
        <label>Find a device<input type="search" placeholder="Device name or address" value={query} onChange={e=>search(e.target.value)}/></label>
        <label>Device<select required name="device">{choices.map(d=><option value={d.id} key={d.id}>{d.name} · {d.ip}</option>)}</select></label>
        <label>Time period<select name="range" defaultValue={86400}>
          <option value={3600}>Last hour</option><option value={86400}>Last 24 hours</option>
          {keep>=604800&&<option value={604800}>Last 7 days</option>}
          {keep>=2592000&&<option value={2592000}>Last 30 days</option>}
          <option value={keep}>Full history</option><option value={0}>Custom date and time</option>
        </select></label>
        <label>View<select name="tab">
          <option value="history">Ping history</option><option value="graph">Graph</option>
          <option value="outages">Outages</option><option value="stats">Statistics</option>
        </select></label>
        <button className="primary" disabled={!choices.length}>View history</button>
      </form>
    </Dialog>}
  </>
}
