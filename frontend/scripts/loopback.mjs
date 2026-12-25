// Run only with a locally built candidate executable. No external targets or service setup.
import assert from 'node:assert/strict'
import {spawn} from 'node:child_process'
import {randomUUID} from 'node:crypto'
import {access,mkdtemp,readFile,rm} from 'node:fs/promises'
import {tmpdir} from 'node:os'
import {resolve,dirname,join,basename} from 'node:path'
import {createServer} from 'node:net'
import {once} from 'node:events'
import {setTimeout as wait} from 'node:timers/promises'
import {chromium} from 'playwright'

assert.ok(process.argv[2],'Supply a published executable')
const binary=resolve(process.argv[2])
await access(binary)
const listener=createServer()
listener.listen(0,'127.0.0.1')
await once(listener,'listening')
const {port}=listener.address()
await new Promise(resolve=>listener.close(resolve))
const origin='http://127.0.0.1:'+port
const data=await mkdtemp(join(tmpdir(),'pingdesk-ui-'))
const child=spawn(binary,['--data',data,'--http','--local','--port',String(port)],{
  cwd:dirname(binary),stdio:'ignore',windowsHide:true
})
const exit=once(child,'exit')
let browser
try{
  let ready=false
  for(let i=0;i<120;i++){
    assert.equal(child.exitCode,null,'Candidate exited during startup')
    const who=await fetch(origin+'/api/who',{redirect:'error',signal:AbortSignal.timeout(2000)}).then(r=>r.json()).catch(()=>null)
    if(who?.setup&&!who.logged){ready=true;break}
    await wait(250)
  }
  assert.ok(ready&&child.exitCode===null,'Expected a fresh local candidate with setup available')
  const html=await (await fetch(origin,{redirect:'error'})).text()
  const candidate=await readFile(new URL('../dist/index.html',import.meta.url),'utf8')
  const version=html.match(/name="application-name" content="PingDesk v([^"]+)"/)?.[1]
  assert.ok(version&&version!=='__PINGDESK_VERSION__')
  assert.ok(html===candidate.replaceAll('__PINGDESK_VERSION__',version),'Server must deliver current candidate')
  browser=await chromium.launch({channel:process.env.BROWSER_CHANNEL||(process.platform==='win32'?'msedge':undefined)})
  const page=await browser.newPage({timezoneId:'America/Halifax'})
  page.setDefaultTimeout(15000)
  const errors=[]
  page.on('pageerror',e=>errors.push(e.message))
  await page.route('**/*',route=>new URL(route.request().url()).origin===origin?route.continue():route.abort())
  const button=(name,root=page)=>root.getByRole('button',{name,exact:true})
  const nav=name=>page.getByRole('navigation').getByRole('link',{name,exact:true}).click()
  await page.goto(origin)
  const password=randomUUID()
  await page.getByLabel('Administrator username').fill('fixture')
  await page.getByLabel('Password',{exact:true}).fill(password)
  await page.getByLabel('Confirm password').fill(password)
  await button('Create account').click()
  await page.getByText('No devices configured').waitFor()
  console.log('PASS embedded HTML, version substitution and first administrator')
  await page.getByLabel('New targets').fill('127.0.0.1')
  await button('Add devices').click()
  await page.getByLabel('Friendly name',{exact:false}).fill('Loopback')
  await page.getByLabel('Ping interval in seconds').fill('1')
  const saved=page.waitForResponse(r=>r.url()===origin+'/api/config')
  await button('Start monitoring').click()
  assert.equal((await saved).status(),200)
  await page.getByRole('link',{name:/Loopback/}).click()
  await page.getByRole('img',{name:/Latency in milliseconds/}).waitFor()
  await page.reload()
  await page.getByText('Online',{exact:true}).waitFor()
  await button('Ping history').click()
  await page.getByRole('row').filter({hasText:'127.0.0.1'}).first().waitFor()
  console.log('PASS revisioned add, real loopback observation, graph, reload and history')
  await button('Custom').click()
  const picker=page.getByRole('dialog',{name:'Select history range'})
  await button('Full history',picker).click()
  const earliest=await page.request.get(origin+'/api/history?'+new URLSearchParams({
    id:page.url().split('/devices/')[1].split('?')[0],from:'0',to:String(Math.floor(Date.now()/1000)),page:'0',filter:'All pings',threshold:'0'
  }))
  const checks=await earliest.json()
  assert.ok(checks.length>0&&checks.length<51)
  const start=await page.evaluate(t=>new Date(t*1000).toLocaleString(undefined,{dateStyle:'medium',timeStyle:'medium'}),checks.at(-1)[0])
  await picker.getByText('Available from '+start,{exact:true}).waitFor()
  await page.keyboard.press('Escape')
  console.log('PASS custom range starts at the first retained loopback check')
  const back=name=>page.getByRole('main').getByRole('link',{name,exact:true}).click()
  await back('Dashboard')
  await page.getByRole('article').getByRole('link',{name:/Loopback/}).click()
  await back('Dashboard')
  assert.equal(new URL(page.url()).hash,'#/')
  await nav('Devices')
  const row=page.getByRole('table').getByRole('link',{name:'Loopback',exact:true})
  await row.click()
  await back('All devices')
  await row.waitFor()
  assert.equal(new URL(page.url()).hash,'#/devices')
  console.log('PASS device arrow after reload, from Dashboard tiles and from Devices')
  await nav('Reports')
  await page.getByLabel('Export time zone').selectOption('utc')
  await page.getByRole('combobox',{name:'Format',exact:true}).selectOption('csv')
  const downloaded=page.waitForEvent('download')
  await button('Export report').click()
  const csv=await downloaded
  assert.equal(await csv.failure(),null)
  const rows=await readFile(await csv.path(),'utf8')
  assert.ok(rows.includes('Timestamp (UTC)')&&rows.includes('127.0.0.1'))
  await button('Edit options').click()
  await page.getByRole('combobox',{name:'Format',exact:true}).selectOption('pdf')
  const preview=page.waitForResponse(r=>r.url().includes('/file?preview=true'))
  await button('Preview PDF').click()
  const pdf=await preview
  assert.ok(pdf.ok())
  assert.equal(pdf.headers()['content-type'],'application/pdf')
  await button('Close',page.getByRole('dialog')).click()
  await nav('System')
  await page.getByText('Database schema').waitFor()
  await button('Sign out').click()
  await button('Sign in').waitFor()
  assert.deepEqual(errors,[])
  console.log('PASS job-generated CSV content, PDF preview response, health and sign-out')
}finally{
  await browser?.close()
  if(child.exitCode==null)child.kill()
  await exit.catch(()=>{})
  if(dirname(data)===resolve(tmpdir())&&basename(data).startsWith('pingdesk-ui-'))
    await rm(data,{recursive:true,force:true,maxRetries:3})
}
