import {api} from './api.ts'
import type {HistoryRow} from './model.ts'

interface Source {id:number, hint?:number}

// /history-limit supplies the retention cutoff, not a sample time. The indexed
// history endpoint returns up to 51 rows, newest first, including failed checks.
export async function earliestCheck(sources:Source[],lo:number,now:number,signal:AbortSignal) {
  let earliest:number|null=null
  // Start with the most promising device so later searches can stop earlier.
  for (const {id,hint} of sources.toSorted((a,b)=>(a.hint??0)-(b.hint??0))) {
    let from=lo
    let upper:number=earliest ?? now
    // A policy change can be near registration. Use it only to choose the
    // first search window. Only a timestamp read from history can win.
    let to=Math.min(upper,Math.max(lo,hint ?? lo)+30)
    let firstProbe=true
    while (from<=upper) {
      signal.throwIfAborted()
      const args=new URLSearchParams({id:String(id),from:String(from),to:String(to),
        filter:'All pings',threshold:'0',page:'0',current:'true'})
      const rows=await api<HistoryRow[]>('history?'+args,undefined,signal)
      if (!Array.isArray(rows)||rows.length>51) throw Error('Invalid history page')
      if (rows.length) {
        const oldest=rows.at(-1)?.[0]
        if (oldest==null||!Number.isSafeInteger(oldest)||oldest<from||oldest>to) throw Error('Invalid history time')
        earliest=oldest
        if (rows.length<51) break
        upper=oldest-1
      } else {
        from=to+1
      }
      // When the first guess misses, check the remaining window for any data.
      // On full pages bisect time instead of walking every page of samples.
      if (firstProbe&&!rows.length) to=upper
      else if (firstProbe&&upper>lo+30) to=lo+30
      else to=Math.floor((from+upper)/2)
      firstProbe=false
    }
    if (earliest===lo) break
  }
  return earliest
}
