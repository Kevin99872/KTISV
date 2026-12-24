import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// base 用相對路徑:同一份產物放在 github.io/KTISV/ 或自訂子網域的根目錄都能直接用,
// 換網域不必重新建置。各層頁面的前綴由 scripts/prerender.mjs 補上。
export default defineConfig(({ command, isSsrBuild }) => ({
  base: command === 'serve' ? '/' : './',
  plugins: [react()],
  build: { copyPublicDir: !isSsrBuild },
}))
