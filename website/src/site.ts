import { createContext, useContext } from 'react'

export type Lang = 'zh' | 'zh-hans' | 'en' | 'ja' | 'ko' | 'es'
export type PageId = 'home' | 'guide' | 'download'

export const REPO = 'https://github.com/Kevin99872/KTISV'

/** 目前公開的版本。發新版或重新打包時改這裡(大小與雜湊取自該版的 SHA256SUMS.txt 與 Release 頁)。 */
export const RELEASE = {
  version: '2.2.1',
  /** 下載檔最後一次更新的日期 */
  date: '2026-12-29',
  // latest/download 會自動指到最新版,只要檔名不變就不必改
  files: {
    setup: { name: 'KTISV-Setup.exe', mb: 328, sha256: '840767db6ad720a978591ebe88769097d37cd02c1943016374b18184999bf8df' },
    portable: { name: 'KTISV-win-x64-portable.zip', mb: 441, sha256: 'b100e55cf9805db030a91dbccce2b37dde890d6280c02fb56e1ac0789f568e6f' },
    android: { name: 'KTISV-android.apk', mb: 46, sha256: 'd0d4a968417fe8beb87155daf0902932d97ccf9f53a050e0c5510ae6d76ff6e7' },
    linux: { name: 'KTISV-linux-x64.tar.gz', mb: 369, sha256: 'd4657af4bb88ce220f60446abc63ad7a15cc2c15e5e7113ba18fb98ad32871b2' },
    macArm: { name: 'KTISV-osx-arm64.tar.gz', mb: 340, sha256: '0b34468dbed5858aa060f7c1225569640be301c7d82be5546e34b3feeebe3d79' },
    macIntel: { name: 'KTISV-osx-x64.tar.gz', mb: 136, sha256: '2ec31e9fc5632d841a9c67c7f1cdcff0317096fd1e63c9a6680fccbdfb1c0361' },
  },
} as const

export type FileKey = keyof typeof RELEASE.files
export const fileUrl = (key: FileKey) => `${REPO}/releases/latest/download/${RELEASE.files[key].name}`

const pages = (prefix: string): Record<PageId, string> =>
  ({ home: prefix, guide: `${prefix}guide/`, download: `${prefix}download/` })

/** 每一頁相對於網站根目錄的資料夾。順序就是語言選單的順序。 */
export const PATHS: Record<Lang, Record<PageId, string>> = {
  zh: pages(''),
  'zh-hans': pages('zh-hans/'),
  en: pages('en/'),
  ja: pages('ja/'),
  ko: pages('ko/'),
  es: pages('es/'),
}
export const LANGS = Object.keys(PATHS) as Lang[]

export const HTML_LANG: Record<Lang, string> = { zh: 'zh-Hant-TW', 'zh-hans': 'zh-Hans-CN', en: 'en', ja: 'ja', ko: 'ko', es: 'es' }
/** 語言選單上的名稱,各用自己的文字寫。 */
export const LANG_NAME: Record<Lang, string> = { zh: '繁體中文', 'zh-hans': '简体中文', en: 'English', ja: '日本語', ko: '한국어', es: 'Español' }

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
  const folder = page === 'home' ? last : parts.at(-2)
  const lang = LANGS.find((l) => l === folder) ?? 'zh'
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
