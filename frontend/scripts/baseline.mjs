import { execFileSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import assert from 'node:assert/strict'
import { fileURLToPath } from 'node:url'

// The monitored server and its QA fixtures advanced independently of the recovery page.
const baseline = '99ccae6aa292c00ce95e0edce50ee480b13b2e69'
const recoveryBase = '94f4f52b50b2281b06a1dd0e7a4e78ea22d8a5e2'
const cwd = fileURLToPath(new URL('../../', import.meta.url))
const git = (...args) => execFileSync('git', args, {cwd, encoding:'utf8'}).trim()
const tracked = (await readFile(new URL('../docs/baseline.sha256',import.meta.url),'utf8')).trim().split(/\r?\n/)
const paths = ['src','qa','Build.ps1','packaging','.github']
const originals = git('ls-tree','-r','--name-only',baseline,'--',...paths).split('\n')
assert.deepEqual(tracked.map(row=>row.slice(66)).sort(), originals.sort())
const extra = git('ls-files','--others','--exclude-standard','--',...paths)
assert.equal(extra,'','Unexpected untracked source')
const page = 'src/index.html'
const recovery = 'frontend/recovery/index.html'
const scope = [...paths, ':(exclude)'+page]
git('diff','--exit-code',baseline,'--',...scope)
git('diff','--cached','--exit-code',baseline,'--',...scope)
let exact = 0
for (const row of tracked) {
  const original = row.slice(66)
  const file = original === page ? recovery : original
  const bytes = await readFile(new URL('../../'+file,import.meta.url))
  if (createHash('sha256').update(bytes).digest('hex').toUpperCase() === row.slice(0,64)) exact++
  else assert.equal(git('hash-object','--path='+file,file),git('rev-parse',(original === page ? recoveryBase : baseline)+':'+original),file)
}
assert.equal(git('rev-parse',':'+recovery),git('rev-parse',recoveryBase+':'+page),'Recovery page differs from original')
if (process.argv.includes('--candidate')) {
  const built = await readFile(new URL('../dist/index.html',import.meta.url))
  const embedded = await readFile(new URL('../../src/index.html',import.meta.url))
  assert.ok(embedded.equals(built),'Embedded page differs from the frontend build')
  console.log('Embedded HTML matches the frontend build')
} else {
  git('diff','--quiet','HEAD','--',page)
}
console.log((originals.length-1)+' protected inputs and original recovery page verified, '+exact+' byte-identical')
