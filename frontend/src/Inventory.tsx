import { useState, type CSSProperties } from 'react'
import { Link } from 'react-router'
import {
  AlertOctagon, ArrowDown, ArrowUp, ArrowUpDown, BatteryCharging, Box, BrickWall,
  Camera, ChevronDown, ChevronRight, CircleCheck, CircleHelp, CirclePause, CircleX,
  Clock, FileText, Folder, Globe, HardDrive, Layers, LayoutGrid, Monitor,
  Network, Printer, Router, Search, Server, Star, Table2, TriangleAlert,
  Unplug, Wifi, Wrench, X, type LucideIcon
} from 'lucide-react'
import { effective, type Device, type Kind, type Metric } from './model'
import { useDesk } from './desk'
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
const statusOf = (d: Device,m: Metric):Status => d.paused ? 'paused' : m?.kind ?? 'hold'

function Badge({status,summary=false}:{status:Status,summary?:boolean}) {
  const [label, Icon] = labels[status]
  return <span className="inv-badge" data-kind={status}><Icon/>{summary && status==='upstream' ? 'Upstream' : label}</span>
}

// Batch bars by outcome into SVG paths so a large dashboard does not create
// sixty new DOM nodes per tile. A missed slot is never drawn as a failed probe.
function Spark({metric, warn, critical}:{metric:Metric, warn:number, critical:number}) {
  const height = (v:number) => Math.max(2, Math.round(v / Math.max(10,metric.max ?? 0) * 32))
  const bars: Record<string,string> = {}
  metric.bins.forEach((b,i) => {
    function bar(kind:string, h:number, y=34) {
      bars[kind] = (bars[kind] ?? '') + 'M' + (i+.5) + ' ' + y + 'v-' + h
    }
    if (b.n && b.peak != null) bar(b.peak > critical ? 'critical' : b.peak > warn ? 'warn' : 'on', height(b.peak))
    if (b.l) bar('off', b.n ? 4 : 32, b.n ? 4 : 34)
    if (b.errors) bar('error',3,39)
    if (b.skipped || b.p || b.unknown) bar('hold',2,42)
  })
  const width = metric.bins.length || 1
  return <svg className="inv-spark" viewBox={'0 0 '+width+' 42'} preserveAspectRatio="none" aria-hidden>
    {Object.entries(bars).map(([key,d]) => <path key={key} data-kind={key} strokeWidth=".64" d={d}/>)}
    {metric.high > 0 && warn <= (metric.max ?? 0) && <path data-kind="warn" strokeDasharray="1 1" d={'M0 '+(34-height(warn))+'h'+width}/>}
  </svg>
}

const byText = new Intl.Collator(undefined,{numeric:true})
const sortOptions = ['Custom order','Name','IP address','Offline first','Highest loss','Slowest first']
const columns = ['Name','IP address','Offline first','Slowest first','Highest loss']
const special = ['All devices','Favourites','Ungrouped']

export function Inventory({table}:{table:boolean}) {
  const {snapshot,prefs,updatePrefs,error} = useDesk()
  const {config} = snapshot
  const stats = snapshot.stats ?? {}
  const {devices,groups} = config
  const [query,search] = useState('')
  const [filter,filterBy] = useState<Status>()
  const [selected,choose] = useState(0)
  const [expanded,expand] = useState(false)
  const [folded,fold] = useState<number[]>([])
  const [reverse,reverseOrder] = useState(false)
  const groupIndex = new Map(groups.map(g=>[g.id,g]))
  const group = selected > 0 && !groupIndex.has(selected) ? 0 : selected
  const title = (id:number) => groupIndex.get(id)?.name ?? special[-id]
  const favs = new Set(prefs.favs)
  const isTable = table || prefs.layout === 'Table'

  const totals = new Map<number,number>(), failed = new Map<number,number>()
  const counts = new Map<Status,number>()
  const term = query.trim().toLowerCase()
  const visible = devices.filter(d => {
    const ids = new Set([0, ...d.groups])
    if (favs.has(d.id)) ids.add(-1)
    if (!d.groups.length) ids.add(-2)
    // Visiting a subgroup adds its ancestors only once, even with overlapping membership.
    for (const id of ids) {
      const parent = groupIndex.get(id)?.parent
      if (parent) ids.add(parent)
      totals.set(id,(totals.get(id) ?? 0)+1)
      if (stats[d.id]?.kind === 'off') failed.set(id,(failed.get(id) ?? 0)+1)
    }
    if (!ids.has(group)) return false
    const status = statusOf(d,stats[d.id])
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

  function clear() {
    search('')
    filterBy(undefined)
  }
  function chooseGroup(id:number) {
    choose(id)
    clear()
    if (matchMedia('(max-width: 900px)').matches) expand(false)
  }
  function groupRow(id:number,nested=false) {
    const children = id > 0 && !nested ? groups.filter(g=>g.parent === id) : []
    const closed = prefs.closed.includes(id)
    const Arrow = closed ? ChevronRight : ChevronDown
    const Symbol = id === -1 ? Star : id === 0 ? Server : Folder
    return <div key={id} className={nested?'inv-subgroup':''}>
      <div className="inv-group">
        <button onClick={()=>chooseGroup(id)} aria-pressed={group===id} title={title(id)}>
          <Symbol/><span>{title(id)}</span>
          {failed.has(id) && <b className="inv-failed">{failed.get(id)} offline</b>}
          <small>{totals.get(id) ?? 0}</small>
        </button>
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
  function tile(d:Device) {
    const m=stats[d.id], status=statusOf(d,m)
    if (!m) return <article key={d.id} className="inv-tile">
      <Link to={'/devices/'+d.id}>{name(d)}<small className="inv-address">{d.ip}</small>
        <div className="inv-reading"><strong>—</strong><Badge status={status}/></div>
      </Link>
      {favourite(d)}
    </article>
    const policy=effective(config,d)
    const elapsed = Math.max(0,snapshot.serverTime - m.since)
    const duration = elapsed >= 3600 ? Math.floor(elapsed/3600)+'h '+Math.floor(elapsed/60)%60+'m' : elapsed >= 60 ? Math.floor(elapsed/60)+'m' : elapsed+'s'
    const info=[reason(m),status==='on' && Number.isFinite(elapsed) && 'Up '+duration, status==='off' && Number.isFinite(elapsed) && 'Down '+duration, m.skip && m.skip+' skipped', m.checkErrors && m.checkErrors+' check errors',
      coverage(m)==='Unknown' && 'Coverage unknown'].filter(Boolean).join(' · ')
    return <article key={d.id} className="inv-tile">
      <Link to={'/devices/'+d.id}>
        {name(d)}
        <small className="inv-address" title={d.ip}>{d.ip}</small>
        <div className="inv-reading">
          <strong>{status==='hold'||status==='paused'||status==='stale'?'—':ms(m.value)}</strong>
          <Badge status={status}/>
        </div>
        <Spark metric={m} warn={policy.warn} critical={policy.critical}/>
        <div className="inv-metrics">{['Min','Avg','Max','Jitter','Loss'].map((label,i) => {
          const v=[m.min,m.avg,m.max,m.jitter,m.loss][i]
          return <span key={label} title={label+' '+(i===4?percent(v):ms(v))}>{label}
            <b>{i===4 ? percent(v) : v==null ? '—' : +v.toPrecision(3)}</b>
          </span>
        })}</div>
        {info && <small className="inv-info">{info}</small>}
        {!!m.previous && <small className="inv-info">Last reply · {new Date(m.previous*1000).toLocaleString()} · {ms(m.previousValue)}</small>}
      </Link>
      {favourite(d)}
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
          const m=stats[d.id]
          return <tr key={d.id}>
            <th scope="row"><div>{favourite(d)}<Link to={'/devices/'+d.id}>{name(d)}</Link></div></th>
            <td>{d.ip}</td><td><Badge status={statusOf(d,m)}/>{m && reason(m) && <small>{reason(m)}</small>}</td>
            <td>{ms(m?.value)}</td><td>{percent(m?.loss)}</td><td>{m ? coverage(m) : '—'}</td>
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
    return [...buckets].map(([id,rows])=>{
      const closed=folded.includes(id), Chevron=closed?ChevronRight:ChevronDown
      return <section className="inv-section" key={id}>
        <h3><button aria-expanded={!closed} onClick={()=>fold(toggle(folded,id))}>
          <Chevron/>{title(id)} · {rows.length}</button></h3>
        {!closed && block(rows)}
      </section>
    })
  }

  return <div className="inventory">
    <div className="row spread">
      <h2>{title(group)} <span className="muted">· {visible.length} of {devices.length}</span></h2>
      <small>{effective(config).interval} s default interval · {config.keep} days retained</small>
    </div>
    {error && <strong>Last known readings · {new Date(snapshot.serverTime*1000).toLocaleString()}</strong>}
    <div className="inv-summary" role="group" aria-label="Filter by status">
      {(Object.keys(labels) as Status[]).map(status=>
        <button key={status} aria-pressed={filter===status}
          onClick={()=>filterBy(filter===status ? undefined : status)}>
          <Badge status={status} summary/><b>{counts.get(status) ?? 0}</b>
        </button>)}
    </div>
    <div className="row inv-tools">
      <button aria-expanded={expanded} aria-controls="inv-groups" onClick={()=>expand(!expanded)}>
        <Folder/>Groups
      </button>
      <label className="inv-search"><Search/><input aria-label="Filter devices" type="search"
        placeholder="Filter devices…" value={query} onChange={e=>search(e.target.value)}/></label>
      <select aria-label="Sort devices" value={prefs.sort}
        onChange={e=>{reverseOrder(false);updatePrefs({sort:e.target.value})}}>
        {sortOptions.map(s=><option key={s}>{s}</option>)}
      </select>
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
    <div className="inv-body">
      <section hidden={!expanded} id="inv-groups" aria-label="Device groups">
        {groupRow(0)}{groupRow(-1)}{groups.filter(g=>!g.parent).map(g=>groupRow(g.id))}{groupRow(-2)}
      </section>
      <div className="inv-content">
        {visible.length===0 ? <section className="panel inv-empty">
          <Server/><h3>{!devices.length ? 'No devices configured' : query || filter ? 'No matching devices' : 'No devices in this group'}</h3>
          {(query || filter) && <button onClick={clear}>Clear filters</button>}
        </section> : prefs.grouped ? grouped() : block(visible)}
      </div>
    </div>
  </div>
}
