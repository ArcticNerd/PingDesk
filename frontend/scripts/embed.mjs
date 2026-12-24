import { execFileSync } from 'node:child_process'
import { copyFile } from 'node:fs/promises'
import assert from 'node:assert/strict'

const git = (...args) => execFileSync('git', args, { encoding: 'utf8' }).trim()
assert.equal(git('branch', '--show-current'), 'development-ui', 'Only embed on development-ui')
assert.equal(git('status', '--porcelain', '--', '../src/index.html'), '', 'Embedded dashboard already has local edits')
await copyFile('dist/index.html', '../src/index.html')
console.log('Updated the HTML resource. Build and smoke test packages before release review.')
