import type {Series} from './model'
import {local,ms} from './Chart'
import {recordedEvidence} from './recorded'
import './recorded-status.css'

function timestamp(at:number){
  const utc=new Date(at*1000).toISOString()
  return <time dateTime={utc} title={utc}>{local(at)}</time>
}

export function RecordedStatus({series}:{series:Series}){
  const {latest,exact,ambiguous,bucket:b,outage,loss,peak}=recordedEvidence(series)
  const reading=latest&&(latest.kind==='reply'?'Reply · '+ms(latest.value):
    <span className={latest.kind==='error'?'recorded-error':'recorded-loss'}>
      {latest.kind==='error'?'Check error':'Network failure'}{latest.reason&&' · '+latest.reason}
    </span>)
  const counts=[
    b.replies&&'Replies '+b.replies,b.losses&&'Network failures '+b.losses,b.errors&&'Check errors '+b.errors
  ].filter(Boolean).join(' · ')
  const context=[
    !b.atEnd&&b.count>1&&counts,b.paused&&'Pause recorded',
    b.skipped&&(series.m.collisions?'Skipped or colliding slots ':'Skipped checks ')+b.skipped,
    b.unknown&&'Unknown coverage'
  ].filter(Boolean).join(' · ')
  const percent=loss==null?'—':loss>0&&loss<.01?'<0.01%':loss>99.99&&loss<100?'>99.99%':Number(loss.toFixed(2))+'%'
  return <section className="recorded-status" aria-label="Recorded status">
    <div>
      <small>Selected second · {timestamp(series.to)}</small>
      <strong>{exact?reading:b.atEnd?counts:ambiguous?'Observation time uncertain':'No observation at selected second'}</strong>
      {exact&&b.atEnd&&b.count>1&&<small>Last by probe sequence · {counts}</small>}
      {!exact&&latest&&<small>Latest by probe sequence · {timestamp(latest.at)} · {reading}</small>}
      {outage&&<span>{outage==='recorded'?'Recorded outage overlaps this second':
        outage==='uncertain'?'Outage timing uncertain':'Outage list incomplete'}</span>}
    </div>
    {context&&<div>
      <small>{b.start===series.to?'Markers in this second':<>Final chart interval · {timestamp(b.start)} to {timestamp(series.to)}</>}</small>
      <span>{context}</span>
    </div>}
    <div>
      <small>Selected period</small>
      <span>Loss {percent}{peak&&<> · Peak {ms(peak.value)}</>}</span>
      {peak&&<small>Peak at {timestamp(peak.at)}</small>}
    </div>
  </section>
}
