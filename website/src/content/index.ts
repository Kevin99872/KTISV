import type { Lang } from '../site'
import { useRoute } from '../site'
import { en } from './en'
import { zh, type Content } from './zh'

export const content: Record<Lang, Content> = { zh, en }
export const useContent = () => content[useRoute().lang]
