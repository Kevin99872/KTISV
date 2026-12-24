import { createContext, useContext } from 'react'

export type Lang = 'zh' | 'en'
export type PageId = 'home' | 'guide' | 'download'

export const REPO = 'https://github.com/Kevin99872/KTISV'

/** 目前公開的版本。發新版時改這裡(大小與雜湊取自該版的 Release 頁)。 */
export const RELEASE = {
  version: '2.0.0',
  date: '2026-08-30',
  // latest/download 會自動指到最新版,只要檔名不變就不必改
  files: {
    setup: { name: 'KTISV-Setup.exe', mb: 304, sha256: 'cfbaa2f140524acef2737aad7d763ec7b8f97ee955928994d1eb842b6652da4a' },
    portable: { name: 'KTISV-win-x64-portable.zip', mb: 417, sha256: 'aa0c6b12be77fe96bbca3b4e4f713e2555611a39583193645a36c0f50bce0c80' },
    android: { name: 'KTISV-android.apk', mb: 44, sha256: '71475051564cf82ea1291a26e71861532c41655591bfa106808b3d6786f854f9' },
  },
} as const

export type FileKey = keyof typeof RELEASE.files
export const fileUrl = (key: FileKey) => `${REPO}/releases/latest/download/${RELEASE.files[key].name}`

/** 每一頁相對於網站根目錄的資料夾。 */
export const PATHS: Record<Lang, Record<PageId, string>> = {
  zh: { home: '', guide: 'guide/', download: 'download/' },
  en: { home: 'en/', guide: 'en/guide/', download: 'en/download/' },
}

export const HTML_LANG: Record<Lang, string> = { zh: 'zh-Hant-TW', en: 'en' }

export type Route = {
  lang: Lang
  page: PageId
  /** 從目前頁面回到網站根目錄的相對前綴,例如 './'、'../../'。 */
  root: string
}

export const routeFor = (lang: Lang, page: PageId): Route => {
  const depth = PATHS[lang][page].split('/').length - 1
  return { lang, page, root: depth ? '../'.repeat(depth) : './' }
}

/** 由網址結尾推出頁面;不看前面的部分,所以不受部署在哪個子路徑影響。 */
export const routeFromPath = (pathname: string): Route => {
  const parts = pathname.replace(/index\.html$/, '').split('/').filter(Boolean)
  const last = parts.at(-1)
  const page: PageId = last === 'guide' || last === 'download' ? last : 'home'
  const lang: Lang = (page === 'home' ? last : parts.at(-2)) === 'en' ? 'en' : 'zh'
  return routeFor(lang, page)
}

export const RouteContext = createContext<Route>(routeFor('zh', 'home'))

export const useRoute = () => {
  const route = useContext(RouteContext)
  return {
    ...route,
    /** 站內頁面連結 */
    to: (page: PageId, hash = '', lang = route.lang) => `${route.root}${PATHS[lang][page]}${hash}`,
    /** public/ 底下的檔案 */
    asset: (path: string) => `${route.root}${path}`,
  }
}
