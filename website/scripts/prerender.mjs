// 把每一頁預先算成靜態 HTML,並產出 404.html、sitemap.xml、robots.txt。
// SITE_URL 由部署流程帶入(GitHub Pages 目前的網址),只影響 canonical / 分享圖 / sitemap。
import { mkdir, readFile, rm, writeFile } from 'node:fs/promises'
import { HTML_LANG, PATHS, render, routes } from '../.ssr/entry-server.js'

const dist = new URL('../dist/', import.meta.url)
const site = (process.env.SITE_URL || 'https://kevin99872.github.io/KTISV').replace(/\/*$/, '/')
const template = await readFile(new URL('index.html', dist), 'utf8')
const esc = (s) => s.replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c])

for (const { lang, page, path, root } of routes) {
  const { html, meta } = render(lang, page)
  const url = site + path
  const head = [
    `<title>${esc(meta.title)}</title>`,
    `<meta name="description" content="${esc(meta.description)}" />`,
    `<link rel="icon" href="${root}favicon.svg" type="image/svg+xml" />`,
    `<link rel="canonical" href="${url}" />`,
    ...Object.keys(PATHS).map((l) => `<link rel="alternate" hreflang="${HTML_LANG[l]}" href="${site}${PATHS[l][page]}" />`),
    `<link rel="alternate" hreflang="x-default" href="${site}${PATHS.zh[page]}" />`,
    `<meta property="og:type" content="website" />`,
    `<meta property="og:site_name" content="KTISV" />`,
    `<meta property="og:title" content="${esc(meta.title)}" />`,
    `<meta property="og:description" content="${esc(meta.description)}" />`,
    `<meta property="og:url" content="${url}" />`,
    `<meta property="og:image" content="${site}og.${lang}.png" />`,
    `<meta property="og:image:width" content="1200" />`,
    `<meta property="og:image:height" content="630" />`,
    `<meta name="twitter:card" content="summary_large_image" />`,
  ].join('\n    ')
  const out = template
    .replace(/<html lang="[^"]*"/, `<html lang="${HTML_LANG[lang]}"`)
    .replaceAll('="./', `="${root}`)
    .replace('<!--head-->', () => head)
    .replace('<!--app-->', () => html)
  await mkdir(new URL(path, dist), { recursive: true })
  await writeFile(new URL(`${path}index.html`, dist), out)
}

// 404 可能在任何深度被送出,相對路徑不可靠,所以自成一頁
await writeFile(new URL('404.html', dist), `<!doctype html>
<html lang="zh-Hant-TW"><head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" />
<title>找不到頁面 · KTISV</title><meta name="robots" content="noindex" />
<style>body{margin:0;min-height:100vh;display:grid;place-content:center;gap:12px;padding:24px;background:#5331D0;color:#fff;font:17px/1.6 system-ui,"Microsoft JhengHei",sans-serif}h1{margin:0;font-size:36px;line-height:1.15}p{margin:0}a{color:#fff;font-weight:700}</style></head>
<body><h1>找不到這一頁</h1><p>網址可能打錯,或頁面已經搬走了。<br /><span lang="en">This page does not exist.</span></p><p><a id="home" href="/">回到 KTISV 首頁</a></p>
<script>if(location.hostname.endsWith('.github.io'))document.getElementById('home').href='/'+location.pathname.split('/')[1]+'/'</script></body></html>
`)
await writeFile(new URL('sitemap.xml', dist), `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${routes.map((r) => `  <url><loc>${site}${r.path}</loc></url>`).join('\n')}
</urlset>
`)
await writeFile(new URL('robots.txt', dist), `User-agent: *\nAllow: /\nSitemap: ${site}sitemap.xml\n`)
await rm(new URL('../.ssr/', import.meta.url), { recursive: true, force: true })
console.log(`prerendered ${routes.length} pages for ${site}`)
