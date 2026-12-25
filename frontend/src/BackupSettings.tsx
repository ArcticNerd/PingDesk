import {useEffect,useRef,useState} from 'react'
import {useMutation,useMutationState,useQuery} from '@tanstack/react-query'
import {DatabaseBackup} from 'lucide-react'
import {api,ApiError} from './api'
import {useDesk} from './desk'
import {InfoTip} from './ui'

const path='backups/manual'
const validId=(value:unknown):value is string=>typeof value==='string'&&/^[a-zA-Z0-9_-]{1,80}$/.test(value)
type Job={id:string,status:'running'|'completed'|'failed',fileName?:string,error?:string}

function remember(key:string,id?:string){
  try{
    if(id) sessionStorage.setItem(key,id)
    else sessionStorage.removeItem(key)
  }catch{/* Status is still available in this page. */}
}

export function BackupSettings({automatic,disabled}:{automatic:boolean,disabled:boolean}){
  const {snapshot}=useDesk()
  const [checked,setChecked]=useState(automatic)
  const available=!checked&&!automatic&&snapshot.config.automaticBackups===false
  const key='PingDesk.backup.'+snapshot.user
  const [resumed]=useState(()=>{
    try{
      const id=sessionStorage.getItem(key)
      if(validId(id)) return id
    }catch{/* Storage is optional. */}
  })

  // Observe even a submission started before navigating away from Settings.
  const mutationKey=['manual-backup',snapshot.user]
  const latest=useMutationState({filters:{mutationKey},select:m=>m.state}).at(-1)
  const starting=useRef(false)
  const start=useMutation({
    mutationKey,retry:false,networkMode:'always',
    onSettled:()=>{starting.current=false},
    mutationFn:async()=>{
      remember(key)
      const result=await api<Job>(path,{},AbortSignal.timeout(30000))
      if(!validId(result?.id)||result.status!=='running')throw Error('Unexpected backup response')
      remember(key,result.id)
      return result.id
    }
  })
  const id=latest?latest.data:resumed
  const progress=useQuery<Job>({
    queryKey:[...mutationKey,id],enabled:validId(id),retry:false,
    refetchOnWindowFocus:false,refetchOnReconnect:false,refetchOnMount:false,
    refetchInterval:q=>!q.state.error&&q.state.data?.status==='running'
      ? (q.state.dataUpdateCount<10?1500:5000) : false,
    queryFn:async({signal})=>{
      if(!validId(id))throw Error('Invalid backup ID')
      const job=await api<Job>(path+'/'+id,undefined,AbortSignal.any([signal,AbortSignal.timeout(15000)]))
      if(job?.id!==id||!['running','completed','failed'].includes(job.status)||
        job.status==='completed'&&(typeof job.fileName!=='string'||!job.fileName||/[\\/]/.test(job.fileName)))throw Error('Invalid backup status')
      return job
    }
  })
  const job=progress.data
  const expired=progress.error instanceof ApiError&&[404,410].includes(progress.error.status)
  const done=expired||job?.status==='completed'||job?.status==='failed'
  const submitting=start.isPending||latest?.status==='pending'
  const busy=submitting||!!id&&!done
  function begin(){
    // Block a second activation even before React commits the disabled button.
    if(starting.current||disabled||busy||!available)return
    starting.current=true
    start.mutate()
  }
  const rejected=latest?.error
  const error=rejected
    ? rejected instanceof ApiError&&rejected.status<500&&rejected.status!==408
      ? rejected.message : 'Backup request not confirmed. Check the server’s Backups folder before trying again.'
    : expired?'Backup status expired. Check the server’s Backups folder.'
    : progress.error?'Could not check the backup. It may still be running.'
    : job?.status==='failed'?job.error||'Backup failed. Check the server log.':''
  useEffect(()=>{
    if(done) remember(key)
  },[done,key])

  return <div className="backup-settings">
    <div className="row">
      <label className="row"><input type="checkbox" name="automaticBackups" checked={checked}
        onChange={e=>setChecked(e.target.checked)} aria-describedby="backup-help"/>Automatic database backups</label>
      <InfoTip label="Backup details">The week starts Monday. Manual and upgrade backups still work when automatic backups are off.</InfoTip>
    </div>
    <small id="backup-help">{checked
      ? 'Daily and weekly backups run after 02:00 server time when devices are configured. Turning this off keeps existing backups.'
      : automatic?'Save changes to enable manual backups.'
      : 'Manual backups stay in the server’s Backups folder until you remove them.'}</small>
    {(available||busy)&&<div className="row">
      {available&&<button type="button" disabled={disabled||busy} onClick={begin}>
        <DatabaseBackup/>Manual Backup
      </button>}
      {error?<div role="alert" className="row danger">{error}
        {progress.error&&!expired&&<button type="button" disabled={progress.isFetching}
          onClick={()=>void progress.refetch({cancelRefetch:false})}>Check status</button>}
      </div>:<span role="status">{submitting?'Starting backup…':busy?'Creating and verifying backup…':
        job?.status==='completed'?'Backup verified · '+job.fileName:''}</span>}
    </div>}
  </div>
}
