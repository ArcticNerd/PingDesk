import type {Series} from './model.ts'

// /api/series returns the latest reading by probe sequence, not a historical
// engine state. Its clock second may precede other readings after a clock jump.
export function recordedEvidence({m,from,to,outages,truncated}:Series){
  const span=to-from+1
  const index=Math.floor((span-1)*m.bins.length/span)
  const bin=m.bins[index]
  const start=bin?from+Math.ceil(index*span/m.bins.length):to
  const replies=bin?.n??0, losses=bin?.l??0, errors=bin?.errors??0
  const count=replies+losses+errors
  const checkError=m.why==='DNS lookup failed'||m.why==='Local ping error'||(m.checkErrors>0&&m.lost===0)
  const latest=m.last>0&&m.last>=from&&m.last<=to?{
    at:m.last,value:m.value,reason:m.why,
    kind:m.value!=null?'reply':checkError?'error':'loss'
  } as const:null

  // The bucket timestamp identifies only its first observation. Only a
  // one-second bucket or a first reading at the end localizes every count.
  const atEnd=count>0&&(start===to||bin.ts===to)
  const exact=latest?.at===to
  const ambiguous=!exact&&!atEnd&&count>0&&(count>1||bin.ts==null)
  const outage=outages.find(e=>e.a<=to&&to<e.end&&!e.uncertain&&e.durationMs!=null&&e.durationMs>0)
  const uncertain=outages.some(e=>e.a<=to&&to<=e.end&&(e.uncertain||e.durationMs==null))
  return {
    latest,exact,ambiguous,
    bucket:{start,replies,losses,errors,count,atEnd,paused:!!bin?.p,unknown:!!bin?.unknown,skipped:bin?.skipped??0},
    outage:outage?'recorded':uncertain?'uncertain':truncated?'incomplete':null,
    loss:m.sent>0?m.loss:null,
    peak:m.max!=null&&m.maxAt>0&&m.maxAt>=from&&m.maxAt<=to?{value:m.max,at:m.maxAt}:null
  }
}
