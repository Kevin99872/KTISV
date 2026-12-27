# 程式碼簽章與憑證

散布給其他人時,憑證有兩個獨立的問題。**它們的性質與解法完全不同**,
不要混在一起看。

---

## 問題 1:SmartScreen 警告「發行者:不明」

### 症狀

使用者在別台電腦執行安裝檔時看到:

> **Windows 已保護您的電腦**
> Microsoft Defender SmartScreen 已防止某個無法辨識的應用程式啟動。
> 發行者:不明

### 原因

程式和安裝檔**沒有數位簽章**。目前狀態:

```
KTISV.exe          NotSigned
KTISV-Setup.exe    NotSigned
```

### 解法

**用受信任 CA 發的程式碼簽章憑證簽署。沒有任何程式技巧可以繞過。**

任何宣稱能「關掉 SmartScreen」的做法,本質都是要求使用者降低自己電腦的
安全設定 —— 那不是解法,而是把問題轉嫁給使用者。

簽章**不會讓警告立刻消失**:它先把「發行者:不明」換成驗證過的名字,信譽再隨下載量累積。
差別在於未簽章的檔案每次改版都從零開始,用同一個身分簽章的信譽可以帶到下一版。
EV 憑證能立即略過警告的特權,微軟在 2024 年已經取消,不值得為此多付錢。

下表整理於 2026-12,價格與資格以各家網站為準:

| 管道 | 費用 | 適不適合 KTISV |
|---|---|---|
| **[Certum Open Source(雲端)](https://shop.certum.eu/open-source-code-signing-on-simplysign.html)** | 約 €49 / 年 | ✅ 給個人的開源專案。發行者會顯示「Open Source Developer, 真實姓名」;拿去簽商業散布的軟體會被撤銷 |
| 一般 **OV** 憑證 | US$150–300 / 年 | 可用,效果和上面相同。私鑰必須放在硬體金鑰或雲端 HSM |
| **EV** 憑證 | US$400 以上 / 年 | ❌ 對 SmartScreen 沒有比 OV 好 |
| [Azure Artifact Signing](https://learn.microsoft.com/windows/apps/package-and-deploy/code-signing-options) | 約 US$10 / 月 | ❌ 個人只開放美國與加拿大 |
| [SignPath Foundation](https://signpath.org/terms) | 免費 | ❌ 目前不符:要求所有元件都是 OSI 開源授權,內附的自訓模型權重限非商業使用 |
| Microsoft Store(MSIX) | 免費,而且沒有警告 | ❌ MSIX 不支援驅動程式,裝不了虛擬麥克風 |
| 自簽 | 免費 | ❌ 對別人的電腦沒有用,除非要求對方信任你的根憑證 |

### SmartScreen 和 Defender 防毒是兩回事

| | Defender 防毒 | SmartScreen |
|---|---|---|
| 看什麼 | 檔案內容是不是惡意程式 | 簽章身分與下載信譽 |
| 目前狀態 | `build-installer.ps1` 編譯完會自動掃描,有威脅就中止 | 未簽章,會警告 |
| 處理方式 | 誤判時到 [Microsoft 檔案提交](https://www.microsoft.com/wdsi/filesubmission) 申訴 | 簽章並累積信譽;[微軟不提供人工加速](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation) |

版本資訊(公司、產品、版本)讓使用者看得出檔案是誰的,但**不能取代簽章**,也不會消除 SmartScreen 警告。
開著 Smart App Control 的 Windows 11 更嚴格:沒有信譽的未簽章程式會直接被擋下,沒有「仍要執行」可按。

### 拿到憑證後怎麼用

建置安裝檔時直接帶憑證即可,會依序簽 `KTISV.exe`、`KTISV.dll`、`KTISV.Native.dll`、`ktisv-engine.exe`,
安裝檔與解除安裝程式則由 Inno Setup 在編譯時簽:

```powershell
.\installer\build-installer.ps1 -Thumbprint <指紋>
.\installer\build-installer.ps1 -PfxPath <憑證.pfx>
```

2023 年 6 月起,新發的公開憑證私鑰必須放在硬體金鑰或雲端 HSM,拿不到 `.pfx` 檔,所以通常走 `-Thumbprint`。

CI 要簽章的話,在 GitHub repo 設 secrets `WINDOWS_PFX_BASE64`(.pfx 的 Base64)與
`WINDOWS_PFX_PASSWORD`;沒設就照常產生未簽章版本。硬體金鑰或雲端 HSM 的憑證匯不出 `.pfx`,CI 這條用不了,要在自己的電腦上簽。

要單獨簽或檢查某個檔案:

```bash
cd installer

# .pfx 檔(舊式憑證)
.\sign.ps1 -Path ..\KTISV\bin\Release\net10.0\win-x64\publish\KTISV.exe -PfxPath cert.pfx

# 憑證存放區裡的憑證(硬體金鑰、雲端 HSM)
.\sign.ps1 -Path Output\KTISV-Setup.exe -Thumbprint A1B2C3...

# 只檢查目前狀態
.\sign.ps1 -Path Output\KTISV-Setup.exe -Verify
```

**兩個都要簽**:`KTISV.exe` 和 `KTISV-Setup.exe`。使用者先碰到安裝檔,
但安裝完執行主程式時 SmartScreen 會再檢查一次。

`sign.ps1` 預設會加時間戳記(`-tr`)。**這一步不能省** —— 沒有時間戳記的話,
憑證到期後連已經簽好的舊版程式都會變成無效簽章。

密碼不要寫進腳本或 CI 設定。省略 `-PfxPassword` 會互動詢問。

---

## 問題 2:驅動安裝會動到系統的憑證信任(已修正)

### 原本的問題

`driver\install-driver.ps1` 舊版做了這件事:

```powershell
certutil -addstore -f Root $cert.FullName    # ← 已移除
```

把驅動的憑證加入**「受信任的根憑證授權單位」**。這個存放區的意義是
「**這是一個憑證授權單位,它簽署的任何東西我都信任**」—— 包含網站的
TLS 憑證、任何軟體、任何驅動。

為了裝一個音訊驅動而動這個存放區,範圍大得離譜。防毒軟體與有警覺的
使用者會標記它,是完全合理的。

### 現在的行為

不再碰任何憑證存放區。虛擬麥克風改用 [usbip-win2](https://github.com/vadimgrn/usbip-win2),它的驅動由
Microsoft 簽章,Windows 直接信任,不需要匯入憑證,也不需要測試簽章模式。`install-driver.ps1` 執行前會
核對安裝檔的 SHA256。

---

## 簡短建議

**如果只是自己和朋友用**:不必買憑證。教他們在 SmartScreen 警告上按
「其他資訊 → 仍要執行」即可。

**如果要公開散布**:用 Certum 的開源憑證簽每一版,而且一直用同一個身分,讓信譽累積。
剛開始仍會有警告,這是正常的。

**任何情況下都不要**:叫使用者關閉 SmartScreen、或安裝你的自簽根憑證。
那是把安全成本轉嫁給使用者。
