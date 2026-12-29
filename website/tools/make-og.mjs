// 產生各語言的分享圖 public/og.<語言>.png(1200×630)。
// 用法: node tools/make-og.mjs [語言…]    需要 Microsoft Edge 或 Chrome(可用環境變數 BROWSER 指定)
// 右側的圖形取自 og.zh.png,只重排左側文字;字型與網站標題相同。
import { execFileSync } from 'node:child_process'
import { existsSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const site = fileURLToPath(new URL('..', import.meta.url))
const url = (path) => pathToFileURL(join(site, path)).href
const TEXT = {
  'zh-hans': { font: 'sc', size: 68, title: ['一边唱，', '让 Discord 那头', '听见完整的混音'], sub: '开源的 YouTube 人声分离混音台' },
  ja: { font: 'jp', size: 58, title: ['歌いながら、', '完成したミックスを', 'Discord へ'], sub: 'YouTube のボーカルを消せるミキサー' },
  ko: { font: 'kr', size: 72, title: ['노래하면서,', '완성된 믹스를', 'Discord로'], sub: '오픈 소스 YouTube 보컬 분리 믹서' },
  es: { font: 'tc', size: 54, title: ['Canta tú,', 'y que Discord oiga', 'la mezcla completa'], sub: 'Mezclador de código abierto que quita la voz' },
}
const browser = process.env.BROWSER ?? ['C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
  'C:/Program Files/Google/Chrome/Application/chrome.exe'].find(existsSync)
if (!browser) throw new Error('找不到瀏覽器,請設定 BROWSER')

const temp = mkdtempSync(join(tmpdir(), 'ktisv-og-'))
const only = process.argv.slice(2)
for (const lang of only.length ? only : Object.keys(TEXT)) {
  const { font, size, title, sub } = TEXT[lang]
  const page = join(temp, `${lang}.html`)
  writeFileSync(page, `<!doctype html><meta charset="utf-8"><link rel="stylesheet" href="${url(`node_modules/@fontsource/noto-sans-${font}/900.css`)}">
<style>body{margin:0;width:1200px;height:630px;background:url("${url('public/og.zh.png')}");color:#fff;font-family:"Noto Sans ${font.toUpperCase()}";font-weight:900}
.cover{position:absolute;inset:0 auto 0 0;width:628px;background:#5331d0}p,h1{position:absolute;left:73px;margin:0;font-size:32px;white-space:nowrap}h1{font-size:${size}px;line-height:1.19;top:${314 - size * 1.19 * 1.5}px}</style>
<div class="cover"></div><p style="top:62px;font-size:42px">KTISV</p><h1>${title.join('<br>')}</h1><p style="top:526px;font-size:${lang === 'es' ? 23 : 29}px">${sub}</p>`)
  execFileSync(browser, ['--headless=new', '--disable-gpu', '--hide-scrollbars', '--force-device-scale-factor=1', '--window-size=1200,630',
    '--allow-file-access-from-files', '--virtual-time-budget=6000', `--user-data-dir=${join(temp, 'profile')}`,
    `--screenshot=${join(site, 'public', `og.${lang}.png`)}`, pathToFileURL(page).href], { stdio: 'ignore' })
  console.log(`og.${lang}.png`)
}
rmSync(temp, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 })
