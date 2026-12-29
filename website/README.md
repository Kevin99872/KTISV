# KTISV 網站

KTISV 的介紹、操作指引與下載頁(繁體中文、簡體中文、英文、日文、韓文、西班牙文),部署在 GitHub Pages。
React + TypeScript + Vite,建置時把每一頁預先算成靜態 HTML。

```bash
cd website
npm ci
npm run dev        # 開發
npm run build      # 型別檢查 + 建置 + 預先產生 HTML → dist/
npm run check      # 檢查 dist/ 的站內連結、錨點、影片與字幕
npm run preview    # 本機看建置結果
```

## 改內容

| 要改什麼 | 檔案 |
|---|---|
| 文字 | `src/content/<語言>.tsx`,以 `zh.tsx` 為準(結構必須一致,少一欄建置就會失敗) |
| 語言清單與網址 | `src/site.ts` 的 `PATHS`、`HTML_LANG`、`LANG_NAME`;標題字型在 `src/main.tsx` |
| 分享圖 | `public/og.<語言>.png`,新語言用 `node tools/make-og.mjs` 產生 |
| 版本號、檔案大小、SHA-256 | `src/site.ts` 的 `RELEASE` |
| 影片與步驟時間 | `public/media/`、`src/content/videos.json`,由 [`tools/capture`](tools/capture/README.md) 產生 |
| 顏色與版面 | `src/styles.css` |

發新版時,下載連結會自動指向最新的 Release(只要檔名不變),但版本號、大小與雜湊要手動更新。

## 上線

`.github/workflows/pages.yml` 會在 `main` 的 `website/` 有變動時自動建置並部署。

1. 第一次使用:repo 的 **Settings → Pages → Source** 選 **GitHub Actions**。
2. 部署完成後網址是 `https://kevin99872.github.io/KTISV/`。

### 接上自訂子網域(Cloudflare)

1. **先在 GitHub 登記**:**Settings → Pages → Custom domain** 填完整網域(例如 `ktisv.example.com`)後按 Save。
   順序不能反:DNS 先指過去、GitHub 還沒登記的空檔,別人可以搶先用你的子網域架站。
2. Cloudflare 的 DNS 新增一筆 `CNAME`:名稱填子網域(例如 `ktisv`),目標填 `kevin99872.github.io`(不含 `/KTISV`),
   Proxy status 選 **DNS only**(灰色雲)。等 GitHub 的 DNS 檢查通過、憑證簽發後,勾選 **Enforce HTTPS**。
3. 到 Actions 重跑一次 **Website**,讓 canonical、sitemap 與分享圖換成新網域。

站內連結都是相對路徑,所以換網域不必改程式,也不需要 `CNAME` 檔。
之後若要開 Cloudflare 的橘色雲代理,SSL/TLS 模式請用 **Full**,用 Flexible 會造成無限重新導向。
