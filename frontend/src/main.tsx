import {Fragment,useEffect,useState,useRef,useMemo} from 'react'
import {createRoot} from 'react-dom/client'
import {HashRouter,Link,NavLink,Routes,Route,Navigate,useLocation,matchPath} from 'react-router'
import {QueryClient,QueryClientProvider,useQuery} from '@tanstack/react-query'
import {Activity,LayoutDashboard,Server,TriangleAlert,ChartNoAxesCombined,Settings2,HardDrive,Menu,
  PanelLeftClose,PanelLeftOpen,Moon,Sun,RefreshCw,LogOut} from 'lucide-react'
import {api,useMonitor} from './api'
import {Feedback,Dialog,persist,readPreference} from './ui'
import './style.css'
import {Workspace} from './desk'
import {ActionProvider} from './actions'
import {ReportProvider} from './reports'
import {OutagePage} from './outages'
import {Settings,System} from './Admin'
import {Detail} from './Detail'
import {Inventory,type InventoryView} from './Inventory'
import {Login} from './Login'

const client=new QueryClient({defaultOptions:{
  queries:{retry:false,refetchOnWindowFocus:false,refetchOnReconnect:false,networkMode:'always'},
  mutations:{retry:false,networkMode:'always'}
}})
const links=[
  ['Dashboard','/',LayoutDashboard],['Devices','/devices',Server],['Outages','/outages',TriangleAlert],
  ['Reports','/reports',ChartNoAxesCombined],['Settings','/settings',Settings2],['System','/system',HardDrive]
] as const

const narrowScreen=matchMedia('(max-width:940px)')

function Shell(){
  const monitor=useMonitor()
  const {snapshot,error,refresh}=monitor
  const [collapsed,collapse]=useState(()=>readPreference('PingDesk.rail',false))
  const [mobile,open]=useState(false)
  const [narrow,setNarrow]=useState(narrowScreen.matches)
  const [groupRail,setGroupRail]=useState<HTMLDivElement|null>(null)
  useEffect(()=>{
    function resize(){
      setNarrow(narrowScreen.matches)
      if (!narrowScreen.matches) open(false)
    }
    narrowScreen.addEventListener('change',resize)
    return ()=>narrowScreen.removeEventListener('change',resize)
  },[])
  const [dark,setDark]=useState(()=>readPreference('PingDesk.dark',matchMedia('(prefers-color-scheme: dark)').matches))
  const [logoutError,setLogoutError]=useState('')
  const [leaving,leave]=useState(false)
  const location=useLocation()
  const dashboard=matchPath('/',location.pathname)
  const inventory=dashboard||matchPath('/devices',location.pathname)
  const views=useMemo(()=>new Map<string,InventoryView>(),[snapshot?.user])
  const main=useRef<HTMLElement>(null)
  const [dashboardHeader,setDashboardHeader]=useState<HTMLDivElement|null>(null)
  useEffect(()=>{document.documentElement.dataset.theme=dark?'dark':'light';persist('PingDesk.dark',dark)},[dark])
  useEffect(()=>persist('PingDesk.rail',collapsed),[collapsed])
  useEffect(()=>{
    open(false)
    main.current?.focus({preventScroll:true})
    if(!inventory)window.scrollTo(0,0)
  },[location.key])
  if(!snapshot)return <main><Feedback error={error} retry={refresh}/></main>
  const pages=links.filter(([name])=>name!=='System'||snapshot.role==='Admin')
  const heading=pages.find(([,path])=>path===location.pathname)?.[0]??'Devices'
  const brand=<Link to="/" className="brand" aria-label="PingDesk" title="Return to dashboard">
    <Activity/><span>PingDesk</span>
  </Link>
  const navigation=<nav aria-label="Main">{pages.map(([label,path,Icon])=>
    <Fragment key={path}>
      <NavLink to={path} title={label} aria-label={label} onClick={()=>open(false)}>
        <Icon/><span>{label}</span>
      </NavLink>
      {path==='/' && dashboard && !collapsed && !narrow &&
        <div className="group-rail" ref={setGroupRail}/>}
    </Fragment>)}</nav>
  async function logout(){
    leave(true)
    try{await api('logout',{},AbortSignal.timeout(30000));window.location.reload()}
    catch(e){setLogoutError((e as Error).message);leave(false)}
  }
  return <div className={'app'+(collapsed?' collapsed':'')}>
    <a href="#workspace" className="skip" onClick={e=>{e.preventDefault();main.current?.focus()}}>Skip navigation</a>
    <aside className="rail">
      {brand}
      {navigation}
      <button className="collapse" aria-label={collapsed?'Expand sidebar':'Collapse sidebar'} aria-expanded={!collapsed} onClick={()=>collapse(!collapsed)}>
        {collapsed?<PanelLeftOpen/>:<PanelLeftClose/>}<span>Collapse</span>
      </button>
    </aside>
    {mobile&&narrow&&<Dialog title={brand} close={()=>open(false)}>{navigation}</Dialog>}
    <div className="body">
      <header className="row">
        <button onClickCapture={e=>e.currentTarget.focus()} aria-label="Open navigation" className="icon mobile" onClick={()=>open(true)}><Menu/></button>
        {inventory ? <div className="dashboard-header" ref={setDashboardHeader}/> :
          <><h1>{heading}</h1><span className="grow"/></>}
        <small className="updated">Updated {new Date(snapshot.serverTime*1000).toLocaleTimeString()}</small>
        <button className="icon" aria-label="Refresh status" title="Refresh status" onClick={refresh}><RefreshCw/></button>
        <button className="icon" aria-label={dark?'Use light theme':'Use dark theme'} title="Switch theme" onClick={()=>setDark(!dark)}>{dark?<Sun/>:<Moon/>}</button>
        <div className="identity"><strong>{snapshot.user}</strong><small>{snapshot.role}</small></div>
        <button className="icon" aria-label="Sign out" title="Sign out" disabled={leaving} onClick={logout}><LogOut/></button>
      </header>
      <main id="workspace" ref={main} tabIndex={-1}>
        {(error||snapshot.error||logoutError)&&<Feedback error={error||snapshot.error||logoutError} retry={refresh}/>}
        <Workspace snapshot={snapshot} monitor={monitor}><ActionProvider><ReportProvider><Routes>
          <Route path="/" element={<Inventory key={location.key} views={views} table={false} header={dashboardHeader} groupRail={groupRail}/>}/>
          <Route path="/devices/:id" element={<Detail/>}/>
          <Route path="/devices" element={<Inventory key={location.key} views={views} table header={dashboardHeader}/>}/>
          <Route path="/settings" element={<Settings/>}/>
          {snapshot.role==='Admin'&&<Route path="/system" element={<System/>}/>}
          <Route path="/outages" element={<OutagePage/>}/>
          <Route path="/reports" element={<></>}/>
          <Route path="*" element={<Navigate to="/" replace/>}/>
        </Routes></ReportProvider></ActionProvider></Workspace>
      </main>
    </div>
  </div>
}

function App(){
  const who=useQuery({queryKey:['who'],queryFn:({signal})=>api<{logged:boolean,setup:boolean}>('who',undefined,AbortSignal.any([signal,AbortSignal.timeout(30000)])),staleTime:Infinity})
  if(!who.data)return <main><Feedback error={who.error?.message} retry={()=>who.refetch()}/></main>
  return who.data.logged?<Shell/>:<Login first={who.data.setup}/>
}

document.documentElement.dataset.theme=readPreference('PingDesk.dark',matchMedia('(prefers-color-scheme: dark)').matches)?'dark':'light'
createRoot(document.getElementById('root')!).render(<QueryClientProvider client={client}><HashRouter><App/></HashRouter></QueryClientProvider>)
