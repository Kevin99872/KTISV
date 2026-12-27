import { createContext, useContext } from 'react'

export type Lang = 'zh' | 'en'
export type PageId = 'home' | 'guide' | 'download'

export const REPO = 'https://github.com/Kevin99872/KTISV'

/** 目前公開的版本。發新版或重新打包時改這裡(大小與雜湊取自該版的 SHA256SUMS.txt 與 Release 頁)。 */
export const RELEASE = {
  version: '2.2.0',
  /** 下載檔最後一次更新的日期 */
  date: '2026-12-28',
  // latest/download 會自動指到最新版,只要檔名不變就不必改
  files: {
    setup: { name: 'KTISV-Setup.exe', mb: 328, sha256: '73893a596ba6bab6f24d8f6982906c121d7fa49e607bafef8767900fbd85021c' },
    portable: { name: 'KTISV-win-x64-portable.zip', mb: 441, sha256: '68e00f9c62c4634366306907225461e96f48186bfcc66302bab2aa4c1fba750d' },
    android: { name: 'KTISV-android.apk', mb: 46, sha256: '90d591f090446dc09b577a1c4f715002aa2fa2ae04bf82f48b70cb2cc4a68524' },
    linux: { name: 'KTISV-linux-x64.tar.gz', mb: 369, sha256: '4d603718d94f8e8ed43ad76b559d10e0782373a069b2d1d41cd13cdd95ae8c54' },
    macArm: { name: 'KTISV-osx-arm64.tar.gz', mb: 340, sha256: '1caefebbddb3627bd175a0f18398931f319da8f74dcf83b8db2e70e6bd3baf9a' },
    macIntel: { name: 'KTISV-osx-x64.tar.gz', mb: 136, sha256: '0d8e7b006f2fde94ebb916f0f594a2a762f017ccf80e4158cafa71868d94d4f3' },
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
