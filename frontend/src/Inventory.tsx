import { useState, useRef, useEffect, useLayoutEffect, type CSSProperties, type KeyboardEvent, type MouseEvent, type DragEvent } from 'react'
import { createPortal } from 'react-dom'
import { Link, useLocation } from 'react-router'
import {
  CheckSquare, RotateCcw, Pause, Play, Plus, Pencil, Info, EllipsisVertical, Undo2, AlertOctagon, ArrowDown, ArrowUp, ArrowUpDown, BatteryCharging, Box, BrickWall,
  Camera, ChevronDown, ChevronRight, ListFilter, Tags, CircleCheck, CircleHelp, CirclePause, CircleX,
  Clock, FileText, Folder, Globe, HardDrive, Layers, LayoutGrid, Monitor,
  Network, Printer, Router, Search, Server, Star, Table2, TriangleAlert,
  Unplug, Wifi, Wrench, X, type LucideIcon
} from 'lucide-react'
import { DevicePanel, fitsPanel } from './DevicePanel'
import { groupTree, reorderGroups } from './groupOrder'
import { effective, type Device, type Kind, type Metric } from './model'
import { liveTiming } from './live'
import { InfoTip } from './ui'
import { useReport } from './reports'
import { HistoryPicker } from './HistoryPicker'
import { useActions } from './actions'
import { defaults, useDesk } from './desk'
import './inventory.css'

type Status = Kind | 'paused'
const labels: Record<Status, [string, LucideIcon]> = {
  on: ['Online', CircleCheck], warn: ['Warning', TriangleAlert],
  critical: ['Critical', AlertOctagon], off: ['Offline', CircleX],
  upstream: ['Upstream failure', Unplug], error: ['Check error', Wrench],
  stale: ['Stale', Clock], paused: ['Paused', CirclePause], hold: ['Pending', CircleHelp],
}
const severity: Status[] = ['off','upstream','critical','warn','error','stale','on','paused','hold']
const types: Record<string, LucideIcon> = {
  Router, Switch: Network, Firewall: BrickWall, 'Access point': Wifi, Server,
  'Virtual machine': Box, Workstation: Monitor, Printer, 'Network storage': HardDrive,
  Camera, UPS: BatteryCharging, 'Internet connection': Globe
}
const toggle = (ids: number[], id: number) => ids.includes(id) ? ids.filter(i => i !== id) : [...ids, id]
const ms = (v?: number | null) => v == null ? '—' : +v.toFixed(6) + ' ms'
const percent = (v?: number | null) => v == null ? '—' : v > 0 && v < .01 ? '<0.01%' :
  v > 99.99 && v < 100 ? '>99.99%' : +v.toFixed(2) + '%'
const coverage = (m: Metric) => m.unknown || m.kind === 'stale' ? 'Unknown' : percent(m.coverage)

function Badge({status,summary=false}:{status:Status,summary?:boolean}) {
  const [label, Icon] = labels[status]
  return <span className="inv-badge" data-kind={status}><Icon/><span>{summary && status==='upstream' ? 'Upstream' : label}</span></span>
}

const statuses = Object.keys(labels) as Status[]

function StatusFilters({counts,filter,filterBy}:{
  counts:Map<Status,number>, filter?:Status, filterBy:(next?:Status)=>void
}) {
  const {prefs:{compactStatus},updatePrefs}=useDesk()
  const [open,setOpen]=useState(false)
  const trigger=useRef<HTMLButtonElement>(null)
  const menu=useRef<HTMLDivElement>(null)
  const total=Array.from(counts.values()).reduce((sum,n)=>sum+n,0)
  const toggleLabel=compactStatus?'Show status names':'Hide status names'

  function close() {
    setOpen(false)
    trigger.current?.focus({preventScroll:true})
  }
  useEffect(()=>{
    if (!open) return
    function outside(e:Event) {
      if (e.target instanceof Node && !menu.current?.contains(e.target) && !trigger.current?.contains(e.target)) setOpen(false)
    }
    document.addEventListener('pointerdown',outside)
    document.addEventListener('focusin',outside)
    return ()=>{
      document.removeEventListener('pointerdown',outside)
      document.removeEventListener('focusin',outside)
    }
  },[open])

  function choice(status:Status,quick:boolean) {
    const count=counts.get(status)??0
    if (quick && count===0) return null
    return <button type="button" key={status} aria-pressed={filter===status}
      onClick={()=>{
        filterBy(filter===status ? undefined : status)
        if (!quick) close()
      }}>
      <Badge status={status} summary={quick}/><b>{count}</b>
    </button>
  }
  return <div className="inv-status"
    onMouseDown={e=>{
      // WebKit otherwise focuses the enclosing main and dismisses the popup before click.
      const button=(e.target as Element).closest('button')
      if (open && e.button===0 && button) {
        e.preventDefault()
        button.focus({preventScroll:true})
      }
    }}
    onKeyDown={e=>{
      if (open && e.key==='Escape') {e.preventDefault();close()}
    }}>
    <div className="inv-summary" role="group" aria-label="Filter by status" data-compact={compactStatus}>
      {statuses.map(status=>choice(status,true))}
    </div>
    <button type="button" ref={trigger} className="inv-all" aria-controls="all-statuses"
      aria-description={filter?'Current filter: '+labels[filter][0]:undefined}
      aria-expanded={open} onClick={e=>{e.currentTarget.focus({preventScroll:true});setOpen(!open)}}>
      {filter && !counts.has(filter) && <ListFilter aria-hidden/>}All<ChevronDown/>
    </button>
    <div id="all-statuses" ref={menu} hidden={!open} className="inv-popup" role="group" aria-label="All statuses">
      <button type="button" aria-pressed={!filter} onClick={()=>{filterBy(undefined);close()}}>
        <Layers/>All devices<b>{total}</b>
      </button>
      {statuses.map(status=>choice(status,false))}
      <button type="button" className="inv-names" aria-pressed={!compactStatus}
        onClick={()=>{updatePrefs({compactStatus:!compactStatus});close()}}>
        <Tags/>{toggleLabel}
      </button>
    </div>
  </div>
}

// Each stretch of recorded peaks gets its own line and fill. A mixed bin
// keeps its measured point but never joins the readings on either side.
function Spark({metric, warn, critical}:{metric:Metric, warn:number, critical:number}) {
  const width=240, step=width/(metric.bins.length||1)
  const ceiling=Math.max(.001,metric.max??0)
  const y=(v:number)=>Math.max(3,39-33*v/ceiling).toFixed(1)
  const marks:Record<string,string>={}
  let trace='', fill='', run='', first=0, last=0
  function finish() {
    if (!run) return
    trace+=run
    if (first!==last) fill+=run+'L'+last+' 40H'+first+'Z'
    run=''
  }
  metric.bins.forEach((b,i)=>{
    const x=(i+.5)*step
    function mark(kind:Status,top:number,height:number) {
      marks[kind]=(marks[kind]??'')+'M'+x+' '+top+'v'+height
    }
    const gap=b.l||b.errors||b.skipped||b.p||b.unknown
    if (gap||!b.n||b.peak==null) finish()
    if (b.n&&b.peak!=null) {
      const point=x+' '+y(b.peak)
      if (!run) first=x
      run+=run?'L'+point:'M'+point+'h0'
      last=x
      if (gap) finish()
      if (b.peak>warn) mark(b.peak>critical?'critical':'warn',+y(b.peak)-1,2)
    }
    if (b.l) mark('off',2,b.n?3:31)
    if (b.errors) mark('error',34,3)
    if (b.skipped||b.p||b.unknown) mark('hold',38,2)
  })
  finish()
  return <svg className="inv-spark" viewBox="0 0 240 40" preserveAspectRatio="none" aria-hidden>
    {fill&&<path d={fill} fill="currentColor" opacity=".16"/>}
    {trace&&<path d={trace} fill="none" stroke="currentColor" strokeLinecap="round" strokeLinejoin="round"
      strokeWidth="1.7" vectorEffect="non-scaling-stroke"/>}
    {Object.entries(marks).map(([key,d])=><path key={key} data-kind={key} stroke="var(--ink)" strokeWidth="2.5" d={d}/>)}
    {metric.high>0&&warn<=ceiling&&<path data-kind="warn" stroke="var(--ink)" strokeDasharray="3 3" d={'M0 '+y(warn)+'H240'}/>}
  </svg>
}

function tileTime(value?:number|null) {
  if (value==null) return '—'
  if (value>0&&value<.001) return '<0.001'
  if (value>0&&value<1) return value.toFixed(3)
  // Keep even five-digit latencies on one line. The title retains full precision.
  return String(+value.toFixed(value>=10000?0:value>=1000?1:value>=100?2:3))
}

function TileStats({metric:m}:{metric?:Metric}) {
  return <>
    <div className="inv-metrics">
      {(['min','avg','max'] as const).map((key,i)=>
        <span key={key} title={ms(m?.[key])}>{['Min','Avg','Max'][i]}
          <b>{tileTime(m?.[key])}</b>
        </span>)}
    </div>
    <div className="inv-quality">
      <span title={ms(m?.jitter)}>Jitter <b>{tileTime(m?.jitter)}</b></span>
      <span>Loss <b>{percent(m?.loss)}</b></span>
    </div>
  </>
}

const byText = new Intl.Collator(undefined,{numeric:true})
const sortOptions = ['Custom order','Name','IP address','Offline first','Highest loss','Slowest first']
const columns = ['Name','IP address','Offline first','Slowest first','Highest loss']
const special = ['All devices','Favourites','Ungrouped']

export interface InventoryView {
  table:boolean
  query:string
  filter?:Status
  group:number
  expanded:boolean
  folded:number[]
  reverse:boolean
  scrollY:number
}

export function Inventory({table,header,groupRail,views}:{
  table:boolean,header:HTMLDivElement|null,groupRail?:HTMLDivElement|null,views:Map<string,InventoryView>
}) {
  const {snapshot,prefs,updatePrefs,error,save,saving,locked} = useDesk()
  const {config} = snapshot
  const stats = snapshot.stats ?? {}
  // A cached snapshot still describes the rolling window, but its last probe
  // cannot establish current reachability while live updates are unavailable.
  const statusOf = (d:Device,m:Metric):Status => d.paused ? 'paused' : error ? 'stale' : m?.kind ?? 'hold'
  const {devices,groups} = config
  const {key,state}=useLocation()
  // Browser Back revisits the original key. The detail arrow opens a new entry.
  const [initial]=useState(()=>{
    const view=views.get(key) ?? views.get(state?.restore)
    return view?.table===table ? view : undefined
  })
  const [query,search] = useState(initial?.query ?? '')
  const [filter,filterBy] = useState(initial?.filter)
  const [selected,choose] = useState(initial?.group ?? 0)
  const [expanded,expand] = useState(initial?.expanded ?? false)
  const [folded,fold] = useState<number[]>(initial?.folded ?? [])
  const [reverse,reverseOrder] = useState(initial?.reverse ?? false)
  useLayoutEffect(()=>{
    if (header) window.scrollTo(0,initial?.scrollY ?? 0)
  },[header,initial])
  const groupIndex = new Map(groups.map(g=>[g.id,g]))
  const group = selected > 0 && !groupIndex.has(selected) ? 0 : selected
  const title = (id:number) => groupIndex.get(id)?.name ?? special[-id]
  const favs = new Set(prefs.favs)
  const isTable = table || prefs.layout === 'Table'

  const totals = new Map<number,number>(), failed = new Map<number,number>()
  const counts = new Map<Status,number>()
  const term = query.trim().toLowerCase()
  const visible = devices.filter(d => {
    const status = statusOf(d,stats[d.id])
    const ids = new Set([0, ...d.groups])
    if (favs.has(d.id)) ids.add(-1)
    if (!d.groups.length) ids.add(-2)
    // Visiting a subgroup adds its ancestors only once, even with overlapping membership.
    for (const id of ids) {
      const parent = groupIndex.get(id)?.parent
      if (parent) ids.add(parent)
      totals.set(id,(totals.get(id) ?? 0)+1)
      if (status === 'off') failed.set(id,(failed.get(id) ?? 0)+1)
    }
    if (!ids.has(group)) return false
    counts.set(status,(counts.get(status) ?? 0)+1)
    return (!filter || status === filter) && (!term ||
      [d.ip,d.name,...Object.values(d.info ?? {}),...d.groups.map(title)].join(' ').toLowerCase().includes(term))
  })

  const direction = reverse ? -1 : 1
  function descending(a:number|null,b:number|null) {
    if (a == null || b == null) return Number(a == null) - Number(b == null)
    return (b-a)*direction
  }
  if (prefs.sort !== 'Custom order') visible.sort((a,b) => {
    switch (prefs.sort) {
      case 'Name': return byText.compare(a.name,b.name)*direction
      case 'IP address': return byText.compare(a.ip,b.ip)*direction
      case 'Highest loss': return descending(stats[a.id]?.loss,stats[b.id]?.loss)
      case 'Slowest first': return descending(stats[a.id]?.value,stats[b.id]?.value)
      default: return (severity.indexOf(statusOf(a,stats[a.id]))-severity.indexOf(statusOf(b,stats[b.id])))*direction
    }
  })

  const open = useActions()
  const report = useReport()
  const writable = snapshot.role !== 'Viewer'
  const blocked = saving || locked
  const [input,setInput] = useState('')
  const [selecting,setSelecting] = useState(false)
  const [picked,pick] = useState<number[]>([])
  const [fault,setFault] = useState('')
  const [notice,setNotice] = useState('')
  useEffect(()=>{
    if (!notice) return
    // Keep the confirmation mounted through the 200 ms fade after three seconds.
    const timer=setTimeout(()=>setNotice(''),3200)
    return ()=>clearTimeout(timer)
  },[notice])
  const anchor = useRef<number>(0)
  const scope = useRef<HTMLDivElement>(null)
  const footer = useRef<HTMLElement>(null)
  const [panelId,showPanel] = useState<number|null>(null)
  const panelDevice = devices.find(d=>d.id===panelId)
  const panelOpen = !!panelDevice
  const opener = useRef<HTMLAnchorElement>(null)
  useEffect(()=>{
    if (!panelOpen) showPanel(null)
  },[panelOpen])
  const toolbar = useRef<HTMLDivElement>(null)
  // Measure wrapped controls, including selection actions, without listening to scroll.
  useLayoutEffect(()=>{
    const top=header?.parentElement
    if (!top) return
    const list=scope.current!, tools=toolbar.current!, bar=footer.current!
    const panel=list.querySelector('.device-panel')
    const style=document.documentElement.style
    const measure=()=>{
      const heading=top.getBoundingClientRect().height
      const controls=heading+tools.getBoundingClientRect().height
      const bottom=bar.getBoundingClientRect().height
      // Keep enough room for a device when controls wrap or the page is zoomed.
      const dock=panel?.getBoundingClientRect().height ?? 0
      const reserve=dock?Math.min(180,window.innerHeight*.23):Math.max(240,window.innerHeight*.4)
      const budget=window.innerHeight-reserve-bottom-dock
      const pinned=controls<=budget
      list.toggleAttribute('data-pinned',pinned)
      style.setProperty('--inv-heading-height',heading+'px')
      style.setProperty('--inv-pinned-height',(pinned?controls+4:0)+'px')
      style.setProperty('--inv-bar-height',bottom+'px')
      style.setProperty('--inv-panel-height',dock+'px')
    }
    const observer=new ResizeObserver(measure)
    if (panel) observer.observe(panel,{box:'border-box'})
    for (const el of [top,tools,bar]) observer.observe(el,{box:'border-box'})
    window.addEventListener('resize',measure)
    measure()
    return ()=>{
      observer.disconnect()
      window.removeEventListener('resize',measure)
      list.removeAttribute('data-pinned')
      for (const key of ['--inv-heading-height','--inv-pinned-height','--inv-bar-height','--inv-panel-height']) style.removeProperty(key)
    }
  },[header,panelOpen])
  useLayoutEffect(()=>{
    if (!panelOpen || !opener.current?.isConnected) return
    // Only move the list when the dock would cover the selected device.
    const link=opener.current
    const box=link.getBoundingClientRect()
    const room=scope.current!.querySelector('.device-panel')!.getBoundingClientRect().top-8
    if (box.bottom>room) link.scrollIntoView({block:'nearest',inline:'nearest'})
  },[panelOpen,panelId])
  const selectToggle = useRef<HTMLButtonElement>(null)
  const drag = useRef<{kind:'device'|'group',id:number,revision:number} | null>(null)
  const live = new Set(devices.map(d=>d.id))
  const ids = picked.filter(id=>live.has(id))
  const chosen = new Set(ids)
  const outside = ids.length - visible.filter(d=>chosen.has(d.id)).length
  const sourceGroup = Math.max(0,group)
  const allPaused = devices.every(d=>d.paused)

  function selectMode(enable:boolean) {
    if (enable) showPanel(null)
    setSelecting(enable)
    pick([])
    anchor.current=0
    selectToggle.current?.focus()
  }
  function selectFiltered() {
    pick([...new Set([...ids,...visible.map(d=>d.id)])])
  }
  function chooseDevice(id:number,range:boolean) {
    // Use the visible order, including per-site sections and collapsed rows.
    const order=Array.from(scope.current!.querySelectorAll<HTMLElement>('[data-device]'),el=>Number(el.dataset.device))
    const a=order.indexOf(anchor.current), b=order.indexOf(id)
    pick(range && a>=0 && b>=0
      ? [...new Set([...ids,...order.slice(Math.min(a,b),Math.max(a,b)+1)])]
      : toggle(ids,id))
    anchor.current=id
  }
  function keyDown(e:KeyboardEvent<HTMLDivElement>) {
    if (!selecting || e.defaultPrevented) return
    if (e.key==='Escape') {
      e.preventDefault()
      selectMode(false)
    } else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase()==='a' &&
        !(e.target as Element).closest('input:not([type=checkbox]),select,textarea,[contenteditable]')) {
      e.preventDefault()
      selectFiltered()
    }
  }
  async function move(id:number,to:number,targetGroup?:number,append=false) {
    if (!writable || blocked || !live.has(id)) return
    const next=structuredClone(config)
    const index=devices.findIndex(d=>d.id===id)
    const d=next.devices[index]
    setNotice('')
    setFault('')
    if (targetGroup===-1) {
      if (!favs.has(id)) updatePrefs({favs:[...prefs.favs,id]})
      return
    }
    if (targetGroup!==undefined) {
      if (targetGroup!==-2 && !groupIndex.has(targetGroup)) return
      d.groups=targetGroup===-2 ? [] : append ? [...new Set([...d.groups,targetGroup])] : [targetGroup]
    } else {
      if (index===to || to<0 || to>=devices.length) return
      next.devices.splice(index,1)
      next.devices.splice(to,0,d)
    }
    try {
      await save(next)
      if (targetGroup===undefined) {
        updatePrefs({sort:'Custom order'})
        reverseOrder(false)
      }
      setNotice(targetGroup===undefined?'Custom order saved':'Device groups saved')
    } catch (e) {
      setFault((e as Error).message)
    }
  }
  async function moveGroup(id:number,target:number,trigger?:HTMLButtonElement) {
    if (!writable || blocked || selecting || error) return
    const ordered=reorderGroups(groups,id,target)
    if (ordered===groups) return
    setNotice('')
    setFault('')
    try {
      await save({...config,groups:ordered})
      setNotice('Group order saved')
      if (trigger) requestAnimationFrame(()=>{
        if (trigger.isConnected && (document.activeElement===trigger || document.activeElement===document.body)) {
          trigger.focus({preventScroll:true})
          trigger.scrollIntoView({block:'nearest'})
        }
      })
    } catch (e) {
      setFault((e as Error).message)
    }
  }
  function endDrag() {
    drag.current=null
    groupRail?.classList.remove('dragging')
    for (const root of [scope.current,groupRail]) {
      root?.querySelectorAll('.inv-over').forEach(el=>el.classList.remove('inv-over'))
    }
  }
  function dropTarget(id:number,isGroup=false) {
    function accepts(source:NonNullable<typeof drag.current>){
      if (blocked || !writable || id===0) return false
      if (source.kind==='device') return true
      const from=groupIndex.get(source.id),to=groupIndex.get(id)
      return isGroup && !selecting && !error && !!from && !!to && from!==to && (from.parent||0)===(to.parent||0)
    }
    return {
      onDragOver(e:DragEvent<HTMLElement>) {
        if (!drag.current || !accepts(drag.current)) return
        e.preventDefault()
        e.dataTransfer.dropEffect=drag.current.kind==='device' && isGroup && e.ctrlKey ? 'copy' : 'move'
        e.currentTarget.classList.add('inv-over')
      },
      onDragLeave(e:DragEvent<HTMLElement>) {e.currentTarget.classList.remove('inv-over')},
      onDrop(e:DragEvent<HTMLElement>) {
        e.preventDefault()
        e.currentTarget.classList.remove('inv-over')
        const source=drag.current
        endDrag()
        if (!source || !accepts(source)) return
        if (source.revision!==config.revision) {
          setFault('Settings changed. Check the device order and groups before moving again.')
          return
        }
        if (source.kind==='group') return void moveGroup(source.id,id)
        void move(source.id,devices.findIndex(d=>d.id===id),isGroup?id:undefined,e.ctrlKey)
      }
    }
  }
  function events(d:Device) {
    return {
      'data-device':d.id,
      ...dropTarget(d.id),
      draggable:writable && !selecting && !blocked,
      onDragStart(e:DragEvent<HTMLElement>) {
        if (!writable || selecting || blocked) {e.preventDefault();return}
        drag.current={kind:'device',id:d.id,revision:config.revision}
        groupRail?.classList.add('dragging')
        e.dataTransfer.effectAllowed='copyMove'
        e.dataTransfer.setData('text/plain',String(d.id))
      },
      onDragEnd:endDrag,
      onClickCapture(e:MouseEvent<HTMLElement>) {
        if (!selecting || (e.target as Element).closest('button,input')) return
        e.preventDefault()
        chooseDevice(d.id,e.shiftKey)
      }
    }
  }
  function options(d:Device) {
    if (selecting) return <input type="checkbox" aria-label={'Select '+d.name} checked={chosen.has(d.id)}
      onChange={e=>chooseDevice(d.id,(e.nativeEvent as globalThis.MouseEvent).shiftKey)}/>
    return <>{favourite(d)}<button className="icon" aria-label={(writable?'Edit ':'View ')+d.name}
      title={writable?'Device settings':'Device information'} onClick={()=>open.edit(d)}>
      {!isTable?<EllipsisVertical/>:writable?<Pencil/>:<Info/>}
    </button></>
  }

  function clear() {
    search('')
    filterBy(undefined)
  }
  function chooseGroup(id:number) {
    showPanel(null)
    choose(id)
    clear()
    if (groupRail) window.scrollTo(0,0)
    else if (matchMedia('(max-width: 940px)').matches) expand(false)
  }
  function groupRow(id:number,nested=false) {
    const children = id > 0 && !nested ? groups.filter(g=>g.parent === id) : []
    const siblings=id>0 ? groups.filter(g=>(g.parent||0)===(groupIndex.get(id)?.parent||0)) : []
    const movable=writable && !blocked && !selecting && !error && siblings.length>1
    const closed = prefs.closed.includes(id)
    const Arrow = closed ? ChevronRight : ChevronDown
    const Symbol = id === -1 ? Star : id === 0 ? Server : Folder
    return <div key={id} className={nested?'inv-subgroup':''}>
      <div className="inv-group" {...dropTarget(id,true)}>
        <button onClick={()=>chooseGroup(id)} aria-pressed={group===id} title={title(id)}
          draggable={movable}
          aria-keyshortcuts={movable?'Alt+ArrowUp Alt+ArrowDown':undefined}
          aria-description={movable?'Drag or use Alt and the up or down arrow to reorder this list for everyone.':undefined}
          onKeyDown={e=>{
            if (!movable || !e.altKey || e.ctrlKey || e.metaKey || e.shiftKey || !['ArrowUp','ArrowDown'].includes(e.key)) return
            e.preventDefault()
            const target=siblings.findIndex(g=>g.id===id)+(e.key==='ArrowUp'?-1:1)
            if (siblings[target]) void moveGroup(id,siblings[target].id,e.currentTarget)
          }}
          onDragStart={e=>{
            if (!movable) {e.preventDefault();return}
            drag.current={kind:'group',id,revision:config.revision}
            e.dataTransfer.effectAllowed='move'
            e.dataTransfer.setData('text/plain',String(id))
          }}
          onDragEnd={endDrag}>
          <Symbol/><span>{title(id)}</span>
          {failed.has(id) && <b className="inv-failed">{failed.get(id)} offline</b>}
          <small>{totals.get(id) ?? 0}</small>
        </button>
        {id>0 && writable && <button className="icon" disabled={blocked} onClick={()=>open.group(id)}
          aria-label={'Manage '+title(id)} title={'Manage '+title(id)}><Pencil/></button>}
        {children.length > 0 && <button aria-expanded={!closed} className="icon"
          aria-label={(closed?'Expand ':'Collapse ')+title(id)}
          onClick={()=>updatePrefs({closed:toggle(prefs.closed,id)})}><Arrow/></button>}
      </div>
      {!closed && children.map(g=>groupRow(g.id,true))}
    </div>
  }

  function name(d:Device) {
    const type=d.info?.type
    const Icon=type && Object.hasOwn(types,type) ? types[type] : LayoutGrid
    return <strong className="inv-name" title={d.name}>
      {prefs.typeIcons && type && <Icon role="img" aria-label={type}/>}
      <span>{d.name}</span>{d.info?.notes && <FileText role="img" aria-label="Device notes available"/>}
    </strong>
  }
  function favourite(d:Device) {
    return <button className="icon inv-fav" aria-pressed={favs.has(d.id)}
      aria-label={'Favourite '+d.name} title={favs.has(d.id)?'Remove from favourites':'Add to favourites'}
      onClick={()=>updatePrefs({favs:toggle(prefs.favs,d.id)})}><Star/></button>
  }
  function reason(m:Metric) {
    if (m.upstream) return 'Via '+m.upstream
    if (m.kind === 'stale') return 'No recent result'
    if (m.kind === 'hold') return ''
    return m.why
  }
  function currentDetails(d:Device,m:Metric) {
    if (error || d.paused) return ''
    return [reason(m),liveTiming(m,snapshot.serverTime)].filter(Boolean).join(' · ')
  }

  // Only a route identifier and entry key travel in browser history.
  const origin={inventory:table?'devices':'dashboard',entry:key} as const
  function rememberView() {
    views.delete(key)
    views.set(key,{table,query,filter,group,expanded,folded,reverse,scrollY:window.scrollY})
    if (views.size>20) views.delete(views.keys().next().value!)
    return origin
  }
  function deviceLink(id:number) {
    function onClick(event:MouseEvent<HTMLAnchorElement>) {
      if (selecting || event.defaultPrevented || event.button!==0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
      if (!prefs.devicePanel || !fitsPanel()) return rememberView()
      event.preventDefault()
      opener.current=event.currentTarget
      showPanel(id)
    }
    return {draggable:false,tabIndex:selecting?-1:undefined,to:'/devices/'+id,state:origin,onClick,
      'aria-current':panelId===id || undefined}
  }
  function closePanel() {
    showPanel(null)
    const target=opener.current?.isConnected?opener.current:selectToggle.current
    target?.focus({preventScroll:true})
  }

  function tile(d:Device) {
    const m=stats[d.id], status=statusOf(d,m)
    const policy=effective(config,d)
    const value=status==='hold'||status==='paused'||status==='stale'?null:m?.value
    const unknown=m&&(status==='stale'||coverage(m)==='Unknown')
    const info=m&&[currentDetails(d,m),m.skip && m.skip+' skipped',m.checkErrors && m.checkErrors+' check errors'].filter(Boolean).join(' · ')
    return <article key={d.id} className="inv-tile" data-kind={status} {...events(d)}>
      <Link {...deviceLink(d.id)}>
        <div className="inv-title">
          {name(d)}
          {d.name!==d.ip&&<small className="inv-address" title={d.ip}>{d.ip}</small>}
        </div>
        <div className="inv-overview">
          <div className="inv-reading">
            <strong title={ms(value)}>{tileTime(value)}{value!=null&&<> <span>ms</span></>}</strong>
            <Badge status={status}/>
          </div>
          {(info||unknown)&&<small className="inv-info">
            {info}{info&&unknown&&' · '}{unknown&&<span>Coverage unknown</span>}
          </small>}
          {!!m?.previous&&<small className="inv-info">Last reply · {new Date(m.previous*1000).toLocaleString()} · {ms(m.previousValue)}</small>}
          <div className="inv-trend">
            {m&&<Spark metric={m} warn={policy.warn} critical={policy.critical}/>}
          </div>
          <TileStats metric={m}/>
        </div>
      </Link>
      <div className="inv-options">
        {unknown&&!selecting&&<InfoTip label="Coverage unknown">
          <strong>Coverage unknown</strong>
          <p>PingDesk can’t confirm what share of scheduled checks ran. This alone doesn’t mean the device was offline.</p>
        </InfoTip>}
        {options(d)}
      </div>
    </article>
  }
  function heading(label:string,index:number) {
    const sort=columns[index], active=sort===prefs.sort
    const ascending=reverse !== (index<3)
    const Icon=active ? (ascending?ArrowUp:ArrowDown) : ArrowUpDown
    return <th key={label} scope="col" aria-sort={active ? (ascending?'ascending':'descending') : undefined}>
      <button onClick={()=>{reverseOrder(active && !reverse);updatePrefs({sort})}}>{label}<Icon/></button>
    </th>
  }
  function dataTable(rows:Device[]) {
    return <div className="tablebox inv-table" tabIndex={0} role="region" aria-label="Device readings">
      <table>
        <thead><tr>{['Device','Address','Status','Last','Loss'].map(heading)}
          {['Coverage','Skipped','Check errors','Min','Average','Max','Jitter','Interval','Groups'].map(l=><th key={l} scope="col">{l}</th>)}
        </tr></thead>
        <tbody>{rows.map(d=>{
          const m=stats[d.id], status=statusOf(d,m)
          const details=m && currentDetails(d,m)
          return <tr key={d.id} {...events(d)}>
            <th scope="row"><div>{options(d)}<Link {...deviceLink(d.id)}>{name(d)}</Link></div></th>
            <td>{d.ip}</td><td><Badge status={status}/>{details && <small>{details}</small>}</td>
            <td>{status==='stale'?'—':ms(m?.value)}</td><td>{percent(m?.loss)}</td><td>{status==='stale'?'Unknown':m ? coverage(m) : '—'}</td>
            <td>{m?.skip ?? '—'}</td><td>{m?.checkErrors ?? '—'}</td>
            <td>{ms(m?.min)}</td><td>{ms(m?.avg)}</td><td>{ms(m?.max)}</td><td>{ms(m?.jitter)}</td>
            <td>{effective(config,d).interval} s</td><td>{d.groups.map(title).join(', ') || 'Ungrouped'}</td>
          </tr>
        })}</tbody>
      </table>
    </div>
  }
  function block(rows:Device[]) {
    if (isTable) return dataTable(rows)
    const style={'--cols':prefs.cols || undefined} as CSSProperties
    return <div className="inv-grid" data-layout={prefs.layout} style={style}>{rows.map(tile)}</div>
  }
  function grouped() {
    const buckets = new Map<number,Device[]>()
    for (const d of visible) {
      const id=d.groups.find(id=>group<=0 || id===group || groupIndex.get(id)?.parent===group) ?? -2
      const parent=groupIndex.get(id)?.parent
      const key=parent && parent!==group ? parent : id
      if (!buckets.has(key)) buckets.set(key,[])
      buckets.get(key)!.push(d)
    }
    return [...groupTree(groups).map(g=>g.id),-2].filter(id=>buckets.has(id)).map(id=>{
      const rows=buckets.get(id)!
      const closed=folded.includes(id), Chevron=closed?ChevronRight:ChevronDown
      return <section className="inv-section" key={id}>
        <h3><button aria-expanded={!closed} onClick={()=>fold(toggle(folded,id))}>
          <Chevron/>{title(id)} · {rows.length}</button></h3>
        {!closed && block(rows)}
      </section>
    })
  }

  const groupList=<section hidden={!groupRail&&!expanded} id="inv-groups" aria-label="Device groups">
    {groupRow(0)}{groupRow(-1)}
    <div className="inv-group-heading">
      Groups
      {writable && <button className="icon" aria-label="New group" title="New group" disabled={blocked}
        onClick={()=>open.group(0)}><Plus/></button>}
    </div>
    {groups.filter(g=>!g.parent).map(g=>groupRow(g.id))}
    {groupRow(-2)}
    {writable && <small className="inv-drop-help">Drag to move.</small>}
  </section>
  const controls=<>
      <h1>{title(group)} <span className="muted">· {visible.length} of {devices.length}</span></h1>
      {writable ? <form className="row inv-add" onSubmit={e=>{e.preventDefault();open.add(input,sourceGroup);setInput('')}}>
        <input aria-label="New targets" placeholder="IP address or hostname" value={input}
          disabled={blocked} onChange={e=>setInput(e.target.value)} onPaste={e=>{
            const text=e.clipboardData.getData('text')
            if (/[\n\r\t,]/.test(text)) {e.preventDefault();open.add(text,sourceGroup)}
          }}/>
        <button className="primary" disabled={blocked}><Plus/>Add devices</button>
        {devices.length>0 && <button type="button" onClick={open.pauseAll} disabled={blocked}>
          {allPaused?<Play/>:<Pause/>}{allPaused?'Resume all':'Pause all'}
        </button>}
      </form> : <small>Read only</small>}
    </>
  return <div className="inventory" ref={scope} onKeyDown={keyDown} data-selecting={selecting}>
    {header && createPortal(controls,header)}
    {error && <strong>Last known readings · {new Date(snapshot.serverTime*1000).toLocaleString()}</strong>}
    <div className="inv-toolbar" ref={toolbar}>
      <div className="row inv-tools">
        {!groupRail && <button aria-expanded={expanded} aria-controls="inv-groups" onClick={()=>{
          if (!expanded) window.scrollTo(0,0)
          expand(!expanded)
        }}>
          <Folder/>Groups
        </button>}
        {(devices.length>0 || selecting) && <button aria-pressed={selecting} ref={selectToggle} onClick={()=>selectMode(!selecting)}>
          <CheckSquare/>{selecting?'Done':'Select'}
        </button>}
        <label className="inv-search"><Search/><input aria-label="Filter devices" type="search"
          placeholder="Filter devices…" value={query} onChange={e=>search(e.target.value)}/></label>
        <select aria-label="Sort devices" value={prefs.sort}
          onChange={e=>{reverseOrder(false);updatePrefs({sort:e.target.value})}}>
          {sortOptions.map(s=><option key={s}>{s}</option>)}
        </select>
        <HistoryPicker devices={visible} rememberView={rememberView}/>
        <button disabled={!visible.length} onClick={()=>report({ids:visible.map(d=>d.id),scope:'selected'})}>Export</button>
        {(query || filter) && <button onClick={clear}><X/>Clear filters</button>}
        <button className="icon" title="Group devices by site" aria-label="Group devices by site"
          aria-pressed={prefs.grouped} onClick={()=>updatePrefs({grouped:!prefs.grouped})}><Layers/></button>
        {!table && <>
          {!isTable && <select aria-label="Columns" value={prefs.cols} onChange={e=>updatePrefs({cols:+e.target.value})}>
            <option value="0">Auto columns</option>
            {[2,3,4,5,6,7].map(n=><option key={n} value={n}>{n} columns</option>)}
          </select>}
          <div className="inv-view">
            <button className="icon" aria-label="Tile view" title="Tile view" aria-pressed={!isTable}
              onClick={()=>updatePrefs({layout:'Standard'})}><LayoutGrid/></button>
            <button className="icon" aria-label="Table view" title="Table view" aria-pressed={isTable}
              onClick={()=>updatePrefs({layout:'Table'})}><Table2/></button>
          </div>
        </>}
      </div>
      {(selecting || (open.undo && writable)) && <div className="row inv-selection">
        {selecting && <>
          <strong role="status">{ids.length} selected{outside>0 && ' · '+outside+' outside filter'}</strong>
          <button onClick={selectFiltered}>Select filtered</button>
          <button onClick={()=>{pick([]);anchor.current=0}}>Clear selection</button>
          {ids.length>0 && <button onClick={()=>report({ids,scope:'selected'})}>Export selected</button>}
          {ids.length>0 && writable && <button className="primary" disabled={blocked} onClick={()=>open.bulk(ids)}>Edit selected</button>}
          {ids.length===1 && writable && <select aria-label="Move to position" value="" disabled={blocked}
            onChange={e=>void move(ids[0],Number(e.target.value))}>
            <option disabled value="">Move to position</option>
            {devices.map((d,i)=><option value={i} key={d.id}>{i+1} · {d.name}</option>)}
          </select>}
        </>}
        {writable && open.undo && <button disabled={blocked} onClick={open.undo}><Undo2/>Undo bulk changes</button>}
      </div>}
    </div>
    {fault && <div className="alert row" role="alert">{fault}<button onClick={()=>setFault('')}>Dismiss</button></div>}
    <div className="inv-body">
      {groupRail ? createPortal(groupList,groupRail) : groupList}
      <div className="inv-content">
        {visible.length===0 ? <section className="panel inv-empty">
          <Server/><h3>{!devices.length ? 'No devices configured' : query || filter ? 'No matching devices' : 'No devices in this group'}</h3>
          {!query && !filter && writable && <button className="primary" disabled={blocked} onClick={()=>open.add('',sourceGroup)}>Add a device</button>}
        </section> : prefs.grouped ? grouped() : block(visible)}
      </div>
    </div>
    {panelDevice && <DevicePanel device={panelDevice} close={closePanel}/>}
    <footer ref={footer} className="inv-footer">
      {notice && <div className="inv-notice" role="status">
        <CircleCheck aria-hidden/>{notice}
        <button className="icon" aria-label="Dismiss" onClick={()=>setNotice('')}><X/></button>
      </div>}
      <button onClick={()=>{
        chooseGroup(0);fold([]);reverseOrder(false);selectMode(false);expand(false)
        updatePrefs({sort:defaults.sort,layout:defaults.layout,grouped:false,cols:0,closed:[]})
      }}><RotateCcw/>Reset dashboard view</button>
      <StatusFilters counts={counts} filter={filter} filterBy={filterBy}/>
      <small>{effective(config).interval} s default interval</small>
    </footer>
  </div>
}
