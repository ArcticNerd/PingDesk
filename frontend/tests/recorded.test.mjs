import {test} from 'node:test'
import assert from 'node:assert/strict'
import {recordedEvidence} from '../src/recorded.ts'

const read=(patch={},bin={},extra={})=>recordedEvidence({
  from:100,to:109,outages:[],truncated:false,
  m:{kind:'on',last:0,value:null,why:'',sent:0,checkErrors:0,lost:0,loss:null,
    max:null,maxAt:0,bins:[{},bin],...patch},
  ...extra
})

test('An earlier check remains timestamped and never fills the selected second',()=>{
  const e=read({last:105,value:17,sent:1,loss:0,max:17,maxAt:105},{ts:105,n:1,p:1,unknown:true,skipped:2})
  assert.deepEqual(e.latest,{at:105,value:17,kind:'reply',reason:''})
  assert.equal(e.exact,false)
  assert.equal(e.ambiguous,false)
  assert.equal(e.bucket.start,105)
  assert.equal(e.bucket.paused,true)
  assert.equal(e.bucket.unknown,true)
  assert.equal(e.bucket.skipped,2)
  assert.equal(e.loss,0)
  assert.deepEqual(e.peak,{at:105,value:17})
})

test('Recorded observations distinguish network loss, local errors and zero-ms replies',()=>{
  for(const [value,why,kind] of [[null,'DNS lookup failed','error'],[null,'Local ping error','error'],
    [null,'Request timed out','loss'],[0,'','reply']]){
    const e=read({kind:'hold',last:109,value,why},{ts:109,n:1,l:1,errors:1})
    assert.equal(e.exact,true)
    assert.equal(e.latest.kind,kind)
    assert.equal(e.bucket.atEnd,true)
    assert.equal(e.bucket.count,3)
  }
})

test('An empty window gives no reading, period loss or peak',()=>{
  const e=read({loss:0})
  assert.equal(e.latest,null)
  assert.equal(e.loss,null)
  assert.equal(e.peak,null)
  assert.equal(e.ambiguous,false)
  assert.equal(e.bucket.atEnd,false)
})

test('A reordered sequence and aggregate bucket cannot locate every observation',()=>{
  const e=read({last:106,value:3},{ts:105,n:2,l:1})
  assert.equal(e.exact,false)
  assert.equal(e.ambiguous,true)
  assert.equal(e.bucket.atEnd,false)
  const single=read({last:105,value:3},{ts:109,l:1})
  assert.equal(single.exact,false)
  assert.equal(single.bucket.atEnd,true)
})

test('Clamped periods may end before the final allocated bucket',()=>{
  const e=read({bins:[{}, {},{n:1,ts:109},{}]}, {}, {from:108})
  assert.equal(e.bucket.start,109)
  assert.equal(e.bucket.atEnd,true)
})

test('Only known outage overlap is affirmative, and end is exclusive',()=>{
  const incident={a:108,end:110,uncertain:false,durationMs:850}
  const overlap=patch=>read({}, {}, {outages:[{...incident,...patch}]}).outage
  assert.equal(overlap({}),'recorded')
  assert.equal(overlap({uncertain:true}),'uncertain')
  assert.equal(overlap({durationMs:null}),'uncertain')
  assert.equal(overlap({end:109}),null)
  assert.equal(overlap({end:108}),null)
  assert.equal(read({}, {}, {truncated:true}).outage,'incomplete')
})
