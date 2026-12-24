import { StrictMode } from 'react'
import { renderToString } from 'react-dom/server'
import { App } from './App'
import { content } from './content'
import { HTML_LANG, PATHS, routeFor, type Lang, type PageId } from './site'

export { HTML_LANG, PATHS }

export const routes = (Object.keys(PATHS) as Lang[]).flatMap((lang) =>
  (Object.keys(PATHS[lang]) as PageId[]).map((page) => ({ ...routeFor(lang, page), path: PATHS[lang][page] })))

export const render = (lang: Lang, page: PageId) => ({
  html: renderToString(<StrictMode><App route={routeFor(lang, page)} /></StrictMode>),
  meta: content[lang].meta[page],
})
