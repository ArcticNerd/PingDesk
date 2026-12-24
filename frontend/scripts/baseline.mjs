import { execFileSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import assert from 'node:assert/strict'
import { fileURLToPath } from 'node:url'

const baseline = '94f4f52b50b2281b06a1dd0e7a4e78ea22d8a5e2'
const cwd = fileURLToPath(new URL('../../', import.meta.url))
const git = (...args) => execFileSync('git', args, {cwd, encoding:'utf8'}).trim()
const tracked = (await readFile(new URL('../docs/baseline.sha256',import.meta.url),'utf8')).trim().split(/\r?\n/)
const paths = ['src','qa','Build.ps1','packaging','.github']
const originals = git('ls-tree','-r','--name-only',baseline,'--',...paths).split('\n')
assert.deepEqual(tracked.map(row=>row.slice(66)).sort(), originals.sort())
const extra = git('ls-files','--others','--exclude-standard','--',...paths)
assert.equal(extra,'','Unexpected untracked source')
const embedded = process.argv.includes('--candidate')
const files = originals.filter(p => !embedded || p !== 'src/index.html')
const scope = embedded ? [...paths, ':(exclude)src/index.html'] : paths
git('diff','--exit-code',baseline,'--',...scope)
git('diff','--cached','--exit-code',baseline,'--',...scope)
let exact = 0
for (const row of tracked) {
  const file = row.slice(66)
  if (!files.includes(file)) continue
  const bytes = await readFile(new URL('../../'+file,import.meta.url))
  if (createHash('sha256').update(bytes).digest('hex').toUpperCase() === row.slice(0,64)) exact++
  else assert.equal(git('hash-object','--path='+file,file),git('rev-parse',baseline+':'+file),file)
}
if (embedded) assert.deepEqual(await readFile(new URL('../../src/index.html',import.meta.url)),
  await readFile(new URL('../dist/index.html',import.meta.url)))
console.log(files.length+' baseline inputs unchanged, '+exact+' byte-identical')
