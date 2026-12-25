import assert from 'node:assert/strict'
import { mkdir, writeFile } from 'node:fs/promises'
import { build } from 'vite'

// Keep all intermediates in memory. The server can only serve the HTML document.
const { output } = await build({ build: { write: false } })
const js = output.find(asset => asset.type === 'chunk')
const css = output.find(asset => asset.fileName.endsWith('.css'))
const html = output.find(asset => asset.fileName === 'index.html')
const licenses = output.find(asset => asset.fileName === 'licenses.json')
assert(js && css && html && licenses && output.length === 4, 'Expected one script, one style, HTML and notices')
assert.equal(js.imports.length + js.dynamicImports.length, 0, 'Unexpected external script dependency')
assert.doesNotMatch(js.code, /<\/script|<!--/i, 'Unsafe inline script delimiter')
assert.doesNotMatch(css.source, /<\/style|@import|url\(\s*["']?(?!data:|#|["'])/i, 'Unsafe or external stylesheet reference')
assert.match(html.source, /__PINGDESK_VERSION__/)
const notices = JSON.parse(licenses.source)
assert(notices.length > 0)
const text = notices.map(({ name, version, identifier, text }) => {
  assert(text?.trim() && ['MIT', 'ISC'].includes(identifier), 'Review license for ' + name)
  return [name + ' ' + version + ' (' + identifier + ')', text].join('\n')
}).join('\n\n').replaceAll('&', '&amp;').replaceAll('<', '&lt;')
const scriptTag = '<script type="module" crossorigin src="/' + js.fileName + '"></script>'
const styleTag = '<link rel="stylesheet" crossorigin href="/' + css.fileName + '">'
assert(html.source.includes(scriptTag) && html.source.includes(styleTag), 'Unexpected Vite output')
const shell = html.source.replace(scriptTag, '').replace(styleTag, '')
// Allow exactly one embedded SVG favicon. All other resource tags still fail.
const favicon = /<link rel="icon" type="image\/svg\+xml" sizes="any" href="data:image\/svg\+xml,%3Csvg%20[\w%.'-]+%3C%2Fsvg%3E"\s*\/?>/
assert.match(shell, favicon, 'Missing embedded favicon')
assert.doesNotMatch(shell.replace(favicon, ''), /<(?:script|link|img|iframe|source)\b/i, 'Unexpected resource in HTML')
const page = shell
  .replace('</head>', () => '<style>' + css.source + '</style>\n  </head>')
  .replace('</body>', () => '<template id="third-party-notices">' + text + '</template>\n' +
    '<script type="module">' + js.code + '</script>\n  </body>')
await mkdir('dist', { recursive: true })
await writeFile('dist/index.html', page)
console.log('dist/index.html:', Buffer.byteLength(page), 'bytes. Bundled notices:', notices.map(n => n.name).join(', '))
