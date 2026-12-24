import {useState} from 'react'
import {useInfiniteQuery} from '@tanstack/react-query'
import {Copy,ExternalLink} from 'lucide-react'
import {api} from './api'
import type {Device} from './model'
import {useDesk} from './desk'
import {Feedback} from './ui'

type Entry={at:number,seq:number,actor:string,manual:boolean,note:string}
export const fields=[
  ['type','Device type',60],['location','Location',120],['asset','Asset tag',80],
  ['description','Description',300],['url','Management URL',512],['notes','Notes',2000],
] as const

export function safeLink(input:string){
  try{
    const url=new URL(input)
    return /^https?:\/\/[^/\s\\@?#]+(?:[/?#][^\s\\]*)?$/i.test(input)&&!!url.hostname&&!url.username&&!url.password
  }catch{return false}
}

export function DeviceInfo({device}:{device:Device}){
  const [copied,setCopied]=useState(false)
  const url=device.info?.url
  return <div className="stack">
    <div className="row">
      <button type="button" onClick={async()=>{
        try{await navigator.clipboard.writeText(device.ip);setCopied(true)}
        catch{window.prompt('Copy address',device.ip)}
      }}><Copy/>{copied?'Copied':'Copy address'}</button>
      {url&&safeLink(url)&&<a href={url} target="_blank" rel="noopener noreferrer">Open management interface <ExternalLink/></a>}
    </div>
    {fields.map(([key,label])=>device.info?.[key]&&<div key={key} className="entry"><small>{label}</small><p>{device.info[key]}</p></div>)}
  </div>
}

export function Activity({device}:{device:Device}){
  const {snapshot,locked}=useDesk()
  const [posting,post]=useState(false),[error,fail]=useState('')
  const feed=useInfiniteQuery({
    queryKey:['activity',device.id],gcTime:0,initialPageParam:0,
    queryFn:({signal,pageParam})=>api<Entry[]>('activity?id='+device.id+(pageParam?'&before='+pageParam:''),undefined,
      AbortSignal.any([signal,AbortSignal.timeout(30000)])),
    getNextPageParam:page=>page.length===100?page.at(-1)?.seq:undefined,
  })
  return <div className="stack">
    <DeviceInfo device={device}/>
    <h3>Activity</h3>
    {snapshot.role!=='Viewer'&&<form onSubmit={async event=>{
      event.preventDefault()
      if(posting||locked)return
      const form=event.currentTarget
      const note=new FormData(form).get('note')
      post(true)
      fail('')
      try{
        await api('activity',{id:device.id,note},AbortSignal.timeout(30000))
        form.reset()
        await feed.refetch()
      }catch(e){fail((e as Error).message)}finally{post(false)}
    }}>
      <label>Add activity note<textarea name="note" required maxLength={2000}/></label>
      {error&&<Feedback error={error}/>}
      <button disabled={posting||locked}>Add note</button>
    </form>}
    {feed.isPending&&<Feedback/>}
    {feed.data?.pages[0].length===0&&<p>No activity yet.</p>}
    {feed.data?.pages.flat().map(row=><article key={row.seq} className="entry">
      <small>{new Date(row.at*1000).toLocaleString()} · {row.actor} · {row.manual?'Note':'Change'}</small>
      <p>{row.note}</p>
    </article>)}
    {feed.error&&<Feedback error={feed.error.message} retry={()=>feed.isFetchNextPageError?feed.fetchNextPage():feed.refetch()}/>}
    {feed.hasNextPage&&<button disabled={feed.isFetching} onClick={()=>feed.fetchNextPage()}>Older entries</button>}
  </div>
}
