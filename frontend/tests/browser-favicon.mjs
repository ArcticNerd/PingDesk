import assert from 'node:assert/strict'
import { test } from 'node:test'
import { fixture, setupBrowser } from './fixtures.mjs'

setupBrowser()

async function checkFavicon(page) {
  const link = page.locator('head link[rel="icon"]')
  assert.equal(await link.count(), 1)
  const href = await link.getAttribute('href')
  assert.match(href, /^data:image\/svg\+xml,/)
  const svg = decodeURIComponent(href.split(',')[1])
  const activity = await page.locator('.brand svg path').first().getAttribute('d')
  assert.ok(activity && svg.includes(activity), 'Favicon must match the Lucide Activity brand')
  assert.doesNotMatch(svg, /(?:href|url\(|<script|<image)/i)
  for (const size of [16, 32]) {
    const { navy, mint } = await page.evaluate(async ({ href, size }) => {
      const image = new Image()
      image.src = href
      await image.decode()
      const canvas = document.createElement('canvas')
      canvas.width = canvas.height = size
      const ctx = canvas.getContext('2d')
      ctx.drawImage(image, 0, 0, size, size)
      const { data } = ctx.getImageData(0, 0, size, size)
      let navy = 0, mint = 0
      for (let i = 0; i < data.length; i += 4) {
        if (data[i+3] < 250) continue
        if (data[i] < 30 && data[i+1] < 50 && data[i+2] < 70) navy++
        if (data[i] < 110 && data[i+1] > 180 && data[i+2] > 160) mint++
      }
      return { navy, mint }
    }, { href, size })
    assert.ok(navy > size * size / 2 && mint > size, 'Visible pulse on navy at ' + size + 'px')
  }
  return href
}

test('Sign-in shows the self-contained favicon before authentication', async t => {
  const { page } = await fixture(t, { logged:false })
  await page.getByRole('heading', { name:'Sign in to PingDesk' }).waitFor()
  await checkFavicon(page)
})

test('The dashboard favicon survives hash navigation to Devices', async t => {
  const { page } = await fixture(t)
  const devices = page.getByRole('link', { name:'Devices', exact:true })
  await devices.waitFor()
  const before = await checkFavicon(page)
  await devices.click()
  await page.waitForURL('**/#/devices')
  assert.equal(await checkFavicon(page), before)
})
