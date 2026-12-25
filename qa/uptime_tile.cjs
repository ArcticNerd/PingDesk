// Run with node qa/uptime_tile.cjs. Render the embedded tile with synthetic API snapshots.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const html = fs.readFileSync(path.join(__dirname, '../src/index.html'), 'utf8');
const source = html.slice(html.indexOf('function dur('), html.indexOf('\n', html.indexOf('function dur('))) +
  '\n' + html.slice(html.indexOf('function spark('), html.indexOf('function table('));
const now = 1800000000;
const render = vm.runInNewContext(source + "\n() => tile({id:1,name:'Test',ip:'test.invalid'})", {
  day:86400, now:()=>now, selected:1, writable:()=>false, esc:String, statusLabel:()=>'Online', deviceLabel:()=>'Test',
  policy:()=>({}), num:String, pct:v=>v+'%', ib:()=>'', snap:()=>context.snapshot
});
const context = {};
function read(fields) {
  context.snapshot = {bins:[], kind:'on', since:now-90000, value:2, loss:0, ...fields};
  const result = render();
  if (fields.loss) assert.match(result, /aria-label="Open Test, Online · Last ping lost, test.invalid"/);
  return {last:result.match(/class="value">([^<]*)/)[1], note:result.match(/class="auto cut">([^<]*)/)[1]};
}
assert.deepEqual(read({}), {last:'2',note:'Up 1d 1h'});
assert.deepEqual(read({value:null,why:'Request timed out',loss:5}), {last:'lost',note:'Up 1d 1h'});
assert.equal(read({since:0,value:null}).note, 'Waiting for reply');
assert.equal(read({since:now+10}).note, 'Up');
assert.equal(read({kind:'off',since:now-12,value:null,why:'Request timed out'}).note, 'Timeout · 12s');
assert.equal(read({since:now-5}).note, 'Up 5s');
assert.equal(read({kind:'hold'}).note, 'Waiting for reply');
assert.equal(read({kind:'error',why:'Check error'}).note, 'Check error');
assert.equal(read({kind:'warn'}).note, 'Warning');
assert.equal(read({kind:'stale'}).note, 'No recent result');
console.log('PASS: uptime and packet loss render separately on the dashboard tile');
