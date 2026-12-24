// 檢查 dist/:站內連結、錨點、圖片、影片與字幕是否都指得到檔案。
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const dist = fileURLToPath(new URL('../dist', import.meta.url))
const pages = readdirSync(dist, { recursive: true }).filter((f) => f.endsWith('index.html'))
const problems = []
let checked = 0
for (const page of pages) {
  const html = readFileSync(join(dist, page), 'utf8')
  const ids = [...html.matchAll(/\sid="([^"]+)"/g)].map((m) => m[1])
  for (const id of new Set(ids)) if (ids.filter((x) => x === id).length > 1) problems.push(`${page}: 重複的 id ${id}`)
  if (html.includes('<!--app-->') || html.includes('<!--head-->')) problems.push(`${page}: 沒有預先算好`)
  for (const [, ref] of html.matchAll(/\s(?:href|src|poster)="([^"]+)"/g)) {
    if (/^(https?:|mailto:|data:)/.test(ref)) continue
    checked++
    if (ref.startsWith('/')) { problems.push(`${page}: 絕對路徑 ${ref}`); continue }
    const [path, hash] = ref.split('#')
    let target = path ? resolve(dist, dirname(page), path) : join(dist, page)
    if (existsSync(target) && statSync(target).isDirectory()) target = join(target, 'index.html')
    if (!existsSync(target)) problems.push(`${page}: 找不到 ${ref}`)
    else if (hash && !readFileSync(target, 'utf8').includes(` id="${hash}"`)) problems.push(`${page}: 沒有錨點 ${ref}`)
  }
}
if (!pages.length) problems.push('dist/ 裡沒有頁面,請先執行 npm run build')
for (const p of problems) console.error(p)
console.log(`${pages.length} 頁、${checked} 個站內參照,${problems.length} 個問題`)
process.exit(problems.length ? 1 : 0)
