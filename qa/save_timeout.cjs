// node qa/save_timeout.cjs — no browser, service or real clock delays.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const html = fs.readFileSync(path.join(__dirname, '../src/index.html'), 'utf8');
const source = html.slice(html.indexOf('function initial(){'), html.indexOf('function refresh(){'));
const settle = () => new Promise(resolve => setImmediate(resolve));

async function scenario(stage, outcome) {
  const timers = new Set(), requests = [], classes = new Set();
  const error = {scrollIntoView(){}}, root = {classList:{add:c=>classes.add(c),remove:c=>classes.delete(c)}};
  const original = {revision:7,nextId:2,interval:5,keep:90,limit:100,role:'Admin',devices:[{id:1,name:'Original',groups:[]}],groups:[]};
  let saved, dismissed=false, confirmed=false, notice='', stalled;
  const env = {
    structuredClone, AbortController, performance, root, username:'fixture', state:original,
    busy:false,ready:true,loading:false,group:0,selected:0,writable:()=>true,dev:()=>null,
    el:id=>id==='error'?error:null,render(){},updateBar(){},toast:s=>{notice=s},dismiss:()=>{dismissed=true},
    setTimeout(fn,ms){assert.equal(ms,30000);timers.add(fn);return fn},clearTimeout:fn=>timers.delete(fn),
    async fetch(url,options){
      requests.push([options.method||'GET',url]);
      const stall = point => new Promise((_,reject)=>{
        stalled=point;
        options.signal?.addEventListener('abort',()=>reject(options.signal.reason),{once:true});
      });
      if(url==='/api/config'){
        saved={...JSON.parse(options.body),revision:8};
        if(stage==='headers')return stall('headers');
        return {ok:true,json:()=>stage==='body'?stall('body'):saved};
      }
      if(outcome==='unknown')return stall('recovery');
      const config=outcome==='unchanged'?original:outcome==='conflict'?{...saved,devices:original.devices}:saved;
      return {ok:true,json:()=>({config,user:'fixture',role:'Admin',serverTime:123,stats:{}})};
    }
  };
  vm.runInNewContext(source,env);
  function expire(point){
    assert.equal(stalled,point);
    assert.equal(root.inert,true);
    assert.equal(env.busy,true);
    assert.equal(timers.size,1,'expected one active deadline at '+point);
    [...timers][0]();
  }
  const submit=()=>env.commitConfig('Saved',cfg=>{cfg.devices[0].name='Draft'},()=>{confirmed=true});
  const pending=submit();
  await settle();
  if(stage!=='normal'){
    await submit(); // Another click during the save cannot replay it.
    expire(stage);
    await settle();
    if(outcome==='unknown'){expire('recovery');await settle()}
  }
  assert.equal(env.busy,false);
  await pending;
  assert.equal(root.inert,false);
  assert.equal(env.loading,false);
  assert.equal(classes.size,0);
  assert.equal(timers.size,0);
  assert.equal(confirmed,outcome==='committed',error.textContent||notice);
  assert.equal(dismissed,confirmed||outcome==='conflict');
  assert.equal(env.ready,outcome!=='unknown');
  assert.equal(env.state.devices[0].name,confirmed?'Draft':'Original');
  if(outcome==='unknown'){
    assert.match(error.textContent,/Reload before editing/);
    await submit();
  }
  if(outcome==='unchanged')assert.match(error.textContent,/Save not confirmed/);
  if(outcome==='conflict')assert.match(notice,/Configuration changed/);
  const expected=[['POST','/api/config']];
  if(stage!=='normal')expected.push(['GET','/api/state']);
  assert.deepEqual(requests,expected);
  console.log(stage,outcome,'ok');
}

(async()=>{
  for(const stage of ['headers','body']){
    for(const result of ['committed','unchanged','conflict','unknown'])await scenario(stage,result);
  }
  await scenario('normal','committed');
})().catch(e=>{console.error(e);process.exitCode=1});
