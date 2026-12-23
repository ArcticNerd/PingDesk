// Run with Node, Playwright and its Chromium. Set BROWSER_CHANNEL=msedge for installed Edge.
const {test, before, after} = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');
const {chromium} = require('playwright');
let browser;
before(async () => { browser = await chromium.launch({channel: process.env.BROWSER_CHANNEL}); });
after(async () => { await browser?.close(); });

async function fixture(t, setup=()=>{}) {
  const page = await browser.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  t.after(() => assert.deepEqual(errors, []));
  t.after(() => page.close());
  await page.clock.install();
  await page.clock.pauseAt(new Date(Date.now() + 2000));
  const config = {revision: 7, nextId: 3, devices: [1,2].map(id => ({
    id, ip: 'device' + id + '.invalid', name: 'Device ' + id, groups: [], paused: false
  })), groups: [], interval: 1, keep: 30, limit: 100};
  const metric = {kind: 'on', bins: [], thresholds: [], value: 2, sent: 1, success: 1, lost: 0,
    checkErrors: 0, high: 0, criticalCount: 0, unverified: 0};
  const model = {user: 'first', role: 'Admin', kind: 'on', series: [], history: [], limits: 0, delayed: false};
  setup(config, model);
  await page.route('**/*', async route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/') return route.fulfill({path: path.join(__dirname, '../src/index.html'), contentType: 'text/html'});
    if (url.pathname === '/api/who') return route.fulfill({json: {logged: true}});
    if (url.pathname === '/api/state') {
      return route.fulfill({json: {user: model.user, role: model.role, config,
        serverTime: Math.floor(await page.evaluate(() => Date.now()) / 1000),
        stats: Object.fromEntries(config.devices.map(d => [d.id, {...metric, kind: model.kind}]))}});
    }
    if (url.pathname === '/api/config') {
      Object.assign(config, route.request().postDataJSON(), {revision: config.revision+1});
      return route.fulfill({json: config});
    }
    if (url.pathname === '/api/history-limit') {
      return route.fulfill({json:{through:'view-'+(++model.limits)}});
    }
    if (url.pathname === '/api/history') {
      const params = Object.fromEntries(url.searchParams);
      model.history.push(params);
      const count = params.page === '0' ? 51 : 1;
      const rows = Array.from({length:count},(_,i)=>[
        Number(params.to)-i-Number(params.page)*50, 2, '', 100-i-Number(params.page)*50,
        '.000', 'Reply', {limits:null,source:'Fixture'}
      ]);
      return route.fulfill({json:rows});
    }
    if (url.pathname === '/api/series') {
      const value = model.series.length + 10;
      const bins = Array.from({length:Number(url.searchParams.get('slots'))},(_,i)=>model.bins?model.bins[i]??{}:{n:1,peak:value,sum:value});
      const reply = () => route.fulfill({json: {m: {...metric, bins, value, collisions:model.collisions}, outages: []}});
      model.series.push({id: url.searchParams.get('id'), from: Number(url.searchParams.get('from')), to: Number(url.searchParams.get('to')), value, reply});
      if (!model.delayed) await reply();
      return;
    }
    await route.fulfill({status: 404});
  });
  await page.addInitScript(trace => {
    if (!localStorage.getItem('PingDesk.UI.first')) localStorage.setItem('PingDesk.UI.first', JSON.stringify({layout:'Large', favs:[1]}));
    if (!localStorage.getItem('PingDesk.UI.second')) localStorage.setItem('PingDesk.UI.second', JSON.stringify({layout:'Compact', favs:[2]}));
    if(!trace)return;
    window.graphTrace=[];
    const proto=CanvasRenderingContext2D.prototype;
    for(const name of ['stroke','fill']){
      const original=proto[name];
      proto[name]=function(...args){
        if(this.canvas.id==='pd-canvas')window.graphTrace.push([name,name==='stroke'?this.strokeStyle:this.fillStyle]);
        return original.apply(this,args);
      };
    }
  },!!model.bins);
  await page.goto('http://dashboard.invalid');
  const action = cmd => page.locator('[data-do="'+cmd+'"]').first().click();
  await action('device:1');
  const metricValue = name => page.locator('.metric').filter({has: page.getByText(name, {exact:true})}).locator('strong');
  await metricValue('Last in period').waitFor();
  async function poll() {
    const response = page.waitForResponse(r => new URL(r.url()).pathname === '/api/state');
    await page.clock.runFor(1000);
    await (await response).finished();
    await new Promise(resolve => setImmediate(resolve));
  }
  return {page, model, config, action, metricValue, poll};
}
test('narrow PDF preview wraps through visible links in document order', async t => {
  const {page,action}=await fixture(t);
  await page.setViewportSize({width:390,height:720});
  await page.route('**/api/reports',r=>r.fulfill({json:{id:'fixture'}}));
  await page.route('**/api/reports/fixture',r=>r.fulfill({json:{state:'ready',name:'Fixture.pdf'}}));
  await page.route('**/api/reports/fixture/file*',r=>r.fulfill({body:'Preview fixture'}));
  await action('reports');
  await page.getByRole('button',{name:'Preview PDF'}).click();
  const dialog=page.getByRole('dialog',{name:'PDF preview'});
  await dialog.waitFor();
  const close=dialog.getByRole('button',{name:'Close dialog'});
  const edit=dialog.getByRole('button',{name:'Edit options'});
  const open=dialog.getByRole('link',{name:'Open / print'});
  const download=dialog.getByRole('link',{name:'Download PDF'});
  const focused=locator=>locator.evaluate(e=>document.activeElement===e);
  await close.focus();
  for(const [key,control] of [['Shift+Tab',download],['Shift+Tab',open],['Shift+Tab',edit],['Shift+Tab',close],['Tab',edit],['Tab',open],['Tab',download],['Tab',close]]){
    await page.keyboard.press(key);
    assert.equal(await focused(control),true,`${key} should reach ${await control.textContent()}`);
  }
  await page.keyboard.press('Escape');
  assert.equal(await focused(page.locator('[data-do=reports]')),true);
});
test('settings traversal skips collapsed fields and a nested health dialog restores its launcher', async t => {
  const {page,action,metricValue}=await fixture(t,(_,model)=>{model.collisions=3;});
  let collisionTracking;
  const scheduler={attempts:0,completed:0,persisted:0,skipped:0,cancelled:0,discarded:0,backlog:0,stale:0,collisions:0};
  await page.route('**/api/health',r=>r.fulfill({json:{scheduler:{...scheduler,collisionTracking},
    exports:{storageReady:true,graphicsReady:true},version:'Fixture',schema:122,build:'Fixture',size:0,scheme:'http',folder:'fixture'}}));
  const dialog=page.locator('#pd-dialog');
  const focused=locator=>locator.evaluate(e=>document.activeElement===e);
  await action('settings');
  await dialog.locator('[name=keep]').focus();
  await page.keyboard.press('Tab');
  assert.equal(await focused(dialog.locator('summary')),true);
  await page.keyboard.press('Tab');
  assert.equal(await focused(dialog.locator('[data-do=accounts]')),true);
  await page.keyboard.press('Shift+Tab');
  await page.keyboard.press('Enter');
  await page.keyboard.press('Tab');
  assert.equal(await focused(dialog.locator('[name=rule_warn]')),true);
  for(const tracking of [undefined,false,true]){
    collisionTracking=tracking;
    await dialog.locator('[data-do=health]').focus();
    await page.keyboard.press('Enter');
    await page.getByRole('dialog',{name:'Server health'}).waitFor();
    assert.equal(await dialog.getByText('Timestamp collisions',{exact:true}).count(),tracking===true?1:0);
    await page.keyboard.press('Tab');
    assert.equal(await focused(dialog.locator('summary')),true);
    await page.keyboard.press('Tab');
    assert.equal(await focused(dialog.getByRole('button',{name:'Back'})),true);
    await page.keyboard.press('Enter');
    assert.equal(await focused(dialog.locator('[data-do=health]')),true);
  }
  await page.keyboard.press('Escape');
  assert.equal(await focused(page.locator('#pd-top [data-do=settings]')),true);
  await action('tab:Statistics');
  assert.equal(await metricValue('Timestamp collisions').textContent(),'3');
});
test('focus returns to the rendered launcher after saving a device edit', async t => {
  const {page}=await fixture(t);
  const launcher=page.locator('#pd-drawer [data-do="edit:1"]');
  const original=await launcher.elementHandle();
  await launcher.focus();
  await page.keyboard.press('Enter');
  const form=page.locator('#pd-form');
  await form.locator('[name=name]').fill('Keyboard rename');
  await form.getByRole('button',{name:'Save changes'}).focus();
  await page.keyboard.press('Enter');
  await form.waitFor({state:'hidden'});
  assert.equal(await original.evaluate(e=>e.isConnected),false);
  assert.equal(await launcher.evaluate(e=>document.activeElement===e),true);
});
test('a custom history dialog inherits the original History launcher', async t => {
  const {page,action}=await fixture(t);
  await action('history');
  const dialog=page.getByRole('dialog',{name:'Device history'});
  await dialog.locator('[name=range]').selectOption('-1');
  await dialog.getByRole('button',{name:'View history'}).focus();
  await page.keyboard.press('Enter');
  const custom=page.getByRole('dialog',{name:'Select history range'});
  await custom.waitFor();
  await page.keyboard.press('Escape');
  assert.equal(await page.locator('#pd-top [data-do=history]').evaluate(e=>document.activeElement===e),true);
});
test('policy forms retain accepted nested interval and warning overrides', async t => {
  const {page,config,action} = await fixture(t, cfg => {
    Object.assign(cfg, {interval: 1, limit: 100, limits: {interval: 13, warn: 76, consecutive: 5},
      groups: [{id: 1, name: 'Site', parent: 0, limits: {timeout: 900}},
        {id: 2, name: 'Floor', parent: 1, limits: {interval: 17, loss: 4.23456}}]});
    Object.assign(cfg.devices[0], {interval: 0, limits: {interval: 23, warn: 43.23456, consecutive: 7}, groups: [2,1]});
    Object.assign(cfg.devices[1], {interval: 31, limits: {interval: 19}, groups: [1]});
  });
  const form = page.locator('#pd-form');
  const submit = async label => {
    const response = page.waitForResponse(r=>r.url().endsWith('/api/config'));
    await form.getByRole('button',{name:label,exact:true}).click();
    await (await response).finished();
    await form.waitFor({state:'hidden'});
  };
  await action('edit:1');
  assert.equal(await form.locator('[name=interval]').inputValue(),'23');
  await form.locator('[name=name]').fill('Renamed device');
  await submit('Save changes');
  assert.deepEqual(config.devices[0].limits,{interval:23,warn:43.23456,consecutive:7});
  assert.deepEqual(config.devices[0].groups,[2,1]);
  assert.equal(config.devices[0].interval,0);
  await page.locator('.srow[data-g="2"]').hover();
  await action('gEdit:2');
  await form.locator('[name=name]').fill('Renamed group');
  await submit('Save group');
  assert.deepEqual(config.groups[1].limits,{interval:17,loss:4.23456});
  await action('settings');
  await form.locator('[name=keep]').fill('31');
  await submit('Save changes');
  assert.deepEqual(config.limits,{interval:13,warn:76,consecutive:5});
  await action('edit:1');
  await form.locator('[name=interval]').fill('');
  await submit('Save changes');
  assert.equal(config.devices[0].interval,0);
  assert.equal(config.devices[0].limits.interval,0);
  assert.equal(config.devices[0].limits.consecutive,7);
  await action('selectMode');
  await page.locator('[data-id="2"] .device').click();
  await action('bulkEdit');
  await form.locator('[name=change][value=timeout]').check();
  await form.locator('[name=timeout]').fill('1200');
  await submit('Apply changes');
  assert.equal(config.devices[1].interval,31);
  assert.deepEqual(config.devices[1].limits,{interval:19,timeout:1200});
  await action('bulkEdit');
  await form.locator('[name=change][value=interval]').check();
  await submit('Apply changes');
  assert.equal(config.devices[1].interval,0);
  assert.deepEqual(config.devices[1].limits,{interval:0,timeout:1200});
});
test('graph keeps mixed samples and disconnects all interrupted bins', async t => {
  const reply={n:1,peak:12,sum:12};
  const gaps=[{p:1},{skipped:1},{errors:1},{unknown:true},{l:1}];
  const bins=[reply,reply,{},reply,...gaps.flatMap(gap=>[{...reply,...gap},reply])];
  const {page}=await fixture(t, (_,model)=>{model.bins=bins;});
  const draw=await page.evaluate(()=>window.graphTrace);
  assert.equal(draw.filter(([kind,color])=>kind==='stroke'&&color==='#62cabe').length,1);
  assert.equal(draw.filter(([kind,color])=>kind==='fill'&&color==='#62cabe').length,12);
  for(const color of ['#b6a9d5','#bac8de','#7fb8ff','#ecac4b','#fc6d5a'])
    assert.ok(draw.some(op=>op[0]==='stroke'&&op[1]===color),color);
});
test('current status follows polls and save acknowledgements in a fixed graph', async t => {
  const {page,model,action,metricValue,poll} = await fixture(t);
  await action('back');
  const last = metricValue('Last in period');
  await last.waitFor();
  const historical = await last.textContent();
  const calls = model.series.length;
  for (const [kind,label] of [['off','Offline'],['stale','Stale']]) {
    model.kind = kind;
    await poll();
    await page.getByText(label,{exact:true}).and(metricValue('Status now').locator('span')).waitFor({timeout:2000});
    assert.equal(await last.textContent(), historical);
    assert.equal(model.series.length, calls);
  }
  await action('pause:1');
  await page.getByText('Paused',{exact:true}).and(metricValue('Status now').locator('span')).waitFor({timeout:2000});
  await action('pause:1');
  await page.getByText('Pending',{exact:true}).and(metricValue('Status now').locator('span')).waitFor({timeout:2000});
});
test('slow live graph replies make progress and obsolete devices cannot overwrite the graph', async t => {
  const {page,model,action,metricValue,poll} = await fixture(t);
  model.delayed = true;
  const first = model.series.length;
  await poll();
  for (let i=0; i<5; i++) {
    await poll();
    await poll();
    assert.equal(model.series.length,first+i+1);
    const current = model.series.at(-1);
    await current.reply();
    await metricValue('Last in period').filter({hasText: String(current.value)}).waitFor({timeout:2000});
  }
  const obsolete = model.series.at(-1);
  const switched = page.waitForRequest(r => r.url().includes('/api/series?id=2&'));
  await action('device:2');
  await switched;
  const latest = model.series.at(-1);
  assert.equal(latest.id,'2');
  await latest.reply();
  await obsolete.reply().catch(()=>{});
  await metricValue('Last in period').filter({hasText:String(latest.value)}).waitFor({timeout:2000});
});
test('ordinary polls preserve the fixed history cursor and date bounds', async t => {
  const {page,model,action,poll} = await fixture(t);
  await action('tab:Ping history');
  await page.locator('#pd-filter').waitFor();
  await action('nextpage');
  await page.locator('#pd-content tr').filter({hasText:'#50'}).waitFor();
  const [first,second] = model.history;
  assert.equal(second.through,first.through);
  assert.equal(second.beforeId,'51');
  assert.equal(second.to,first.to);
  await poll();
  assert.equal(model.history.length,2);
  assert.equal(model.limits,1);
  await action('prevpage');
  await page.locator('#pd-content tr').filter({hasText:'#100'}).waitFor();
  assert.equal(model.history.at(-1).through,first.through);
});
test('export keeps the seven-day period shown before a 59-second delay', async t => {
  const {page,model,action,metricValue} = await fixture(t);
  await action('range:604800');
  await metricValue('Last in period').waitFor();
  const {from,to} = model.series.at(-1);
  await page.clock.setSystemTime(new Date((to+59)*1000));
  await action('image');
  const request = page.waitForRequest('**/api/reports');
  await page.locator('#pd-export').getByRole('button',{name:'Export report',exact:true}).click();
  const payload = (await request).postDataJSON();
  assert.deepEqual([payload.from,payload.to,payload.ids,payload.format],[from,to,[1],'png']);
});
test('history export carries the displayed limits and filter and rejects comparison buckets', async t => {
  const {page,model,action} = await fixture(t);
  await action('tab:Ping history');
  await page.locator('#pd-basis').selectOption('current');
  await page.locator('#pd-filter').selectOption('Above threshold');
  await page.locator('#pd-thresh').fill('20.5');
  await page.locator('#pd-thresh').dispatchEvent('change');
  await page.locator('#pd-content tr').first().waitFor();
  const shown = model.history.at(-1);
  await action('csv');
  const form = page.locator('#pd-export');
  await form.locator('[name=format]').selectOption('csv');
  await form.locator('[name=csv]').selectOption('comparison');
  await page.getByText(/Each UTC second pairs/).waitFor();
  const submit = form.getByRole('button',{name:'Export report',exact:true});
  await submit.click();
  await page.locator('#pd-rerror').getByText(/clear the ping filter/).waitFor();
  await form.locator('[name=csv]').selectOption('combined');
  const request = page.waitForRequest('**/api/reports');
  await submit.click();
  const {from,to,current,filter,threshold} = (await request).postDataJSON();
  assert.deepEqual([from,to,current,filter,threshold], [Number(shown.from),Number(shown.to),true,'Above threshold',20.5]);
});
test('a role switch closes an open administrator dialog', async t => {
  const {page,model,action,poll} = await fixture(t);
  await action('settings');
  await page.locator('[data-do=accounts]').waitFor();
  await poll();
  assert.equal(await page.locator('[data-do=accounts]').isVisible(),true);
  model.role = 'Viewer';
  await poll();
  await page.getByText('Read only',{exact:true}).waitFor({timeout:3000});
  assert.equal(await page.locator('[data-do=accounts]').count(),0);
});
test('a same-revision switch applies viewer permissions and the new user preferences', async t => {
  const {page, model, poll} = await fixture(t);
  model.user = 'second'; model.role = 'Viewer';
  await poll();
  await page.getByText('Read only',{exact:true}).waitFor({timeout:3000});
  assert.equal(await page.locator('#pd-quick').count(),0);
  assert.equal(await page.locator('#pd-drawer').isVisible(),false);
  assert.equal(await page.locator('[data-id="1"] .star').count(),0);
  assert.equal(await page.locator('[data-id="2"] .star').count(),1);
  assert.equal(await page.locator('#pd').evaluate(root=>root.style.getPropertyValue('--tile')),'213px');
});
test('a hung live poll expires, marks stale status and retries without losing the period',async t=>{
  const {page,model,action,metricValue,poll}=await fixture(t);
  await action('back');
  const last=metricValue('Last in period');
  await last.waitFor();
  const value=await last.textContent();
  const held=page.waitForRequest(r=>r.url().endsWith('/api/state'));
  await page.route('**/api/state',()=>{}, {times:1});
  await page.clock.runFor(1000);
  await held;
  await page.clock.runFor(30000);
  await metricValue('Status now').filter({hasText:'Stale'}).waitFor({timeout:2500});
  assert.match(await page.locator('#pd-bar').textContent(),/timed out/i);
  model.kind='off';
  await poll();
  await metricValue('Status now').filter({hasText:'Offline'}).waitFor({timeout:2500});
  assert.equal(await last.textContent(),value);
  assert.doesNotMatch(await page.locator('#pd-bar').textContent(),/timed out/i);
});
for (const code of [409,500]) {
  test('an unconfirmed save ('+code+') inhibits edits if the recovery read also fails',async t=>{
    const {page,action}=await fixture(t);
    let posts=0;
    await page.route('**/api/config',async route=>{
      posts++;
      await route.fulfill({status:code,json:{error:'Synthetic save failure'}});
    });
    await page.route('**/api/state',route=>route.fulfill({status:500,json:{error:'Synthetic read failure'}}));
    await action('pause:1');
    await page.locator('#pd-bar').filter({hasText:'Save status unknown. Reload before editing.'}).waitFor({timeout:2000});
    await action('pause:1');
    await page.clock.runFor(1000);
    assert.equal(posts,1);
  });
}
test('device and group outage pages keep their membership until refreshed', async t => {
  const {page, action} = await fixture(t);
  let fetches=0;
  await page.route('**/api/events?*', route=>{
    const qs=new URL(route.request().url()).searchParams;
    const to=Number(qs.get('to'));
    const top=101+fetches++;
    const items=Array.from({length:101},(_,i)=>({
      id:1, a:to-i-1, z:i?to-i:null, key:top-i, why:'Timeout', lost:1, durationMs:1000
    }));
    return route.fulfill({json:{items,total:10001,truncated:true,from:Number(qs.get('from')),to}});
  });
  await action('tab:Outages');
  const content=page.locator('#pd-content');
  await content.getByText(/latest .* shown/).waitFor();
  await action('nextpage');
  await content.getByText(/#51$/).waitFor();
  await action('prevpage');
  await content.getByText(/#101$/).waitFor();
  assert.equal(fetches,1);
  await action('refreshOutages');
  await content.getByText(/#102$/).waitFor();
  await action('outages');
  const dialog=page.locator('#pd-dialog');
  await dialog.getByText(/#103$/).waitFor();
  await action('onext');
  await dialog.getByText(/#91$/).waitFor();
  await action('oprev');
  assert.equal(fetches,3);
  await page.clock.fastForward(901000);
  await action('onext');
  await dialog.getByText(/snapshot expired/).waitFor();
  await action('orefresh');
  await dialog.getByText(/#104$/).waitFor();
  assert.equal(fetches,4);
});
test('consecutive alert setting defaults to three and supports device override and inheritance', async t => {
  const {page,action} = await fixture(t);
  const dialog=page.locator('#pd-dialog');
  const field=dialog.locator('[name=rule_consecutive]');
  async function edit(cmd){
    await action(cmd);
    await dialog.getByText('Advanced settings',{exact:true}).click();
    assert.equal(await field.count(),1);
  }
  async function save(){
    const pending=page.waitForRequest('**/api/config');
    await dialog.getByRole('button',{name:'Save changes'}).click();
    const config=(await pending).postDataJSON();
    await field.waitFor({state:'detached'});
    return config;
  }
  await edit('settings');
  assert.equal(await field.getAttribute('placeholder'),'3');
  for(const invalid of ['0','101','2.5']){
    await field.fill(invalid);
    assert.equal(await field.evaluate(el=>el.checkValidity()),false);
  }
  await field.fill('4');
  await dialog.locator('[name=limit]').fill('50');
  const cfg=await save();
  assert.equal(cfg.limits.consecutive,4);
  assert.equal(cfg.limit,50);
  await action('device:1');
  await edit('edit:1');
  assert.equal(await field.inputValue(),'');
  assert.match(await dialog.innerText(),/4 consecutive/);
  await field.fill('2');
  assert.equal((await save()).devices[0].limits.consecutive,2);
  await edit('edit:1');
  assert.equal(await field.inputValue(),'2');
  await field.fill('');
  assert.equal((await save()).devices[0].limits?.consecutive,undefined);
});
