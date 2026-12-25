import { createContext, useContext } from 'react'

export type Lang = 'zh' | 'en'
export type PageId = 'home' | 'guide' | 'download'

export const REPO = 'https://github.com/Kevin99872/KTISV'

/** 目前公開的版本。發新版或重新打包時改這裡(大小與雜湊取自該版的 SHA256SUMS.txt 與 Release 頁)。 */
export const RELEASE = {
  version: '2.0.0',
  /** 下載檔最後一次更新的日期 */
  date: '2026-12-24',
  // latest/download 會自動指到最新版,只要檔名不變就不必改
  files: {
    setup: { name: 'KTISV-Setup.exe', mb: 210, sha256: 'df8c694ef36e4762015a8f10e4c4993315a5e63da7107d114fa20d9e24600b0c' },
    portable: { name: 'KTISV-win-x64-portable.zip', mb: 301, sha256: '409c8483ee5287f5748a4195b478f6a01d7ffb39110b12296b2e476e951a6692' },
    android: { name: 'KTISV-android.apk', mb: 45, sha256: 'd6eba19a306be0f09cbab51bde6ccab5844f6c820c8b29ae15c39afd80a3e759' },
    linux: { name: 'KTISV-linux-x64.tar.gz', mb: 369, sha256: 'aa1ff7c5cab37f132c902304570ef9a9af203130ddd9c67dfdd544caf41272c1' },
    macArm: { name: 'KTISV-osx-arm64.tar.gz', mb: 340, sha256: '0dbd46835c461de3dfd4f9f21ec042ab089b8f4082e5662a99a6bd16242ae9d6' },
    macIntel: { name: 'KTISV-osx-x64.tar.gz', mb: 136, sha256: 'fcf9782c2bea1067d53a855ad53d423bd4cf526bcc39db9c849d46e66fe37409' },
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
