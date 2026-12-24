import '@fontsource/noto-sans-tc/900.css'
import { StrictMode } from 'react'
import { createRoot, hydrateRoot } from 'react-dom/client'
import { App } from './App'
import { routeFromPath } from './site'
import './styles.css'

const root = document.getElementById('root')!
const app = <StrictMode><App route={routeFromPath(location.pathname)} /></StrictMode>

// 正式版的 HTML 已經預先算好,直接接手;開發伺服器給的是空殼,要從頭畫
if (root.firstElementChild) hydrateRoot(root, app)
else createRoot(root).render(app)
