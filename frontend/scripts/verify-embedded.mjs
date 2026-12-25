import { readFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'

const [built, embedded] = await Promise.all([
  readFile(new URL('../dist/index.html', import.meta.url)),
  readFile(new URL('../../src/index.html', import.meta.url)),
])
const hash = bytes => createHash('sha256').update(bytes).digest('hex')
if (!built.equals(embedded)) {
  console.error('Embedded HTML differs from the regenerated React bundle.')
  console.error('Built SHA-256:    ' + hash(built))
  console.error('Embedded SHA-256: ' + hash(embedded))
  console.error('Regenerate and commit the embedded HTML with the matching frontend source.')
  process.exitCode = 1
} else {
  console.log('Embedded HTML matches the React build: ' + hash(built))
}
