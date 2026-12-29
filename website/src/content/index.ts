import type { Lang } from '../site'
import { useRoute } from '../site'
import { en } from './en'
import { es } from './es'
import { ja } from './ja'
import { ko } from './ko'
import { zh, type Content } from './zh'
import { zhHans } from './zh-hans'

export const content: Record<Lang, Content> = { zh, 'zh-hans': zhHans, en, ja, ko, es }
export const useContent = () => content[useRoute().lang]
