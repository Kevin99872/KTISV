import '@fontsource/noto-sans-tc/900.css'
import { StrictMode } from 'react'
import { createRoot, hydrateRoot } from 'react-dom/client'
import { App } from './App'
import { routeFromPath, type Lang } from './site'
import './styles.css'

// 標題字型只載目前語言的那一套;英文與西班牙文用 Noto Sans TC 裡的拉丁字母
const fonts: Partial<Record<Lang, () => Promise<unknown>>> = {
  'zh-hans': () => import('@fontsource/noto-sans-sc/900.css'),
  ja: () => import('@fontsource/noto-sans-jp/900.css'),
  ko: () => import('@fontsource/noto-sans-kr/900.css'),
}
const route = routeFromPath(location.pathname)
fonts[route.lang]?.()

const root = document.getElementById('root')!
const app = <StrictMode><App route={route} /></StrictMode>

// 正式版的 HTML 已經預先算好,直接接手;開發伺服器給的是空殼,要從頭畫
if (root.firstElementChild) hydrateRoot(root, app)
else createRoot(root).render(app)
